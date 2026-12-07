using Microsoft.Build.Framework;
using NetAI.ResxTranslator.Core;
using NetAI.ResxTranslator.Core.Config;
using Task = Microsoft.Build.Utilities.Task;

namespace NetAI.ResxTranslator.Tasks;

public class ResxTranslatorTask : Task, ICancelableTask
{
    private readonly CancellationTokenSource _cancellation = new();

    [Required] public string ProjectDir { get; set; } = string.Empty;

    // Nur noch das, was sich aus dem Build-Kontext ergibt,
    // bleibt als MSBuild-Property. Alles andere kommt aus aitranssettings.json.
    public string? CurrentConfiguration { get; set; }
    public bool IsPublishing { get; set; }

    // Hinweis: *_wpftmp-Projekte werden bereits in der .targets ausgeschlossen (nach Projektname).
    // Die frühere Prüfung auf ProjectDir.EndsWith("_wpftmp") konnte nie greifen (ProjectDir endet auf '/').
    public override bool Execute()
    {
        AiTestingConfig config;
        try
        {
            config = AiSettingsLoader.Load(ProjectDir);
        }
        catch (Exception ex)
        {
            Log.LogError($"[ResxTranslator] {AiSettingsLoader.FileName} could not be loaded: {ex.Message}");
            return false;
        }

        var translatorConfig = config.Translator ?? new TranslatorConfig();

        if (!ShouldRun(translatorConfig.Mode))
        {
            Log.LogMessage(MessageImportance.High,
                $"🤖 [ResxTranslator] Skipped. The current state (Config={CurrentConfiguration}, Publish={IsPublishing}) " +
                $"is not included in the allowed modes '{translatorConfig.Mode}'.");
            return true;
        }

        Log.LogMessage(MessageImportance.High, "🤖 [ResxTranslator] Mode condition met. Starting analysis...");

        if (!string.IsNullOrEmpty(translatorConfig.Context))
        {
            Log.LogMessage(MessageImportance.High, $"[ResxTranslator] App context received: {translatorConfig.Context}");
        }

        if (!string.IsNullOrEmpty(translatorConfig.GlossaryPath))
        {
            Log.LogWarning($"ResxTranslator: 'translator.glossaryPath' is reserved and currently ignored ('{translatorConfig.GlossaryPath}').");
        }

        var collectedIssues = new List<string>();

        var result = new ResxTranslationOrchestrator()
            .ProcessProject(ProjectDir, translatorConfig, message => ForwardToMsBuild(message, collectedIssues), config.AiConfiguration,
                _cancellation.Token)
            .GetAwaiter().GetResult();

        if (_cancellation.IsCancellationRequested)
        {
            // Build abgebrochen (Ctrl+C / VS "Abbrechen"): kein zusätzlicher Fehler, MSBuild meldet den Abbruch selbst.
            return false;
        }

        if (!result.Success)
        {
            Log.LogError($"ResxTranslator fatal error: {result.ErrorMessage}");
            collectedIssues.Add($"[FATAL ERROR] {result.ErrorMessage}");
        }

        var uniqueIssues = collectedIssues.Distinct().ToList();
        if (uniqueIssues.Count > 0)
        {
            TryOpenSummaryLog(uniqueIssues);
        }

        return result.Success;
    }

    /// <summary>Wird von MSBuild bei Build-Abbruch aufgerufen; bricht laufende LLM-Anfragen ab.</summary>
    public void Cancel()
    {
        _cancellation.Cancel();
    }

    /// <summary>'all' oder kommagetrennt 'debug', 'release', 'publish'. Leer gilt als 'all'.</summary>
    private bool ShouldRun(string? mode)
    {
        var activeModes = new HashSet<string>(
            (string.IsNullOrWhiteSpace(mode) ? "all" : mode!).Split(',').Select(m => m.Trim()).Where(m => m.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        var configuration = (CurrentConfiguration ?? "Debug").ToLowerInvariant();

        Log.LogMessage(MessageImportance.High,
            $"[ResxTranslator] Mode check: Config={configuration}, IsPublish={IsPublishing}, Active modes=[{string.Join(", ", activeModes)}]");

        if (activeModes.Contains("all"))
        {
            return true;
        }

        if (IsPublishing)
        {
            return activeModes.Contains("publish");
        }

        return configuration is "debug" or "release" && activeModes.Contains(configuration);
    }

    private void ForwardToMsBuild(string message, List<string> collectedIssues)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        switch (TranslatorLog.Classify(message))
        {
            case TranslatorLogLevel.Error:
                var error = TranslatorLog.StripPrefix(message);
                Log.LogError($"ResxTranslator: {error}");
                collectedIssues.Add($"[ERROR] {error}");
                break;

            case TranslatorLogLevel.Warning:
                var warning = TranslatorLog.StripPrefix(message);
                Log.LogWarning($"ResxTranslator: {warning}");
                collectedIssues.Add($"[WARNING] {warning}");
                break;

            default:
                Log.LogMessage(MessageImportance.High, message);
                break;
        }
    }

    private void TryOpenSummaryLog(List<string> issues)
    {
        /* unverändert */
    }
}
