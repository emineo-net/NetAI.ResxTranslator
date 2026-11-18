using Newtonsoft.Json;

namespace NetAI.ResxTranslator.Core.Config;

public static class AiSettingsLoader
{
    /// <summary>Name der Konfigurationsdatei im Projektverzeichnis.</summary>
    public const string FileName = "aitranssettings.json";

    /// <summary>Lädt <see cref="FileName" /> aus <paramref name="projectDir" />.</summary>
    public static AiTestingConfig Load(string projectDir)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            throw new ArgumentException("ProjectDir darf nicht leer sein.", nameof(projectDir));
        }

        var path = Path.Combine(projectDir, FileName);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"{FileName} wurde in '{projectDir}' nicht gefunden.", path);
        }

        return LoadFile(path);
    }

    /// <summary>Lädt, normalisiert und validiert eine Konfigurationsdatei unter einem beliebigen Pfad.</summary>
    public static AiTestingConfig LoadFile(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Konfigurationsdatei '{path}' wurde nicht gefunden.", path);
        }

        var config = JsonConvert.DeserializeObject<AiTestingConfig>(File.ReadAllText(path))
                     ?? throw new InvalidOperationException($"'{path}' konnte nicht geparst werden.");

        config.AiConfiguration?.Normalize();
        config.AiConfiguration?.Validate();

        return config;
    }
}
