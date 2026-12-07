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

        if (settings.DryRun)
        {
            return DryRun(orchestrator, projectDir, config, log, settings);
        }

        // Ctrl+C: Prozess nicht hart beenden, sondern den Lauf abbrechen – bereits gelieferte Übersetzungen
        // werden noch gespeichert, keine Datei bleibt halb geschrieben, Exitcode 130.
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        Task<ResxTranslationResult> Run() => orchestrator.ProcessProject(projectDir, config, log, cts.Token);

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
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }

        if (cts.IsCancellationRequested)
        {
            WriteResult(settings, success: false, error: "Cancelled.");
            return ExitCodes.Cancelled;
        }

        if (result.Success)
        {
            WriteResult(settings, success: true, error: null);
            return ExitCodes.Success;
        }

        WriteResult(settings, success: false, error: $"Translation failed: {result.ErrorMessage ?? "unknown error"}");
        return ExitCodes.TranslationFailed;
    }

    /// <summary><c>--dry-run</c>: Lücken je Datei anzeigen, ohne LLM-Aufruf und ohne Dateien zu ändern.</summary>
    private static int DryRun(ResxTranslationOrchestrator orchestrator, string projectDir, AiTestingConfig config, Action<string>? log,
        TranslateCommandSettings settings)
    {
        var report = orchestrator.AnalyzeGaps(projectDir, config.Translator ?? new TranslatorConfig(), log);
        if (!report.Success)
        {
            WriteResult(settings, success: false, error: $"Analysis failed: {report.ErrorMessage ?? "unknown error"}");
            return ExitCodes.TranslationFailed;
        }

        var files = report.Files.Select(f => new
        {
            file = Path.GetRelativePath(projectDir, f.FilePath),
            language = f.Language,
            newFile = f.IsNewFile,
            missingKeys = f.MissingKeys
        }).ToList();

        if (settings.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { success = true, error = (string?)null, dryRun = true, files }, JsonOpts));
            return ExitCodes.Success;
        }

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine("[green]✓ Nothing to translate.[/] [grey](dry run, nothing was changed)[/]");
            return ExitCodes.Success;
        }

        var table = new Table().AddColumn("File").AddColumn("Language").AddColumn(new TableColumn("Missing").RightAligned());
        foreach (var f in files)
        {
            var name = Markup.Escape(f.file) + (f.newFile ? " [yellow](new)[/]" : string.Empty);
            table.AddRow(name, Markup.Escape(f.language), f.missingKeys.Count.ToString());
        }

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine(
            $"[blue]{files.Sum(f => f.missingKeys.Count)} missing translation(s) in {files.Count} file(s).[/] [grey](dry run, nothing was changed)[/]");
        return ExitCodes.Success;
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
