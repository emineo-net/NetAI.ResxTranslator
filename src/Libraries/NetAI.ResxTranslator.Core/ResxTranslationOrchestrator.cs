// Input an die KI:
//[KEY:Key_Name_1] ||| Source Text One
//[KEY:Key_Name_2] ||| Source Text Two

//Output von der KI:
//[KEY:Key_Name_1] Übersetzung Eins
//[KEY:Key_Name_2] Übersetzung Zwei

using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using NetAI.ResxTranslator.Core.Config;
using NetAI.ResxTranslator.Core.Models;

namespace NetAI.ResxTranslator.Core;

public class ResxTranslationOrchestrator
{
    private const string Separator = "|||";

    private static readonly Regex KeyRegex =
        new(@"\[\s*KEY\s*:\s*(?<key>[^\]]+)\s*\]\s*(?<translation>.*)", RegexOptions.Compiled);

    private static readonly string[] LineBreaks = { "\r\n", "\r", "\n" };
    private static readonly TranslationPromptBuilder PromptBuilder = new();

    private readonly ProjectResxAnalyzer _analyzer;
    private readonly HttpClient? _httpClient;

    /// <param name="analyzer">Optionaler Analyzer (Default: neue Instanz).</param>
    /// <param name="httpClient">Optionaler, extern verwalteter HttpClient für die LLM-Aufrufe.</param>
    public ResxTranslationOrchestrator(ProjectResxAnalyzer? analyzer = null, HttpClient? httpClient = null)
    {
        _analyzer = analyzer ?? new ProjectResxAnalyzer();
        _httpClient = httpClient;
    }

    /// <summary>
    ///     Komfort-Überladung: nimmt die komplette, per <see cref="AiSettingsLoader" /> geladene Konfiguration.
    /// </summary>
    public Task<ResxTranslationResult> ProcessProject(string projectDir, AiTestingConfig config, Action<string>? logInfo = null)
    {
        return ProcessProject(projectDir, config.Translator ?? new TranslatorConfig(), logInfo, config.AiConfiguration);
    }

    /// <summary>
    ///     Füllt fehlende Übersetzungen in allen .resx-Dateien unterhalb von <paramref name="projectDir" />.
    ///     Bereits vorhandene (nicht leere) Werte werden nie verändert.
    /// </summary>
    /// <param name="connection">aiConfiguration aus aitranssettings.json; <c>null</c> = Defaults (http://localhost:8081/).</param>
    /// <returns>
    ///     Fehlschlag, wenn der Lauf abgebrochen wurde (Endpoint nicht erreichbar, ungültige Konfiguration) oder
    ///     unterwegs Fehler gemeldet wurden – auch wenn andere Dateien erfolgreich übersetzt wurden.
    /// </returns>
    public async Task<ResxTranslationResult> ProcessProject(string projectDir, TranslatorConfig settings, Action<string>? logInfo = null,
        LlmConnectionSettings? connection = null)
    {
        // Fehler zählen, damit Hosts (CLI-Exitcode, MSBuild-Rückgabewert) nicht "Erfolg" melden, obwohl nichts übersetzt wurde.
        var errorCount = 0;
        Action<string> log = message =>
        {
            if (TranslatorLog.Classify(message) == TranslatorLogLevel.Error)
            {
                errorCount++;
            }

            logInfo?.Invoke(message);
        };

        ResxTranslationResult Completed() => errorCount == 0
            ? ResxTranslationResult.Ok()
            : ResxTranslationResult.Fail($"{errorCount} error(s) occurred during translation, see log for details.");

        try
        {
            if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
            {
                return ResxTranslationResult.Fail($"The project directory does not exist or is invalid: '{projectDir}'");
            }

            log.Info($"Starting analysis in directory: {projectDir}");

            var resxFiles = _analyzer.FindResxFiles(projectDir, log);
            if (resxFiles.Count == 0)
            {
                log.Info("No .resx files found in the project directory.");
                return Completed();
            }

            var parsedResources = _analyzer.ReadResxFiles(resxFiles, log);
            if (parsedResources.Count == 0)
            {
                return ResxTranslationResult.Fail(".resx files were found, but none could be successfully read.");
            }

            var projectDefaultLang = TranslatorLanguageResolver.ResolveDefault(settings.DefaultLanguage, log);
            log.Info($"Default language: '{projectDefaultLang}'");

            var supportedLanguages = TranslatorLanguageResolver.ResolveSupported(settings.SupportedLanguages, log);
            if (supportedLanguages.Count > 0)
            {
                log.Info($"Configured target languages: {string.Join(", ", supportedLanguages)}");
                parsedResources.AddRange(_analyzer.EnsureSupportedLanguageFiles(parsedResources, projectDefaultLang, supportedLanguages, log));
            }

            LocalLlmClient llmClient;
            try
            {
                llmClient = new LocalLlmClient(connection, _httpClient);
            }
            catch (Exception ex)
            {
                return ResxTranslationResult.Fail($"Invalid aiConfiguration: {ex.Message}");
            }

            log.Info($"LLM endpoint: {llmClient.Settings.BaseUrl} (model '{llmClient.Settings.Model}')");

            foreach (var files in parsedResources.GroupBy(_analyzer.GetGroupKey, StringComparer.OrdinalIgnoreCase))
            {
                var group = new ResourceGroup(files.ToList(), projectDefaultLang, _analyzer);

                foreach (var currentFile in group.Files)
                {
                    try
                    {
                        await TranslateFile(currentFile, group, projectDefaultLang, llmClient, log).ConfigureAwait(false);
                    }
                    catch (LlmUnavailableException ex)
                    {
                        // Jede weitere Datei würde am selben Endpoint scheitern (ggf. erst nach dem Timeout) – abbrechen.
                        return ResxTranslationResult.Fail(ex.Message);
                    }
                    catch (Exception ex)
                    {
                        log.Error($"Error processing file '{currentFile.FilePath}': {ex.Message}");
                    }
                }
            }

            return Completed();
        }
        catch (Exception ex)
        {
            return ResxTranslationResult.Fail($"Critical error while executing the AI translator: {ex.Message}");
        }
    }

    private async Task TranslateFile(ResxFileInfo currentFile, ResourceGroup group, string projectDefaultLang, LocalLlmClient llmClient,
        Action<string> log)
    {
        var fileLang = _analyzer.GetEffectiveLanguage(currentFile.FilePath, projectDefaultLang);

        // 1. Leere Einträge, die in der Datei schon existieren
        var missing = currentFile.Entries.Where(e => !e.HasTranslation).ToList();

        // 2. Schlüssel, die in der Quelldatei einen Text haben, in dieser Sprachdatei aber ganz fehlen
        if (!ReferenceEquals(currentFile, group.Source))
        {
            var existingKeys = new HashSet<string>(currentFile.Entries.Select(e => e.Key), StringComparer.Ordinal);
            missing.AddRange(group.Source.Entries
                .Where(e => e.HasTranslation && !existingKeys.Contains(e.Key))
                .Select(e => new ResxEntry { Key = e.Key }));
        }

        // 3. Schlüssel mit ']' können das [KEY:…]-Format nicht durchlaufen und würden sonst bei jedem Lauf erneut angefragt
        var unsupported = missing.RemoveAll(e => e.Key.IndexOf(']') >= 0);
        if (unsupported > 0)
        {
            log.Info($"'{currentFile.FileName}': {unsupported} key(s) containing ']' skipped (not supported).");
        }

        if (missing.Count == 0)
        {
            return;
        }

        log.Info($"File '{currentFile.FileName}' recognized as language '{fileLang}'. {missing.Count} gaps found. Requesting API translation...");

        var request = new ApiTranslationRequest
        {
            TargetLanguage = fileLang,
            Items = missing.Select(e => new ApiTranslationItem { Key = e.Key, SourceText = group.GetSourceText(e.Key) }).ToList()
        };

        // Die Domäne hängt an den Quelltexten der Gruppe, nicht an der Zielsprache: einmal pro Gruppe ermitteln
        // statt einen zusätzlichen LLM-Aufruf pro Sprachdatei.
        group.Domain ??= await DetectDomain(request, llmClient).ConfigureAwait(false);

        var translations = await TranslateBatches(request, group.Domain, llmClient).ConfigureAwait(false);

        // Nur tatsächlich gelieferte Übersetzungen schreiben. Fehlende Antworten bleiben leer bzw.
        // fehlen weiterhin und werden beim nächsten Lauf erneut angefragt – keine Platzhaltertexte.
        var translated = new List<ResxEntry>();
        var notReturned = new List<string>();
        foreach (var entry in missing)
        {
            if (translations.TryGetValue(entry.Key, out var translatedText))
            {
                entry.Value = translatedText;
                translated.Add(entry);
            }
            else
            {
                notReturned.Add(entry.Key);
            }
        }

        if (notReturned.Count > 0)
        {
            log.Warning(
                $"'{currentFile.FileName}': no translation returned for {notReturned.Count} key(s), left untouched for the next run: {string.Join(", ", notReturned.Take(10))}{(notReturned.Count > 10 ? ", …" : string.Empty)}");
        }

        if (translated.Count == 0)
        {
            return;
        }

        var written = _analyzer.SaveTranslations(currentFile.FilePath, translated, log);
        log.Info($"'{currentFile.FileName}': {written} translation(s) written.");

        // Neu hinzugefügte Schlüssel in der In-Memory-Sicht nachziehen
        var known = new HashSet<string>(currentFile.Entries.Select(e => e.Key), StringComparer.Ordinal);
        currentFile.Entries.AddRange(translated.Where(e => !known.Contains(e.Key)));
        translated.ForEach(group.RememberSourceText);
    }

    private static async Task<string> DetectDomain(ApiTranslationRequest request, LocalLlmClient llmClient)
    {
        var (systemPrompt, input) = PromptBuilder.BuildDomainAnalysisPrompt(request);
        var rawDomain = await llmClient.AskAsync(input, systemPrompt).ConfigureAwait(false);
        return TranslationPromptBuilder.SanitizeDomain(rawDomain);
    }

    private static async Task<Dictionary<string, string>> TranslateBatches(ApiTranslationRequest request, string domain,
        LocalLlmClient llmClient)
    {
        var translations = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var batch in PromptBuilder.BuildBatchPrompts(request, domain, llmClient.Settings.SystemPrompt))
        {
            var answer = await llmClient.AskAsync(batch.UserStructuredInput, batch.SystemPrompt).ConfigureAwait(false);
            ParseAnswer(answer, batch.Items, translations);
        }

        return translations;
    }

    /// <summary>
    ///     Liest Zeilen der Form <c>[KEY:name] Übersetzung</c>. Folgezeilen ohne Präfix gehören nur dann zur
    ///     vorherigen Übersetzung, wenn deren Quelltext selbst mehrzeilig war (sonst wäre ein mehrzeiliger Text
    ///     still auf seine erste Zeile gekürzt worden). Leere Antworten werden verworfen.
    /// </summary>
    private static void ParseAnswer(string answer, IReadOnlyList<ApiTranslationItem> requestedItems, Dictionary<string, string> translations)
    {
        // Anti-Halluzination: nur Keys übernehmen, die im aktuellen Batch angefragt wurden.
        var requested = new HashSet<string>(requestedItems.Select(i => i.Key), StringComparer.Ordinal);
        var multiLine = new HashSet<string>(requestedItems.Where(i => i.SourceText.IndexOf('\n') >= 0).Select(i => i.Key),
            StringComparer.Ordinal);

        string? currentKey = null;
        var currentText = new StringBuilder();

        foreach (var line in answer.Split(LineBreaks, StringSplitOptions.None))
        {
            var match = KeyRegex.Match(line);
            if (match.Success)
            {
                Flush();
                var key = match.Groups["key"].Value.Trim();
                if (requested.Contains(key))
                {
                    currentKey = key;
                    currentText.Append(StripEchoedSeparator(match.Groups["translation"].Value));
                }
            }
            else if (currentKey != null && multiLine.Contains(currentKey) && !line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                currentText.Append('\n').Append(line);
            }
        }

        Flush();

        void Flush()
        {
            var text = currentText.ToString().Trim();
            if (currentKey != null && text.Length > 0)
            {
                translations[currentKey] = text;
            }

            currentKey = null;
            currentText.Clear();
        }
    }

    /// <summary>Modelle wiederholen gern das Eingabeformat (<c>[KEY:x] ||| Text</c>) – der Separator gehört nicht in die Übersetzung.</summary>
    private static string StripEchoedSeparator(string translation)
    {
        var text = translation.Trim();
        return text.StartsWith(Separator, StringComparison.Ordinal) ? text.Substring(Separator.Length).TrimStart() : text;
    }

    /// <summary>
    ///     Dateien einer Basis-Ressource im selben Ordner samt Quelldatei, Quelltext-Index und gecachter Domäne.
    /// </summary>
    private sealed class ResourceGroup
    {
        private readonly Dictionary<string, string> _sourceTexts = new(StringComparer.Ordinal);

        public ResourceGroup(List<ResxFileInfo> files, string projectDefaultLang, ProjectResxAnalyzer analyzer)
        {
            Files = files;

            // Quelle für Schlüsselmenge und Ausgangstexte: die neutrale Datei, sonst die Datei der Standardsprache,
            // sonst die vollständigste Datei der Gruppe.
            Source = files.FirstOrDefault(f => analyzer.GetLanguageFromFileName(f.FilePath) == ProjectResxAnalyzer.NeutralLanguage)
                     ?? files.FirstOrDefault(f => string.Equals(analyzer.GetLanguageFromFileName(f.FilePath), projectDefaultLang,
                         StringComparison.OrdinalIgnoreCase))
                     ?? files.OrderByDescending(f => f.Entries.Count(e => e.HasTranslation)).First();

            // Ausgangstext je Schlüssel: zuerst aus der Quelldatei, sonst aus der ersten Geschwisterdatei mit Wert.
            foreach (var entry in new[] { Source }.Concat(files).SelectMany(f => f.Entries))
            {
                RememberSourceText(entry);
            }
        }

        public List<ResxFileInfo> Files { get; }
        public ResxFileInfo Source { get; }
        public string? Domain { get; set; }

        /// <returns>Ausgangstext oder – bei „Satz-Schlüsseln“ wie "full name" – der Schlüssel selbst.</returns>
        public string GetSourceText(string key)
        {
            return _sourceTexts.TryGetValue(key, out var text) ? text : key;
        }

        public void RememberSourceText(ResxEntry entry)
        {
            if (entry.HasTranslation && !_sourceTexts.ContainsKey(entry.Key))
            {
                _sourceTexts[entry.Key] = entry.Value;
            }
        }
    }
}
