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

    // .NET-Formatplatzhalter ({0}, {0,-10:N2}, {name}) und printf-Platzhalter (%s, %1$d, %.2f) –
    // fehlt oder ändert sich einer, wirft string.Format zur Laufzeit bzw. es entsteht falscher Text. 
    private static readonly Regex PlaceholderRegex =
        new(@"\{\d+(?:,\s*-?\d+)?(?::[^{}]*)?\}|\{[A-Za-z_][\w.]*\}|%(?:\d+\$)?[-+0#]*\d*(?:\.\d+)?[sdfiuxXc@]", RegexOptions.Compiled);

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
        return ProcessProject(projectDir, config, logInfo, CancellationToken.None);
    }

    /// <inheritdoc cref="ProcessProject(string, AiTestingConfig, Action{string})" />
    /// <param name="cancellationToken">Abbruch (z. B. Ctrl+C); das Ergebnis ist dann ein Fehlschlag.</param>
    public Task<ResxTranslationResult> ProcessProject(string projectDir, AiTestingConfig config, Action<string>? logInfo,
        CancellationToken cancellationToken)
    {
        return ProcessProject(projectDir, config.Translator ?? new TranslatorConfig(), logInfo, config.AiConfiguration, cancellationToken);
    }

    /// <inheritdoc cref="ProcessProject(string, TranslatorConfig, Action{string}, LlmConnectionSettings, CancellationToken)" />
    public Task<ResxTranslationResult> ProcessProject(string projectDir, TranslatorConfig settings, Action<string>? logInfo = null,
        LlmConnectionSettings? connection = null)
    {
        return ProcessProject(projectDir, settings, logInfo, connection, CancellationToken.None);
    }

    /// <summary>
    ///     Füllt fehlende Übersetzungen in allen .resx-Dateien unterhalb von <paramref name="projectDir" />.
    ///     Bereits vorhandene (nicht leere) Werte werden nie verändert.
    /// </summary>
    /// <param name="connection">aiConfiguration aus aitranssettings.json; <c>null</c> = Defaults (http://localhost:8081/).</param>
    /// <returns>
    ///     Fehlschlag, wenn der Lauf abgebrochen wurde (Endpoint nicht erreichbar, ungültige Konfiguration) oder
    ///     unterwegs Fehler gemeldet wurden – auch wenn andere Dateien erfolgreich übersetzt wurden. Auch ein Abbruch über
    ///     <paramref name="cancellationToken" /> liefert einen Fehlschlag statt einer Exception; bis dahin gelieferte
    ///     Übersetzungen sind gespeichert.
    /// </returns>
    /// <param name="cancellationToken">Bricht laufende LLM-Anfragen ab; zwischen Dateien wird ebenfalls geprüft.</param>
    public async Task<ResxTranslationResult> ProcessProject(string projectDir, TranslatorConfig settings, Action<string>? logInfo,
        LlmConnectionSettings? connection, CancellationToken cancellationToken)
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
            var project = LoadProject(projectDir, settings, log);
            if (project.Failure != null)
            {
                return ResxTranslationResult.Fail(project.Failure);
            }

            if (project.Files.Count == 0)
            {
                return Completed();
            }

            var parsedResources = project.Files;
            var projectDefaultLang = project.DefaultLanguage;
            if (project.SupportedLanguages.Count > 0)
            {
                parsedResources.AddRange(_analyzer.EnsureSupportedLanguageFiles(parsedResources, projectDefaultLang, project.SupportedLanguages, log));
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
                        cancellationToken.ThrowIfCancellationRequested();
                        await TranslateFile(currentFile, group, projectDefaultLang, settings.Context, llmClient, log, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        log.Warning("Translation cancelled.");
                        return ResxTranslationResult.Fail("Translation cancelled.");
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

    /// <summary>
    ///     Trockenlauf: ermittelt, welche Schlüssel ein <see cref="ProcessProject(string, TranslatorConfig, Action{string}, LlmConnectionSettings, CancellationToken)" />
    ///     beim LLM anfragen würde – ohne LLM-Aufruf und ohne Dateien anzulegen oder zu ändern.
    /// </summary>
    public ResxGapReport AnalyzeGaps(string projectDir, TranslatorConfig settings, Action<string>? logInfo = null)
    {
        var report = new ResxGapReport();

        // Wie in ProcessProject: gemeldete Fehler (z. B. unlesbare .resx) dürfen keinen erfolgreichen Trockenlauf ergeben,
        // sonst meldet --dry-run "nichts zu tun", während der echte Lauf fehlschlägt.
        var errorCount = 0;
        Action<string> log = message =>
        {
            if (TranslatorLog.Classify(message) == TranslatorLogLevel.Error)
            {
                errorCount++;
            }

            logInfo?.Invoke(message);
        };

        try
        {
            var project = LoadProject(projectDir, settings, log);
            if (project.Failure != null)
            {
                report.ErrorMessage = project.Failure;
                return report;
            }

            var parsedResources = project.Files;
            var newFiles = new HashSet<ResxFileInfo>(
                _analyzer.PlanSupportedLanguageFiles(parsedResources, project.DefaultLanguage, project.SupportedLanguages, log));
            parsedResources.AddRange(newFiles);

            foreach (var files in parsedResources.GroupBy(_analyzer.GetGroupKey, StringComparer.OrdinalIgnoreCase))
            {
                var group = new ResourceGroup(files.ToList(), project.DefaultLanguage, _analyzer);
                foreach (var file in group.Files)
                {
                    var missing = CollectGaps(file, group, log);
                    if (missing.Count == 0)
                    {
                        continue;
                    }

                    report.Files.Add(new ResxFileGaps
                    {
                        FilePath = file.FilePath,
                        Language = _analyzer.GetEffectiveLanguage(file.FilePath, project.DefaultLanguage),
                        IsNewFile = newFiles.Contains(file),
                        MissingKeys = missing.Select(e => e.Key).ToList()
                    });
                }
            }

            if (errorCount > 0)
            {
                report.ErrorMessage = $"{errorCount} error(s) occurred during analysis, see log for details.";
                return report;
            }

            report.Success = true;
        }
        catch (Exception ex)
        {
            report.ErrorMessage = $"Critical error while analyzing translation gaps: {ex.Message}";
        }

        return report;
    }

    /// <summary>Gemeinsamer Einstieg von Übersetzung und Trockenlauf: .resx finden, lesen, Sprachen auflösen.</summary>
    private (string? Failure, List<ResxFileInfo> Files, string DefaultLanguage, List<string> SupportedLanguages) LoadProject(
        string projectDir, TranslatorConfig settings, Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
        {
            return ($"The project directory does not exist or is invalid: '{projectDir}'", new List<ResxFileInfo>(), string.Empty,
                new List<string>());
        }

        log.Info($"Starting analysis in directory: {projectDir}");

        var resxFiles = _analyzer.FindResxFiles(projectDir, log);
        if (resxFiles.Count == 0)
        {
            log.Info("No .resx files found in the project directory.");
            return (null, new List<ResxFileInfo>(), string.Empty, new List<string>());
        }

        var parsedResources = _analyzer.ReadResxFiles(resxFiles, log);
        if (parsedResources.Count == 0)
        {
            return (".resx files were found, but none could be successfully read.", parsedResources, string.Empty, new List<string>());
        }

        var projectDefaultLang = TranslatorLanguageResolver.ResolveDefault(settings.DefaultLanguage, log);
        log.Info($"Default language: '{projectDefaultLang}'");

        var supportedLanguages = TranslatorLanguageResolver.ResolveSupported(settings.SupportedLanguages, log);
        if (supportedLanguages.Count > 0)
        {
            log.Info($"Configured target languages: {string.Join(", ", supportedLanguages)}");
        }

        return (null, parsedResources, projectDefaultLang, supportedLanguages);
    }

    /// <summary>
    ///     Lücken einer Sprachdatei: leere Einträge plus Schlüssel, die in der Quelldatei einen Text haben, hier aber
    ///     fehlen. Schlüssel mit ']' werden ausgelassen.
    /// </summary>
    private static List<ResxEntry> CollectGaps(ResxFileInfo currentFile, ResourceGroup group, Action<string> log)
    {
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

        return missing;
    }

    private async Task TranslateFile(ResxFileInfo currentFile, ResourceGroup group, string projectDefaultLang, string? projectContext,
        LocalLlmClient llmClient, Action<string> log, CancellationToken cancellationToken)
    {
        var fileLang = _analyzer.GetEffectiveLanguage(currentFile.FilePath, projectDefaultLang);

        var missing = CollectGaps(currentFile, group, log);
        if (missing.Count == 0)
        {
            return;
        }

        log.Info($"File '{currentFile.FileName}' recognized as language '{fileLang}'. {missing.Count} gaps found. Requesting API translation...");

        var request = new ApiTranslationRequest
        {
            TargetLanguage = fileLang,
            Items = missing.Select(e => new ApiTranslationItem
            {
                Key = e.Key,
                SourceText = group.GetSourceText(e.Key),
                Comment = group.GetComment(e.Key)
            }).ToList()
        };

        // Die Domäne hängt an den Quelltexten der Gruppe, nicht an der Zielsprache: einmal pro Gruppe ermitteln
        // statt einen zusätzlichen LLM-Aufruf pro Sprachdatei.
        group.Domain ??= await DetectDomain(request, projectContext, llmClient, cancellationToken).ConfigureAwait(false);

        var translations = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            await TranslateBatches(request, group.Domain, projectContext, llmClient, translations, log, cancellationToken).ConfigureAwait(false);
        }
        catch when (translations.Count > 0)
        {
            // Bereits gelieferte Batches nicht verwerfen: erst sichern, dann den Fehler weiterreichen
            // (bei LlmUnavailableException bricht der Lauf danach weiterhin ab).
            log.Warning($"'{currentFile.FileName}': request failed after {translations.Count} translation(s) - saving them before aborting this file.");
            WriteTranslations(currentFile, group, missing, translations, log);
            throw;
        }

        WriteTranslations(currentFile, group, missing, translations, log);
    }

    /// <summary>
    ///     Schreibt die gelieferten Übersetzungen. Fehlende Antworten bleiben leer bzw. fehlen weiterhin und
    ///     werden beim nächsten Lauf erneut angefragt – keine Platzhaltertexte.
    /// </summary>
    private void WriteTranslations(ResxFileInfo currentFile, ResourceGroup group, List<ResxEntry> missing,
        Dictionary<string, string> translations, Action<string> log)
    {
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

    private static async Task<string> DetectDomain(ApiTranslationRequest request, string? projectContext, LocalLlmClient llmClient,
        CancellationToken cancellationToken)
    {
        var (systemPrompt, input) = PromptBuilder.BuildDomainAnalysisPrompt(request, projectContext);
        var rawDomain = await llmClient.AskAsync(input, systemPrompt, cancellationToken).ConfigureAwait(false);
        return TranslationPromptBuilder.SanitizeDomain(rawDomain);
    }

    /// <param name="translations">Wird pro Batch gefüllt, damit bei einem Fehler die bisherigen Ergebnisse erhalten bleiben.</param>
    private static async Task TranslateBatches(ApiTranslationRequest request, string domain, string? projectContext,
        LocalLlmClient llmClient, Dictionary<string, string> translations, Action<string> log, CancellationToken cancellationToken)
    {
        foreach (var batch in PromptBuilder.BuildBatchPrompts(request, domain, llmClient.Settings.SystemPrompt, projectContext))
        {
            var answer = await llmClient.AskAsync(batch.UserStructuredInput, batch.SystemPrompt, cancellationToken).ConfigureAwait(false);
            ParseAnswer(answer, batch.Items, translations, log);
        }
    }

    /// <summary>
    ///     Liest Zeilen der Form <c>[KEY:name] Übersetzung</c>. Folgezeilen ohne Präfix gehören nur dann zur
    ///     vorherigen Übersetzung, wenn deren Quelltext selbst mehrzeilig war (sonst wäre ein mehrzeiliger Text
    ///     still auf seine erste Zeile gekürzt worden). Leere Antworten und Antworten mit abweichenden Platzhaltern
    ///     werden verworfen (der Eintrag bleibt leer und wird beim nächsten Lauf erneut angefragt).
    /// </summary>
    private static void ParseAnswer(string answer, IReadOnlyList<ApiTranslationItem> requestedItems, Dictionary<string, string> translations,
        Action<string> log)
    {
        // Anti-Halluzination: nur Keys übernehmen, die im aktuellen Batch angefragt wurden.
        // Schlüssel -> Quelltext (bei doppelten Schlüsseln gilt der erste)
        var requested = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in requestedItems.Where(i => !string.IsNullOrEmpty(i.Key)))
        {
            if (!requested.ContainsKey(item.Key))
            {
                requested[item.Key] = item.SourceText;
            }
        }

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
                if (requested.ContainsKey(key))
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
                if (HaveSamePlaceholders(requested[currentKey], text))
                {
                    translations[currentKey] = ApplySourceWhitespace(requested[currentKey], text);
                }
                else
                {
                    log.Warning($"Translation for key '{currentKey}' discarded: its placeholders do not match the source text ('{text}').");
                }
            }

            currentKey = null;
            currentText.Clear();
        }
    }

    /// <summary>Gleiche Platzhalter in beliebiger Reihenfolge (die Grammatik der Zielsprache darf umstellen).</summary>
    private static bool HaveSamePlaceholders(string source, string translation)
    {
        static List<string> Collect(string text) =>
            PlaceholderRegex.Matches(text).Cast<Match>().Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal).ToList();

        return Collect(source).SequenceEqual(Collect(translation), StringComparer.Ordinal);
    }

    /// <summary>
    ///     Übernimmt führenden/abschließenden Whitespace des Quelltexts (z. B. <c>"Total: "</c>), den das Modell nicht
    ///     zuverlässig zurückgibt und der beim Parsen weggetrimmt wird – im Code verkettete Texte kleben sonst zusammen.
    /// </summary>
    private static string ApplySourceWhitespace(string source, string translation)
    {
        var leadingLength = source.Length - source.TrimStart().Length;
        if (leadingLength == source.Length)
        {
            return translation; // Quelltext nur aus Whitespace
        }

        var trailingLength = source.Length - source.TrimEnd().Length;
        return source.Substring(0, leadingLength) + translation + source.Substring(source.Length - trailingLength);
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
        private readonly Dictionary<string, string> _comments = new(StringComparer.Ordinal);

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

                // Übersetzerhinweis: ebenfalls zuerst aus der Quelldatei
                if (!string.IsNullOrWhiteSpace(entry.Comment) && !_comments.ContainsKey(entry.Key))
                {
                    _comments[entry.Key] = entry.Comment;
                }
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

        /// <returns><c>&lt;comment&gt;</c> des Schlüssels oder leer.</returns>
        public string GetComment(string key)
        {
            return _comments.TryGetValue(key, out var comment) ? comment : string.Empty;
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
