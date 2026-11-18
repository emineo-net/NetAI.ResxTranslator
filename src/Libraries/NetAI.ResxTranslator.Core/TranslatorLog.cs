namespace NetAI.ResxTranslator.Core;

public enum TranslatorLogLevel
{
    Info,
    Warning,
    Error
}

/// <summary>
///     Die Log-Präfixe sind der Vertrag zwischen Core und den Hosts (MSBuild-Task, CLI): Die Hosts
///     entscheiden anhand des Präfixes, ob eine Meldung Info, Warnung oder Fehler ist.
///     Core schreibt ausschließlich über die Erweiterungsmethoden, Hosts klassifizieren über <see cref="Classify" />.
/// </summary>
public static class TranslatorLog
{
    public const string InfoPrefix = "[AI-Translator]";
    public const string WarningPrefix = "[AI-Translator Warning]";
    public const string ErrorPrefix = "[AI-Translator Error]";
    public const string CriticalPrefix = "[AI-Translator CRITICAL]";

    public static void Info(this Action<string>? log, string message) => log?.Invoke($"{InfoPrefix} {message}");

    public static void Warning(this Action<string>? log, string message) => log?.Invoke($"{WarningPrefix} {message}");

    public static void Error(this Action<string>? log, string message) => log?.Invoke($"{ErrorPrefix} {message}");

    public static TranslatorLogLevel Classify(string message)
    {
        if (message.Contains(ErrorPrefix) || message.Contains(CriticalPrefix))
        {
            return TranslatorLogLevel.Error;
        }

        return message.Contains(WarningPrefix) ? TranslatorLogLevel.Warning : TranslatorLogLevel.Info;
    }

    /// <summary>Entfernt alle Präfixe, z. B. für MSBuild-Fehler/-Warnungen, die ihre Stufe selbst anzeigen.</summary>
    public static string StripPrefix(string message)
    {
        return message.Replace(ErrorPrefix, string.Empty)
            .Replace(CriticalPrefix, string.Empty)
            .Replace(WarningPrefix, string.Empty)
            .Replace(InfoPrefix, string.Empty)
            .Trim();
    }
}
