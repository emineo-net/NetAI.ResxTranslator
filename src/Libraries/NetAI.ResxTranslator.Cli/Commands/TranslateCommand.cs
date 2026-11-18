using System.Text.Json;
using NetAI.ResxTranslator.Cli.Logging;
using NetAI.ResxTranslator.Core;
using NetAI.ResxTranslator.Core.Config;
using NetAI.ResxTranslator.Core.Models;
using Spectre.Console;
using Spectre.Console.Cli;

namespace NetAI.ResxTranslator.Cli.Commands;

public sealed class TranslateCommand : AsyncCommand<TranslateCommandSettings>
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public override async Task<int> ExecuteAsync(CommandContext context, TranslateCommandSettings settings)
    {
        if (settings.NoColor)
        {
            // Gilt für alle Spectre-Ausgaben (Status, Ergebnis, Logs) – nicht nur für die Logzeilen.
            AnsiConsole.Profile.Capabilities.ColorSystem = ColorSystem.NoColors;
        }

        var projectDir = Path.GetFullPath(settings.ProjectDir);

        if (!Directory.Exists(projectDir))
        {
            WriteResult(settings, success: false, error: $"Project directory not found: {projectDir}");
            return ExitCodes.ConfigurationError;
        }

        AiTestingConfig config;
        try
        {
            config = LoadConfig(projectDir, settings.ConfigPath);
        }
        catch (Exception ex)
        {
            WriteResult(settings, success: false, error: $"Config error: {ex.Message}");
            return ExitCodes.ConfigurationError;
        }

        var log = BuildLog(settings);
        var orchestrator = new ResxTranslationOrchestrator();
        Task<ResxTranslationResult> Run() => orchestrator.ProcessProject(projectDir, config, log);

        if (!settings.Json)
        {
            AnsiConsole.MarkupLine($"[blue]Translating .resx files in[/] [grey]{Markup.Escape(projectDir)}[/]");
        }

        ResxTranslationResult result;
        try
        {
            result = settings.Json
                ? await Run().ConfigureAwait(false)
                : await AnsiConsole.Status()
                    .Spinner(Spinner.Known.Dots)
                    .SpinnerStyle(Style.Parse("blue"))
                    .StartAsync($"Translating [yellow]{Markup.Escape(Path.GetFileName(projectDir))}[/]…", _ => Run())
                    .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            WriteResult(settings, success: false, error: $"Translation failed: {ex.Message}");
            return ExitCodes.UnhandledError;
        }

        if (result.Success)
        {
            WriteResult(settings, success: true, error: null);
            return ExitCodes.Success;
        }

        WriteResult(settings, success: false, error: $"Translation failed: {result.ErrorMessage ?? "unknown error"}");
        return ExitCodes.TranslationFailed;
    }

    // ---------------------------------------------------------------------
    // Config loading
    // ---------------------------------------------------------------------

    /// <summary><c>--config FILE</c>, sonst die nächste aitranssettings.json aufwärts ab <paramref name="projectDir" />.</summary>
    private static AiTestingConfig LoadConfig(string projectDir, string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return AiSettingsLoader.LoadFile(Path.GetFullPath(explicitPath));
        }

        for (var dir = new DirectoryInfo(projectDir); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, AiSettingsLoader.FileName)))
            {
                return AiSettingsLoader.Load(dir.FullName);
            }
        }

        throw new FileNotFoundException($"No {AiSettingsLoader.FileName} found in '{projectDir}' or any parent directory.");
    }

    // ---------------------------------------------------------------------
    // Logging + output
    // ---------------------------------------------------------------------

    private static Action<string>? BuildLog(TranslateCommandSettings settings)
    {
        if (settings.Json)
        {
            return settings.Verbose ? msg => Console.Error.WriteLine(msg) : null;
        }

        return new SpectreLog(settings.Verbose).Info;
    }

    private static void WriteResult(TranslateCommandSettings settings, bool success, string? error)
    {
        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { success, error }, JsonOpts));
        }
        else if (success)
        {
            AnsiConsole.MarkupLine("[green]✓ Translation complete.[/]");
        }
        else
        {
            AnsiConsole.MarkupLine($"[red]✗ {Markup.Escape(error ?? "unknown error")}[/]");
        }
    }
}
