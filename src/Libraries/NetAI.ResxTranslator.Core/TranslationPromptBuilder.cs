using System.Text;
using NetAI.ResxTranslator.Core.Config;
using NetAI.ResxTranslator.Core.Models;

namespace NetAI.ResxTranslator.Core;

public class TranslationPromptBuilder
{
    public const string DefaultDomain = "General Software UI";

    private const int BatchSize = 20;
    private const int DomainSampleSize = 15;
    private const int MaxDomainLength = 50;
    private const int MaxCommentLength = 300;

    private const string DomainAnalysisSystemPrompt = """
                                                      You are a linguistic analyzer. Analyze the following software localization strings and determine the primary industry, topic, or domain (e.g., Medical, Finance, Automotive, Gaming, E-Commerce, General IT).
                                                      Respond with ONLY the name of the domain in 1-3 words. Do NOT write full sentences or explanations.
                                                      """;

    private const string FormattingRules = """
                                           ### FORMATTING RULES (STRICT COMPLIANCE REQUIRED):
                                           1. Respond EXCLUSIVELY in the requested structured text format.
                                           2. Every single output line MUST start with the exact prefix: `[KEY:identifier] ` followed immediately by the translation.
                                           3. NEVER alter, omit, or add spaces inside or around the `[KEY:...]` brackets. It must match the input key character-for-character.
                                           4. Do NOT add a space between '[KEY:' and the identifier.
                                           5. Do NOT include any markdown code blocks (like ```text or ```), introductions, or explanations. Output ONLY the raw lines.
                                           """;

    // Nur bei Batches mit mehrzeiligen Quelltexten; muss zum Parser in ResxTranslationOrchestrator passen.
    private const string MultiLineRule = """
                                         6. Exception to rule 2: if a source text spans several lines, reproduce its line breaks. Only the first line of that translation carries the `[KEY:...]` prefix; its continuation lines have no prefix.
                                         """;

    private const string StandardGuidelines = """
                                              ### TRANSLATION GUIDELINES:
                                              - Preserve all technical placeholders exactly as they are (e.g., {0}, {name}, %s, \n, \t). Do not translate, alter, or reorder them unless grammatically required. Always translate the source text that appears AFTER the ||| separator.
                                              - Translate text in the context of software user interfaces (UI elements, buttons, labels, error messages). Choose concise and natural terminology for the target language.
                                              - If a source text is empty or contains only placeholders, return the key with the placeholders unchanged.

                                              ### EXAMPLE INPUT AND OUTPUT:
                                              Input (User):
                                              [KEY:Buttons.Cancel] ||| Cancel
                                              [KEY:Messages.WelcomeUser] ||| Welcome back, {0}!

                                              Output (You):
                                              [KEY:Buttons.Cancel] Abbrechen
                                              [KEY:Messages.WelcomeUser] Willkommen zurück, {0}!
                                              """;

    /// <summary>
    ///     Generiert den Input und den System-Prompt für die einmalige Domänen-Analyse.
    /// </summary>
    /// <param name="projectContext">Optionaler <c>translator.context</c> (Branche, Zielgruppe, …), wird der Analyse vorangestellt.</param>
    public (string SystemPrompt, string AnalysisInput) BuildDomainAnalysisPrompt(ApiTranslationRequest request, string? projectContext = null)
    {
        var analysisInput = string.Join("\n", request.Items.Take(DomainSampleSize).Select(i => i.SourceText));
        if (!string.IsNullOrWhiteSpace(projectContext))
        {
            analysisInput = $"Project description: {projectContext!.Trim()}\n\nStrings:\n{analysisInput}";
        }

        return (DomainAnalysisSystemPrompt, analysisInput);
    }

    /// <summary>
    ///     Bereinigt die Antwort der Domänen-Analyse (Rollen-Präfixe, Markdown, Anführungszeichen) und fällt bei
    ///     leerer oder offensichtlich geschwätziger Antwort auf <see cref="DefaultDomain" /> zurück.
    /// </summary>
    public static string SanitizeDomain(string? rawDomain)
    {
        var domain = (rawDomain ?? string.Empty)
            .Replace("System:", string.Empty)
            .Replace("User:", string.Empty)
            .Replace("Assistant:", string.Empty)
            .Replace("**", string.Empty)
            .Trim('\r', '\n', ' ', '"', '.');

        return string.IsNullOrWhiteSpace(domain) || domain.Length > MaxDomainLength ? DefaultDomain : domain;
    }

    /// <summary>
    ///     Teilt die Items in Batches auf und generiert für jeden Batch den System-Prompt und den strukturierten User-Input.
    /// </summary>
    /// <param name="additionalInstructions">Optionaler <c>aiConfiguration.systemPrompt</c>, wird an jeden Batch-Prompt angehängt.</param>
    /// <param name="projectContext">Optionaler <c>translator.context</c>, erscheint im Kontext-Abschnitt jedes Batch-Prompts.</param>
    public List<TranslationBatchPromptResult> BuildBatchPrompts(ApiTranslationRequest request, string detectedDomain,
        string? additionalInstructions = null, string? projectContext = null)
    {
        var domainContextPrompt = $$"""
                                    ### CONTEXT / DOMAIN KNOWLEDGE:
                                    - The software being translated belongs to the domain: **{{SanitizeDomain(detectedDomain)}}**.
                                    - Use terminology, vocabulary, and jargon appropriate for this specific field.
                                    """;
        if (!string.IsNullOrWhiteSpace(projectContext))
        {
            domainContextPrompt += $"\n- Project description: {projectContext!.Trim()}";
        }

        var results = new List<TranslationBatchPromptResult>();
        var items = request.Items;

        for (var i = 0; i < items.Count; i += BatchSize)
        {
            var batch = items.GetRange(i, Math.Min(BatchSize, items.Count - i));

            var input = new StringBuilder();
            foreach (var item in batch)
            {
                input.AppendLine($"[KEY:{item.Key}] ||| {item.SourceText}");
            }

            // "Satz-Schlüssel" (Schlüssel mit Leerzeichen, z. B. "full name") bekommen eine eigene Prompt-Variante
            var isKeySentenceStyle = batch.Any(item => item.Key.IndexOf(' ') >= 0);
            var hasMultiLineSource = batch.Any(item => item.SourceText.IndexOf('\n') >= 0);

            var formattingRules = hasMultiLineSource ? $"{FormattingRules}\n{MultiLineRule}" : FormattingRules;
            var guidelines = isKeySentenceStyle ? BuildSentenceKeyGuidelines(request.TargetLanguage) : StandardGuidelines;

            var systemPrompt = $$"""
                                 You are a professional translation assistant specializing in software localization (.resx files).
                                 Your sole task is to translate the provided text into the target language: "{{request.TargetLanguage}}".

                                 {{domainContextPrompt}}

                                 {{formattingRules}}

                                 {{guidelines}}
                                 """;

            // .resx-<comment> als Hinweise für den Übersetzer – im System-Prompt statt in der Eingabe,
            // damit das [KEY:…]-Format und der Parser unverändert bleiben.
            var notes = batch.Where(item => !string.IsNullOrWhiteSpace(item.Comment)).ToList();
            if (notes.Count > 0)
            {
                systemPrompt += "\n\n### TRANSLATOR NOTES (context for individual keys; do NOT translate or output them):";
                foreach (var item in notes)
                {
                    systemPrompt += $"\n- {item.Key}: {SanitizeComment(item.Comment)}";
                }
            }

            if (!string.IsNullOrWhiteSpace(additionalInstructions))
            {
                systemPrompt += $"\n\n### ADDITIONAL INSTRUCTIONS (from {AiSettingsLoader.FileName}):\n{additionalInstructions}";
            }

            results.Add(new TranslationBatchPromptResult
            {
                SystemPrompt = systemPrompt,
                UserStructuredInput = input.ToString(),
                Items = batch
            });
        }

        return results;
    }

    /// <summary>Kommentar einzeilig machen und begrenzen, damit er den Prompt nicht dominiert.</summary>
    private static string SanitizeComment(string comment)
    {
        var text = string.Join(" ", comment.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Trim())
            .Where(part => part.Length > 0));
        return text.Length > MaxCommentLength ? text.Substring(0, MaxCommentLength) + "…" : text;
    }

    private static string BuildSentenceKeyGuidelines(string targetLanguage)
    {
        return $$"""
                 ### TRANSLATION GUIDELINES:
                 - Translate the source text that appears AFTER the `|||` separator into "{{targetLanguage}}".
                 - Preserve all technical placeholders exactly as they are (e.g., {0}, {name}, %s, \n, \t).
                 - Translate in the context of software user interfaces. Choose concise, natural, and professional terminology.

                 ### EXAMPLE INPUT AND OUTPUT:
                 Input (User):
                 [KEY:lbl_assigned_categories] ||| assign categories to your pages or delete them
                 [KEY:msg_welcome] ||| Welcome back, {0}!

                 Output (You):
                 [KEY:lbl_assigned_categories] assegna le categorie alle tue pagine o eliminale
                 [KEY:msg_welcome] Bentornato, {0}!
                 """;
    }
}
