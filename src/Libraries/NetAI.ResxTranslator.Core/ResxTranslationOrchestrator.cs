// Input an die KI:
//[KEY:Key_Name_1] ||| Source Text One
//[KEY:Key_Name_2] ||| Source Text Two

//Output von der KI:
//[KEY:Key_Name_1] Übersetzung Eins
//[KEY:Key_Name_2] Übersetzung Zwei

using System.Net.Http;
using System.Text.RegularExpressions;
using NetAI.ResxTranslator.Core.Config;
using NetAI.ResxTranslator.Core.Models;

namespace NetAI.ResxTranslator.Core;

public class ResxTranslationOrchestrator
{
    private static readonly Regex KeyRegex =
        new(@"\[\s*KEY\s*:\s*(?<key>[^\]]+)\s*\]\s*(?<translation>.*)", RegexOptions.Compiled);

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
    public async Task<ResxTranslationResult> ProcessProject(string projectDir, TranslatorConfig settings, Action<string>? logInfo = null,
        LlmConnectionSettings? connection = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
            {
                return ResxTranslationResult.Fail($"The project directory does not exist or is invalid: '{projectDir}'");
            }

            logInfo?.Invoke($"[AI-Translator] Starting analysis in directory: {projectDir}");

            var resxFiles = _analyzer.FindResxFiles(projectDir);
            if (resxFiles.Count == 0)
            {
                logInfo?.Invoke("[AI-Translator] No .resx files found in the project directory.");
                return ResxTranslationResult.Ok();
            }

            var parsedResources = _analyzer.ReadResxFiles(resxFiles, logInfo);
            if (parsedResources.Count == 0)
            {
                return ResxTranslationResult.Fail(".resx files were found, but none could be successfully read.");
            }

            var projectDefaultLang = TranslatorLanguageResolver.ResolveDefault(settings.DefaultLanguage, logInfo);
            logInfo?.Invoke($"[AI-Translator] Default language: '{projectDefaultLang}'");

            var supportedLanguages = TranslatorLanguageResolver.ResolveSupported(settings.SupportedLanguages, logInfo);

            if (supportedLanguages.Count > 0)
            {
                logInfo?.Invoke($"[AI-Translator] Configured target languages: {string.Join(", ", supportedLanguages)}");

                var newlyCreatedFiles = _analyzer.EnsureSupportedLanguageFiles(
                    parsedResources, projectDefaultLang, supportedLanguages, logInfo);

                if (newlyCreatedFiles.Count > 0)
                {
                    parsedResources.AddRange(newlyCreatedFiles);
                }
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

            logInfo?.Invoke($"[AI-Translator] LLM endpoint: {llmClient.Settings.BaseUrl} (model '{llmClient.Settings.Model}')");

            // Gruppen = gleiche Basis-Ressource im selben Ordner (Resources.resx, Resources.de.resx, …)
            var groups = parsedResources.GroupBy(
                f => Path.Combine(Path.GetDirectoryName(f.FilePath) ?? string.Empty, _analyzer.GetBaseResourceName(f.FileName)),
                StringComparer.OrdinalIgnoreCase);

            foreach (var group in groups)
            {
                var filesInGroup = group.ToList();
                var sourceFile = SelectSourceFile(filesInGroup, projectDefaultLang);

                foreach (var currentFile in filesInGroup)
                {
                    try
                    {
                        await TranslateFile(currentFile, sourceFile, filesInGroup, projectDefaultLang, settings, llmClient, logInfo)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        logInfo?.Invoke($"[AI-Translator Error] Error processing file '{currentFile.FilePath}': {ex.Message}");
                    }
                }
            }

            return ResxTranslationResult.Ok();
        }
        catch (Exception ex)
        {
            return ResxTranslationResult.Fail($"Critical error while executing the AI translator: {ex.Message}");
        }
    }

    private async Task TranslateFile(ResxFileInfo currentFile, ResxFileInfo sourceFile, List<ResxFileInfo> filesInGroup,
        string projectDefaultLang, TranslatorConfig settings, LocalLlmClient llmClient, Action<string>? logInfo)
    {
        var fileLang = _analyzer.GetLanguageFromFileName(currentFile.FilePath);
        if (fileLang == "neutral")
        {
            fileLang = projectDefaultLang;
        }

        // 1. Leere Einträge, die in der Datei schon existieren
        var missing = currentFile.Entries.Where(e => !e.HasTranslation).ToList();

        // 2. Schlüssel, die in der Quelldatei einen Text haben, in dieser Sprachdatei aber ganz fehlen
        if (!ReferenceEquals(currentFile, sourceFile))
        {
            var existingKeys = new HashSet<string>(currentFile.Entries.Select(e => e.Key), StringComparer.Ordinal);
            missing.AddRange(sourceFile.Entries
                .Where(e => e.HasTranslation && !existingKeys.Contains(e.Key))
                .Select(e => new ResxEntry { Key = e.Key, Value = string.Empty, HasTranslation = false }));
        }

        if (missing.Count == 0)
        {
            return;
        }

        logInfo?.Invoke(
            $"[AI-Translator] File '{currentFile.FileName}' recognized as language '{fileLang}'. {missing.Count} gaps found. Requesting API translation...");

        var requestData = new ApiTranslationRequest
        {
            TargetLanguage = fileLang,
            Items = missing.Select(entry => new ApiTranslationItem
            {
                Key = entry.Key,
                SourceText = FindSourceTextForKey(entry.Key, sourceFile, filesInGroup)
            }).ToList()
        };

        var apiResponse = await CallTranslationApi(requestData, llmClient).ConfigureAwait(false);
        if (!apiResponse.IsSuccess)
        {
            logInfo?.Invoke($"[AI-Translator Error] API translation failed: {apiResponse.ErrorMessage}");
            return;
        }

        // Nur tatsächlich gelieferte Übersetzungen schreiben. Fehlende Antworten bleiben leer bzw.
        // fehlen weiterhin und werden beim nächsten Lauf erneut angefragt – keine Platzhaltertexte.
        var translated = new List<ResxEntry>();
        var notReturned = new List<string>();
        foreach (var entry in missing)
        {
            if (apiResponse.Translations.TryGetValue(entry.Key, out var translatedText) && !string.IsNullOrWhiteSpace(translatedText))
            {
                entry.Value = translatedText;
                entry.HasTranslation = true;
                translated.Add(entry);
            }
            else
            {
                notReturned.Add(entry.Key);
            }
        }

        if (notReturned.Count > 0)
        {
            logInfo?.Invoke(
                $"[AI-Translator Warning] '{currentFile.FileName}': no translation returned for {notReturned.Count} key(s), left untouched for the next run: {string.Join(", ", notReturned.Take(10))}{(notReturned.Count > 10 ? ", …" : string.Empty)}");
        }

        if (translated.Count > 0)
        {
            var written = _analyzer.SaveTranslations(currentFile.FilePath, translated, logInfo);
            logInfo?.Invoke($"[AI-Translator] '{currentFile.FileName}': {written} translation(s) written.");
        }

        // Neu hinzugefügte Schlüssel in der In-Memory-Sicht nachziehen
        var known = new HashSet<string>(currentFile.Entries.Select(e => e.Key), StringComparer.Ordinal);
        currentFile.Entries.AddRange(translated.Where(e => !known.Contains(e.Key)));
    }

    /// <summary>
    ///     Quelle für Schlüsselmenge und Ausgangstexte: die neutrale Datei, sonst die Datei der Standardsprache,
    ///     sonst die vollständigste Datei der Gruppe.
    /// </summary>
    private ResxFileInfo SelectSourceFile(List<ResxFileInfo> filesInGroup, string projectDefaultLang)
    {
        return filesInGroup.FirstOrDefault(f => _analyzer.GetLanguageFromFileName(f.FilePath) == "neutral")
               ?? filesInGroup.FirstOrDefault(f =>
                   string.Equals(_analyzer.GetLanguageFromFileName(f.FilePath), projectDefaultLang, StringComparison.OrdinalIgnoreCase))
               ?? filesInGroup.OrderByDescending(f => f.Entries.Count(e => e.HasTranslation)).First();
    }

    private static async Task<ApiTranslationResponse> CallTranslationApi(ApiTranslationRequest request, LocalLlmClient llmClient)
    {
        var builder = new TranslationPromptBuilder();

        // --- SCHRITT 1: DOMÄNEN-ANALYSE ---
        var (analysisPrompt, analysisInput) = builder.BuildDomainAnalysisPrompt(request);
        var rawDomain = await llmClient.AskAsync(analysisInput, analysisPrompt).ConfigureAwait(false);

        // Bereinige den Output des LLMs von "Geister-Präfixen"
        var detectedDomain = rawDomain.Replace("System:", "").Replace("User:", "").Replace("Assistant:", "")
            .Replace("**", "")
            .Trim('\r', '\n', ' ', '"', '.');

        if (string.IsNullOrWhiteSpace(detectedDomain) || detectedDomain.Length > 50)
        {
            detectedDomain = "General Software UI";
        }

        // --- SCHRITT 2: ÜBERSETZUNGS-BATCHES ---
        var batches = builder.BuildBatchPrompts(request, detectedDomain);
        var translatedDictionary = new Dictionary<string, string>();
        var customSystemPrompt = llmClient.Settings.SystemPrompt;

        foreach (var batch in batches)
        {
            var systemPrompt = string.IsNullOrWhiteSpace(customSystemPrompt)
                ? batch.SystemPrompt
                : $"{batch.SystemPrompt}\n\n### ADDITIONAL INSTRUCTIONS (from aitranssettings.json):\n{customSystemPrompt}";

            var answer = await llmClient.AskAsync(batch.UserStructuredInput, systemPrompt).ConfigureAwait(false);

            var lines = answer.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var match = KeyRegex.Match(line);
                if (!match.Success)
                {
                    continue;
                }

                var key = match.Groups["key"].Value.Trim();
                var translation = match.Groups["translation"].Value.Trim();

                // Anti-Halluzination: nur Keys übernehmen, die im aktuellen Batch angefragt wurden.
                // Leere Antworten werden verworfen (der Eintrag bleibt fehlend und wird erneut angefragt).
                if (!string.IsNullOrWhiteSpace(translation) && batch.UserStructuredInput.Contains($"[KEY:{key}]"))
                {
                    translatedDictionary[key] = translation;
                }
            }
        }

        return new ApiTranslationResponse { IsSuccess = true, Translations = translatedDictionary };
    }

    private static string FindSourceTextForKey(string key, ResxFileInfo sourceFile, List<ResxFileInfo> filesInGroup)
    {
        var mainEntry = sourceFile.Entries.FirstOrDefault(e => e.Key == key);
        if (mainEntry != null && !string.IsNullOrWhiteSpace(mainEntry.Value))
        {
            return mainEntry.Value;
        }

        foreach (var file in filesInGroup)
        {
            var siblingEntry = file.Entries.FirstOrDefault(e => e.Key == key);
            if (siblingEntry != null && !string.IsNullOrWhiteSpace(siblingEntry.Value))
            {
                return siblingEntry.Value;
            }
        }

        // Fallback: Schlüssel selbst (bei "Satz-Schlüsseln" wie "full name" ist das der Text)
        return key;
    }
}
