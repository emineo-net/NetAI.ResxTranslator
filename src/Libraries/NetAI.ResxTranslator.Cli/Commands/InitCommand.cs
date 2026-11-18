using NetAI.ResxTranslator.Core.Config;
using Spectre.Console;
using Spectre.Console.Cli;

namespace NetAI.ResxTranslator.Cli.Commands;

public sealed class InitCommandSettings : CommandSettings
{
    [CommandArgument(0, "[directory]")]
    public string? Directory { get; init; }
}

/// <summary>
///     Legt aitranssettings.json und das referenzierte Schema an. Die Inhalte sind die Dateien aus dem
///     Tasks-Projekt (als EmbeddedResource eingebunden), damit CLI und NuGet-Paket nicht auseinanderlaufen.
///     Vorhandene Dateien werden nie überschrieben.
/// </summary>
public sealed class InitCommand : Command<InitCommandSettings>
{
    private const string SchemaFileName = "aitranssettings-schema.json";

    public override int Execute(CommandContext context, InitCommandSettings settings)
    {
        var dir = Path.GetFullPath(settings.Directory ?? Directory.GetCurrentDirectory());
        Directory.CreateDirectory(dir);

        WriteTemplate(dir, AiSettingsLoader.FileName);
        WriteTemplate(dir, SchemaFileName);
        return ExitCodes.Success;
    }

    private static void WriteTemplate(string dir, string fileName)
    {
        var target = Path.Combine(dir, fileName);
        if (File.Exists(target))
        {
            AnsiConsole.MarkupLine($"[yellow]{fileName} already exists:[/] {Markup.Escape(target)}");
            return;
        }

        using (var source = typeof(InitCommand).Assembly.GetManifestResourceStream(fileName)
                            ?? throw new InvalidOperationException($"Embedded template '{fileName}' is missing."))
        using (var output = File.Create(target))
        {
            source.CopyTo(output);
        }

        AnsiConsole.MarkupLine($"[green]✓[/] Created {Markup.Escape(target)}");
    }
}
