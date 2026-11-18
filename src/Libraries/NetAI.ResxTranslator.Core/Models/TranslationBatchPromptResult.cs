namespace NetAI.ResxTranslator.Core.Models;

public class TranslationBatchPromptResult
{
    public string SystemPrompt { get; set; } = string.Empty;
    public string UserStructuredInput { get; set; } = string.Empty;

    /// <summary>Die in diesem Batch angefragten Einträge (Basis für die Anti-Halluzinations-Prüfung der Antwort).</summary>
    public IReadOnlyList<ApiTranslationItem> Items { get; set; } = Array.Empty<ApiTranslationItem>();
}
