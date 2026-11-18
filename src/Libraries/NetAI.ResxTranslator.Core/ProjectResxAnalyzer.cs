using System.Text;
using System.Xml;
using System.Xml.Linq;
using NetAI.ResxTranslator.Core.Models;

namespace NetAI.ResxTranslator.Core;

public class ProjectResxAnalyzer
{
    public List<string> FindResxFiles(string projectDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
            {
                return new List<string>();
            }

            return Directory.GetFiles(projectDir, "*.resx", SearchOption.AllDirectories).Where(file =>
                !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                !file.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}")).ToList();
        }
        catch (Exception)
        {
            return new List<string>();
        }
    }

    //public string DetermineDefaultLanguage(string projectDir)
    //{
    //    const string globalFallback = "en";
    //    try
    //    {
    //        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
    //        {
    //            return globalFallback;
    //        }

    //        var csprojFile = Directory.GetFiles(projectDir, "*.csproj").FirstOrDefault();
    //        if (csprojFile != null && File.Exists(csprojFile))
    //        {
    //            var doc = XDocument.Load(csprojFile);
    //            var neutralLanguageElement = doc.Descendants("NeutralLanguage").FirstOrDefault();

    //            if (neutralLanguageElement != null && !string.IsNullOrWhiteSpace(neutralLanguageElement.Value))
    //            {
    //                string val = neutralLanguageElement.Value.Trim();
    //                if (IsValidCultureCode(val))
    //                {
    //                    return val;
    //                }
    //            }
    //        }
    //    }
    //    catch { /* fallback */ }

    //    return globalFallback;
    //}

    //public List<string> DetermineSupportedLanguages(string projectDir, Action<string>? logInfo = null)
    //{
    //    var result = new List<string>();
    //    try
    //    {
    //        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
    //        {
    //            logInfo?.Invoke($"[AI-Translator Error] Project directory '{projectDir}' does not exist.");
    //            return result;
    //        }

    //        var csprojFile = Directory.GetFiles(projectDir, "*.csproj").FirstOrDefault();
    //        if (csprojFile == null || !File.Exists(csprojFile))
    //        {
    //            logInfo?.Invoke($"[AI-Translator] No .csproj file found in '{projectDir}' - <SupportedLanguage> could not be read.");
    //            return result;
    //        }

    //        var doc = XDocument.Load(csprojFile);

    //        var element = doc.Descendants("SupportedLanguage").FirstOrDefault()
    //                      ?? doc.Descendants("SupportedLanguages").FirstOrDefault();

    //        if (element == null || string.IsNullOrWhiteSpace(element.Value))
    //        {
    //            logInfo?.Invoke($"[AI-Translator] No <SupportedLanguage> tag found in '{Path.GetFileName(csprojFile)}' or it is empty.");
    //            logInfo?.Invoke($"[AI-Translator Warning] No <SupportedLanguage> tag found in '{Path.GetFileName(csprojFile)}' or it is empty.");
    //            return result;
    //        }

    //        var rawLanguages = element.Value.Split(',');
    //        foreach (var lang in rawLanguages)
    //        {
    //            string trimmed = lang.Trim();
    //            if (trimmed.Length > 0)
    //            {
    //                if (IsValidCultureCode(trimmed))
    //                {
    //                    if (!result.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
    //                    {
    //                        result.Add(trimmed);
    //                    }
    //                }
    //                else
    //                {
    //                    logInfo?.Invoke($"[AI-Translator Warning] Invalid language code '{trimmed}' in <SupportedLanguage> tag ignored.");
    //                }
    //            }
    //        }
    //    }
    //    catch (XmlException ex)
    //    {
    //        logInfo?.Invoke($"[AI-Translator Error] The .csproj file is not valid XML: {ex.Message}");
    //    }
    //    // NEU: Lässt unsere spezifische Exception unverändert nach oben durchschlagen
    //    catch (InvalidDataException)
    //    {
    //        throw;
    //    }
    //    catch (Exception ex)
    //    {
    //        logInfo?.Invoke($"[AI-Translator Error] Error reading <SupportedLanguage>: {ex.Message}");
    //    }

    //    return result;
    //}

    public List<ResxFileInfo> ReadResxFiles(List<string> resxFilePaths, Action<string>? logInfo = null)
    {
        var result = new List<ResxFileInfo>();

        foreach (var path in resxFilePaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                logInfo?.Invoke($"[AI-Translator Warning] File skipped, path does not exist: '{path}'");
                continue;
            }

            ResxFileInfo resxFile;
            try
            {
                resxFile = new ResxFileInfo(path);
                if (resxFile.Entries == null)
                {
                    resxFile.Entries = new List<ResxEntry>();
                }
            }
            catch (Exception ex)
            {
                logInfo?.Invoke($"[AI-Translator Error] Failed to instantiate ResxFileInfo for '{path}': {ex.Message}");
                continue;
            }

            try
            {
                var doc = XDocument.Load(path);
                var dataElements = doc.Descendants("data");

                foreach (var element in dataElements)
                {
                    var nameAttribute = element.Attribute("name")?.Value;
                    if (string.IsNullOrEmpty(nameAttribute))
                    {
                        continue;
                    }

                    // Nicht-String-Ressourcen (Bilder, Dateiverweise, serialisierte Objekte) sind nicht übersetzbar
                    if (element.Attribute("type") != null || element.Attribute("mimetype") != null)
                    {
                        continue;
                    }

                    var valueElement = element.Element("value")?.Value ?? string.Empty;
                    var commentElement = element.Element("comment")?.Value ?? string.Empty;

                    resxFile.Entries.Add(new ResxEntry
                    {
                        Key = nameAttribute,
                        Value = valueElement,
                        Comment = commentElement,
                        HasTranslation = !string.IsNullOrWhiteSpace(valueElement)
                    });
                }

                result.Add(resxFile);
            }
            catch (XmlException ex)
            {
                logInfo?.Invoke($"[AI-Translator Error] The file '{Path.GetFileName(path)}' is corrupted (invalid XML): {ex.Message}");
            }
            catch (Exception ex)
            {
                logInfo?.Invoke($"[AI-Translator Error] Unexpected error while reading '{Path.GetFileName(path)}': {ex.Message}");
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
                logInfo?.Invoke($"[AI-Translator Error] File to save not found: '{filePath}'");
                return 0;
            }

            if (translatedEntries == null || translatedEntries.Count == 0)
            {
                return 0;
            }

            var originalBytes = File.ReadAllBytes(filePath);
            var hasBom = originalBytes.Length >= 3 && originalBytes[0] == 0xEF && originalBytes[1] == 0xBB && originalBytes[2] == 0xBF;
            var originalText = new UTF8Encoding(false).GetString(originalBytes, hasBom ? 3 : 0, originalBytes.Length - (hasBom ? 3 : 0));
            var newLine = originalText.Contains("\r\n") ? "\r\n" : "\n";
            var trailing = originalText.EndsWith(newLine, StringComparison.Ordinal) ? newLine : string.Empty;

            var doc = XDocument.Parse(originalText, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            if (root == null)
            {
                logInfo?.Invoke($"[AI-Translator Error] File '{Path.GetFileName(filePath)}' has no XML root element.");
                return 0;
            }

            var written = 0;
            foreach (var translation in translatedEntries)
            {
                if (string.IsNullOrWhiteSpace(translation.Value))
                {
                    continue;
                }

                var dataElement = root.Elements("data").FirstOrDefault(e => e.Attribute("name")?.Value == translation.Key);

                if (dataElement != null)
                {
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
                else
                {
                    AppendDataElement(root, translation.Key, translation.Value);
                    written++;
                }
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

            using (var stream = new MemoryStream())
            {
                using (var writer = XmlWriter.Create(stream, writerSettings))
                {
                    doc.Save(writer);
                }

                // Abschließenden Zeilenumbruch nur ergänzen, wenn der Writer ihn nicht schon erhalten hat
                var output = stream.ToArray();
                var trailingBytes = Encoding.UTF8.GetBytes(trailing);
                var endsWithTrailing = output.Length >= trailingBytes.Length &&
                                       output.Skip(output.Length - trailingBytes.Length).SequenceEqual(trailingBytes);
                if (!endsWithTrailing)
                {
                    output = output.Concat(trailingBytes).ToArray();
                }

                File.WriteAllBytes(filePath, output);
            }

            return written;
        }
        catch (XmlException ex)
        {
            logInfo?.Invoke($"[AI-Translator Error] Saving failed, XML of '{Path.GetFileName(filePath)}' is corrupt: {ex.Message}");
        }
        catch (Exception ex)
        {
            logInfo?.Invoke($"[AI-Translator Error] Error writing to '{Path.GetFileName(filePath)}': {ex.Message}");
        }

        return 0;
    }

    /// <summary>Hängt ein neues &lt;data&gt;-Element hinter das letzte vorhandene und übernimmt dessen Einrückung.</summary>
    private static void AppendDataElement(XElement root, string key, string value)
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

            return;
        }

        // Datei ohne <data>-Einträge: vor dem abschließenden Whitespace des Root-Elements einfügen
        if (closingWhitespace != null)
        {
            closingWhitespace.AddBeforeSelf(new XText("\n" + indent), newElement);
        }
        else
        {
            root.Add(newElement);
        }
    }

    public string GetBaseResourceName(string fileName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return string.Empty;
            }

            var withoutExtension = Path.GetFileNameWithoutExtension(fileName);
            var parts = withoutExtension.Split('.');

            if (parts.Length > 1 && IsValidCultureCode(parts[^1]))
            {
                return string.Join(".", parts.Take(parts.Length - 1));
            }

            return withoutExtension;
        }
        catch
        {
            return fileName?.Split('.')[0] ?? string.Empty;
        }
    }

    public string GetLanguageFromFileName(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return "neutral";
            }

            var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(filePath);
            var parts = fileNameWithoutExtension.Split('.');

            if (parts.Length > 1)
            {
                var potentialCulture = parts[^1];
                if (IsValidCultureCode(potentialCulture))
                {
                    return potentialCulture;
                }
            }
        }
        catch
        {
            // ignore
        }

        return "neutral";
    }

    public List<ResxFileInfo> EnsureSupportedLanguageFiles(List<ResxFileInfo> parsedResources, string projectDefaultLang,
        List<string> supportedLanguages, Action<string>? logInfo = null)
    {
        var newFiles = new List<ResxFileInfo>();

        try
        {
            if (supportedLanguages == null || supportedLanguages.Count == 0 || parsedResources == null || parsedResources.Count == 0)
            {
                return newFiles;
            }

            var groups = parsedResources.GroupBy(f => GetBaseResourceName(f.FileName));

            foreach (var group in groups)
            {
                var baseName = group.Key;
                var filesInGroup = group.ToList();

                var existingLanguages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in filesInGroup)
                {
                    var lang = GetLanguageFromFileName(file.FilePath);
                    existingLanguages.Add(lang == "neutral" ? projectDefaultLang : lang);
                }

                var sourceFile = filesInGroup.OrderByDescending(f => f.Entries?.Count(e => !string.IsNullOrWhiteSpace(e.Value)) ?? 0)
                    .FirstOrDefault();

                if (sourceFile == null || !File.Exists(sourceFile.FilePath))
                {
                    continue;
                }

                foreach (var targetLang in supportedLanguages)
                {
                    if (existingLanguages.Contains(targetLang))
                    {
                        continue;
                    }

                    try
                    {
                        var dir = Path.GetDirectoryName(sourceFile.FilePath) ?? string.Empty;
                        var newFileName = $"{baseName}.{targetLang}.resx";
                        var newFilePath = Path.Combine(dir, newFileName);

                        logInfo?.Invoke(
                            $"[AI-Translator] Creating new language file: '{newFileName}' using the header metadata from '{Path.GetFileName(sourceFile.FilePath)}'");

                        var newDocument = XDocument.Load(sourceFile.FilePath);
                        var root = newDocument.Root;
                        if (root == null)
                        {
                            continue;
                        }

                        // Neue Sprachdatei nur mit Header/Schema anlegen, ohne leere <data>-Einträge:
                        // Die Schlüssel werden erst eingetragen, wenn eine Übersetzung vorliegt. Nicht übersetzte
                        // Schlüssel fallen zur Laufzeit so auf die neutrale Ressource zurück statt auf "".
                        root.Elements("data").Remove();

                        newDocument.Save(newFilePath);

                        var nFile = new ResxFileInfo(newFilePath) { Entries = new List<ResxEntry>() };

                        newFiles.Add(nFile);
                    }
                    catch (Exception ex)
                    {
                        logInfo?.Invoke(
                            $"[AI-Translator Error] Could not create language file for '{targetLang}' in group '{baseName}': {ex.Message}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logInfo?.Invoke($"[AI-Translator Error] Error in EnsureSupportedLanguageFiles: {ex.Message}");
        }

        return newFiles;
    }

    private bool IsValidCultureCode(string cultureCode)
    {
        return TranslatorLanguageResolver.IsValidCultureCode(cultureCode);
    }
}