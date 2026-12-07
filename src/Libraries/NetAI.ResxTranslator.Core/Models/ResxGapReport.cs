namespace NetAI.ResxTranslator.Core.Models;

/// <summary>Ergebnis eines Trockenlaufs (<see cref="ResxTranslationOrchestrator.AnalyzeGaps" />): Lücken je Sprachdatei, ohne LLM-Aufruf.</summary>
public class ResxGapReport
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public List<ResxFileGaps> Files { get; set; } = new();
}

public class ResxFileGaps
{
    public string FilePath { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;

    /// <summary>Die Datei existiert noch nicht und würde für eine konfigurierte Sprache neu angelegt.</summary>
    public bool IsNewFile { get; set; }

    /// <summary>Schlüssel, die ein Lauf beim LLM anfragen würde.</summary>
    public List<string> MissingKeys { get; set; } = new();
}
