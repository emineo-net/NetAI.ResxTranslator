using NetAI.ResxTranslator.Core;
using Spectre.Console;

namespace NetAI.ResxTranslator.Cli.Logging;

public sealed class SpectreLog(bool verbose)
{
    public void Info(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        // Warnings and errors (including CRITICAL) are always shown; everything else only with --verbose.
        if (!verbose && TranslatorLog.Classify(message) == TranslatorLogLevel.Info) return;

        // --no-color is applied globally via AnsiConsole.Profile in TranslateCommand.
        AnsiConsole.MarkupLine($"[grey]{Markup.Escape(message)}[/]");
    }
}
