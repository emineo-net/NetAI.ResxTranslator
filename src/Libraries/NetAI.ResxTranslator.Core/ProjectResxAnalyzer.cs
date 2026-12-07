using System.Text;
using System.Xml;
using System.Xml.Linq;
using NetAI.ResxTranslator.Core.Models;

namespace NetAI.ResxTranslator.Core;

public class ProjectResxAnalyzer
{
    /// <summary>Sprachkennung von .resx-Dateien ohne Kultur-Suffix (z. B. <c>Resources.resx</c>).</summary>
    public const string NeutralLanguage = "neutral";

    private static readonly string[] ExcludedDirectories = { "bin", "obj", ".git" };
    private static readonly char[] DirectorySeparators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

    public List<string> FindResxFiles(string projectDir, Action<string>? logInfo = null)
    {
        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
        {
            return new List<string>();
        }

        try
        {
            var root = Path.GetFullPath(projectDir).TrimEnd(DirectorySeparators);

            // Ausschlüsse nur relativ zum Projektverzeichnis prüfen – liegt das Projekt selbst unter einem
            // Ordner "bin"/"obj", darf das nicht alle Dateien ausschließen.
            return Directory.EnumerateFiles(root, "*.resx", SearchOption.AllDirectories)
                .Where(file => !IsInExcludedDirectory(file.Substring(root.Length)))
                .ToList();
        }
        catch (Exception ex)
        {
            logInfo.Error($"Could not search '{projectDir}' for .resx files: {ex.Message}");
            return new List<string>();
        }
    }

    private static bool IsInExcludedDirectory(string relativePath)
    {
        var relativeDir = Path.GetDirectoryName(relativePath) ?? string.Empty;
        return relativeDir.Split(DirectorySeparators, StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => ExcludedDirectories.Contains(segment, StringComparer.OrdinalIgnoreCase));
    }

    public List<ResxFileInfo> ReadResxFiles(List<string> resxFilePaths, Action<string>? logInfo = null)
    {
        var result = new List<ResxFileInfo>();

        foreach (var path in resxFilePaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                logInfo.Warning($"File skipped, path does not exist: '{path}'");
                continue;
            }

            try
            {
                var resxFile = new ResxFileInfo(path);

                foreach (var element in XDocument.Load(path).Descendants("data"))
                {
                    var name = element.Attribute("name")?.Value;

                    // Nicht-String-Ressourcen (Bilder, Dateiverweise, serialisierte Objekte) sind nicht übersetzbar,
                    // ebenso WinForms-Designer-Metadaten (">>button1.Type", ">>$this.Name", …)
                    if (string.IsNullOrEmpty(name) || name!.StartsWith(">>", StringComparison.Ordinal) ||
                        element.Attribute("type") != null || element.Attribute("mimetype") != null)
                    {
                        continue;
                    }

                    resxFile.Entries.Add(new ResxEntry
                    {
                        Key = name!,
                        Value = element.Element("value")?.Value ?? string.Empty,
                        Comment = element.Element("comment")?.Value ?? string.Empty
                    });
                }

                result.Add(resxFile);
            }
            catch (XmlException ex)
            {
                logInfo.Error($"The file '{Path.GetFileName(path)}' is corrupted (invalid XML): {ex.Message}");
            }
            catch (Exception ex)
            {
                logInfo.Error($"Unexpected error while reading '{Path.GetFileName(path)}': {ex.Message}");
            }
        }

        return result;
    }

    /// <summary>
    ///     Trägt Übersetzungen ein – ausschließlich in leere oder fehlende Einträge. Vorhandene, nicht leere Werte
    ///     werden nie überschrieben. Formatierung, Zeilenenden, BOM und Kommentare der Datei bleiben erhalten;
    ///     geschrieben wird nur, wenn sich tatsächlich etwas geändert hat.
    /// </summary>
    /// <returns>Anzahl der tatsächlich eingetragenen Werte.</returns>
    public int SaveTranslations(string filePath, List<ResxEntry> translatedEntries, Action<string>? logInfo = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                logInfo.Error($"File to save not found: '{filePath}'");
                return 0;
            }

            if (translatedEntries == null || translatedEntries.Count == 0)
            {
                return 0;
            }

            var originalBytes = File.ReadAllBytes(filePath);
            var hasBom = originalBytes.Length >= 3 && originalBytes[0] == 0xEF && originalBytes[1] == 0xBB && originalBytes[2] == 0xBF;
            var bomLength = hasBom ? 3 : 0;
            var originalText = new UTF8Encoding(false).GetString(originalBytes, bomLength, originalBytes.Length - bomLength);
            var newLine = originalText.Contains("\r\n") ? "\r\n" : "\n";
            var keepTrailingNewLine = originalText.EndsWith(newLine, StringComparison.Ordinal);

            var doc = XDocument.Parse(originalText, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            if (root == null)
            {
                logInfo.Error($"File '{Path.GetFileName(filePath)}' has no XML root element.");
                return 0;
            }

            // Einmal indizieren statt pro Übersetzung alle <data> zu durchsuchen; bei Duplikaten gilt das erste.
            var dataByName = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var element in root.Elements("data"))
            {
                var name = element.Attribute("name")?.Value;
                if (name != null && !dataByName.ContainsKey(name))
                {
                    dataByName[name] = element;
                }
            }

            var written = 0;
            foreach (var translation in translatedEntries.Where(t => t.HasTranslation))
            {
                if (!dataByName.TryGetValue(translation.Key, out var dataElement))
                {
                    dataByName[translation.Key] = AppendDataElement(root, translation.Key, translation.Value);
                    written++;
                    continue;
                }

                var valueElement = dataElement.Element("value");
                if (valueElement == null)
                {
                    dataElement.Add(new XElement("value", translation.Value));
                    written++;
                }
                else if (string.IsNullOrWhiteSpace(valueElement.Value))
                {
                    valueElement.Value = translation.Value;
                    written++;
                }
                // sonst: vorhandene Übersetzung – niemals überschreiben
            }

            if (written == 0)
            {
                return 0;
            }

            var writerSettings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(hasBom),
                OmitXmlDeclaration = doc.Declaration == null,
                Indent = false,
                NewLineChars = newLine,
                NewLineHandling = newLine == "\r\n" ? NewLineHandling.Replace : NewLineHandling.None
            };

            using var stream = new MemoryStream();
            using (var writer = XmlWriter.Create(stream, writerSettings))
            {
                doc.Save(writer);
            }

            // Abschließenden Zeilenumbruch nur ergänzen, wenn der Writer ihn nicht schon erhalten hat
            if (keepTrailingNewLine && !EndsWith(stream, newLine))
            {
                var newLineBytes = Encoding.ASCII.GetBytes(newLine);
                stream.Write(newLineBytes, 0, newLineBytes.Length);
            }

            WriteAllBytesAtomic(filePath, stream.ToArray());
            return written;
        }
        catch (XmlException ex)
        {
            logInfo.Error($"Saving failed, XML of '{Path.GetFileName(filePath)}' is corrupt: {ex.Message}");
        }
        catch (Exception ex)
        {
            logInfo.Error($"Error writing to '{Path.GetFileName(filePath)}': {ex.Message}");
        }

        return 0;
    }

    /// <summary>
    ///     Schreibt erst in eine temporäre Datei im selben Ordner und ersetzt dann das Original. Wird der Prozess
    ///     währenddessen beendet, bleibt die .resx vollständig erhalten statt abgeschnitten zu werden.
    /// </summary>
    private static void WriteAllBytesAtomic(string filePath, byte[] content)
    {
        var tempPath = Path.Combine(Path.GetDirectoryName(filePath) ?? string.Empty,
            $".{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tempPath, content);
            File.Replace(tempPath, filePath, null);
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
        {
            // z. B. Dateisysteme ohne Replace-Unterstützung: wie bisher direkt schreiben
            File.WriteAllBytes(filePath, content);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static bool EndsWith(MemoryStream stream, string asciiSuffix)
    {
        var buffer = stream.GetBuffer();
        var length = (int)stream.Length;
        if (length < asciiSuffix.Length)
        {
            return false;
        }

        for (var i = 0; i < asciiSuffix.Length; i++)
        {
            if (buffer[length - asciiSuffix.Length + i] != asciiSuffix[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Hängt ein neues &lt;data&gt;-Element hinter das letzte vorhandene und übernimmt dessen Einrückung.</summary>
    private static XElement AppendDataElement(XElement root, string key, string value)
    {
        var lastData = root.Elements("data").LastOrDefault();
        var closingWhitespace = root.LastNode as XText;
        if (closingWhitespace != null && !string.IsNullOrWhiteSpace(closingWhitespace.Value))
        {
            closingWhitespace = null;
        }

        // Einrückung vom letzten <data> übernehmen, sonst vom letzten Kind-Element (z. B. <resheader>)
        var referenceElement = lastData ?? root.Elements().LastOrDefault();
        var precedingWhitespace = (referenceElement?.PreviousNode as XText)?.Value ?? string.Empty;
        var lastNewLine = precedingWhitespace.LastIndexOf('\n');
        var indent = lastNewLine >= 0 ? precedingWhitespace.Substring(lastNewLine + 1) : string.Empty;
        var formatted = lastNewLine >= 0;

        var newElement = formatted
            ? new XElement("data", new XAttribute("name", key), new XAttribute(XNamespace.Xml + "space", "preserve"),
                new XText("\n" + indent + "  "), new XElement("value", value), new XText("\n" + indent))
            : new XElement("data", new XAttribute("name", key), new XAttribute(XNamespace.Xml + "space", "preserve"),
                new XElement("value", value));

        if (lastData != null)
        {
            if (formatted)
            {
                lastData.AddAfterSelf(new XText("\n" + indent), newElement);
            }
            else
            {
                lastData.AddAfterSelf(newElement);
            }
        }
        // Datei ohne <data>-Einträge: vor dem abschließenden Whitespace des Root-Elements einfügen
        else if (closingWhitespace != null)
        {
            closingWhitespace.AddBeforeSelf(new XText("\n" + indent), newElement);
        }
        else
        {
            root.Add(newElement);
        }

        return newElement;
    }

    public string GetBaseResourceName(string fileName)
    {
        return string.IsNullOrWhiteSpace(fileName) ? string.Empty : SplitFileName(fileName).BaseName;
    }

    /// <returns>Kultur aus dem Dateinamen oder <see cref="NeutralLanguage" />.</returns>
    public string GetLanguageFromFileName(string filePath)
    {
        return string.IsNullOrWhiteSpace(filePath) ? NeutralLanguage : SplitFileName(filePath).Culture ?? NeutralLanguage;
    }

    /// <returns>Kultur aus dem Dateinamen; neutrale Dateien gelten als <paramref name="defaultLanguage" />.</returns>
    public string GetEffectiveLanguage(string filePath, string defaultLanguage)
    {
        return SplitFileName(filePath).Culture ?? defaultLanguage;
    }

    /// <summary>
    ///     Schlüssel für eine Ressourcen-Gruppe: gleiche Basis-Ressource im selben Ordner
    ///     (<c>Resources.resx</c>, <c>Resources.de.resx</c>, …). Zu vergleichen mit <see cref="StringComparer.OrdinalIgnoreCase" />.
    /// </summary>
    public string GetGroupKey(ResxFileInfo file)
    {
        return Path.Combine(Path.GetDirectoryName(file.FilePath) ?? string.Empty, GetBaseResourceName(file.FileName));
    }

    private static (string BaseName, string? Culture) SplitFileName(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var lastDot = name.LastIndexOf('.');
        if (lastDot > 0)
        {
            var candidate = name.Substring(lastDot + 1);
            if (TranslatorLanguageResolver.IsValidCultureCode(candidate))
            {
                return (name.Substring(0, lastDot), candidate);
            }
        }

        return (name, null);
    }

    public List<ResxFileInfo> EnsureSupportedLanguageFiles(List<ResxFileInfo> parsedResources, string projectDefaultLang,
        List<string> supportedLanguages, Action<string>? logInfo = null)
    {
        return CollectNewLanguageFiles(parsedResources, projectDefaultLang, supportedLanguages, logInfo, create: true);
    }

    /// <summary>
    ///     Wie <see cref="EnsureSupportedLanguageFiles" />, legt aber nichts an: liefert die Sprachdateien, die ein
    ///     Lauf neu erzeugen würde (für Trockenläufe).
    /// </summary>
    public List<ResxFileInfo> PlanSupportedLanguageFiles(List<ResxFileInfo> parsedResources, string projectDefaultLang,
        List<string> supportedLanguages, Action<string>? logInfo = null)
    {
        return CollectNewLanguageFiles(parsedResources, projectDefaultLang, supportedLanguages, logInfo, create: false);
    }

    private List<ResxFileInfo> CollectNewLanguageFiles(List<ResxFileInfo> parsedResources, string projectDefaultLang,
        List<string> supportedLanguages, Action<string>? logInfo, bool create)
    {
        var newFiles = new List<ResxFileInfo>();

        if (supportedLanguages == null || supportedLanguages.Count == 0 || parsedResources == null || parsedResources.Count == 0)
        {
            return newFiles;
        }

        // Gleiche Gruppierung wie im Orchestrator (Ordner + Basisname). Früher nur nach Basisname: Gleichnamige
        // Ressourcen in verschiedenen Ordnern wurden vermischt und neue Sprachdateien nur in einem Ordner angelegt.
        foreach (var group in parsedResources.GroupBy(GetGroupKey, StringComparer.OrdinalIgnoreCase))
        {
            // Ohne einen einzigen übersetzbaren Text (z. B. Form.resx nur mit Icons) entstünden nur leere Sprachdateien
            if (!group.Any(f => f.Entries.Any(e => e.HasTranslation)))
            {
                continue;
            }

            var existingLanguages = new HashSet<string>(
                group.Select(f => GetEffectiveLanguage(f.FilePath, projectDefaultLang)), StringComparer.OrdinalIgnoreCase);

            var sourceFile = group.OrderByDescending(f => f.Entries.Count(e => e.HasTranslation)).First();
            if (!File.Exists(sourceFile.FilePath))
            {
                continue;
            }

            var baseName = GetBaseResourceName(sourceFile.FileName);
            var dir = Path.GetDirectoryName(sourceFile.FilePath) ?? string.Empty;

            foreach (var targetLang in supportedLanguages.Where(lang => !existingLanguages.Contains(lang)))
            {
                try
                {
                    var newFileName = $"{baseName}.{targetLang}.resx";
                    var newFilePath = Path.Combine(dir, newFileName);

                    // Existiert die Datei, konnte sie nur nicht gelesen werden (z. B. Merge-Konfliktmarker) –
                    // niemals mit einem leeren Gerüst überschreiben, sonst gehen alle Übersetzungen verloren.
                    if (File.Exists(newFilePath))
                    {
                        logInfo.Warning($"Language file '{newFileName}' exists but could not be read - left untouched. Fix the file and run again.");
                        continue;
                    }

                    if (!create)
                    {
                        newFiles.Add(new ResxFileInfo(newFilePath));
                        continue;
                    }

                    logInfo.Info($"Creating new language file: '{newFileName}' using the header metadata from '{sourceFile.FileName}'");

                    var newDocument = XDocument.Load(sourceFile.FilePath);
                    if (newDocument.Root == null)
                    {
                        continue;
                    }

                    // Neue Sprachdatei nur mit Header/Schema anlegen, ohne leere <data>-Einträge:
                    // Die Schlüssel werden erst eingetragen, wenn eine Übersetzung vorliegt. Nicht übersetzte
                    // Schlüssel fallen zur Laufzeit so auf die neutrale Ressource zurück statt auf "".
                    newDocument.Root.Elements("data").Remove();
                    newDocument.Save(newFilePath);

                    newFiles.Add(new ResxFileInfo(newFilePath));
                }
                catch (Exception ex)
                {
                    logInfo.Error($"Could not create language file for '{targetLang}' in group '{baseName}': {ex.Message}");
                }
            }
        }

        return newFiles;
    }
}
