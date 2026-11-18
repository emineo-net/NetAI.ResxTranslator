namespace NetAI.ResxTranslator.Core.Models;

public class ResxEntry
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Comment { get; set; } = string.Empty;

    /// <summary>
    ///     Immer aus <see cref="Value" /> berechnet. (Früher setzbar – ein einmal gesetzter Wert lief
    ///     dann bei späteren Änderungen von <see cref="Value" /> auseinander.)
    /// </summary>
    public bool HasTranslation => !string.IsNullOrWhiteSpace(Value);
}
