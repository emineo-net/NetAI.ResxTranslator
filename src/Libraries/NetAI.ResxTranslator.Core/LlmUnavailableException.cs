namespace NetAI.ResxTranslator.Core;

/// <summary>
///     Der LLM-Endpoint ist nicht erreichbar oder hat das Zeitlimit überschritten. Der Lauf wird dann
///     abgebrochen, statt jede weitere Datei erneut (ggf. bis zum Timeout) gegen den toten Endpoint laufen zu lassen.
/// </summary>
public class LlmUnavailableException : Exception
{
    public LlmUnavailableException(string message, Exception? innerException = null) : base(message, innerException)
    {
    }
}
