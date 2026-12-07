namespace NetAI.ResxTranslator.Core.Models;

public class ApiTranslationItem
{
    public string Key { get; set; } = string.Empty;
    public string SourceText { get; set; } = string.Empty;

    /// <summary><c>&lt;comment&gt;</c> aus der .resx (Hinweis für den Übersetzer), sonst leer.</summary>
    public string Comment { get; set; } = string.Empty;
}