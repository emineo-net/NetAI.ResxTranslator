# NetAI.ResxTranslator.Core

The engine. It is used by the MSBuild task (in-process in MSBuild), by the CLI, and by any third-party code (the README documents `ResxTranslationOrchestrator` as the public API).

- **Must compile for `netstandard2.0`.** Every change has to build for all TFMs. `LangVersion=latest` allows modern syntax, but not newer BCL APIs (e.g. `string.Contains(char)`, `Path.GetRelativePath`, `System.Text.Json`). Use Newtonsoft.Json for JSON.
- **No host dependencies.** No MSBuild, Spectre.Console, WPF or console-output types. Report everything through the `Action<string>? logInfo` callback.
- **The log prefixes are a contract.** They live in `TranslatorLog` (`[AI-Translator Error]`, `[AI-Translator CRITICAL]`, `[AI-Translator Warning]`, `[AI-Translator]`). Write logs only via its extension methods (`logInfo.Info/Warning/Error(...)`); hosts classify with `TranslatorLog.Classify`. Keep the exact strings.
- `ProcessProject` returns `ResxTranslationResult.Fail(...)` instead of throwing. Keep that behaviour, because hosts rely on `Success`/`ErrorMessage`. It also returns `Fail` when any error was logged during the run, and aborts on `LlmUnavailableException` (endpoint unreachable or timeout) instead of trying every remaining file.
- The LLM reply format `[KEY:name] translation`, the parser in `ResxTranslationOrchestrator.ParseAnswer`, and the prompts in `TranslationPromptBuilder` must change together. Keep the anti-hallucination check that drops keys not requested in the current batch. Multi-line source texts: continuation lines without prefix are accepted only for those keys (prompt rule 6).
- Culture detection (`TranslatorLanguageResolver.IsValidCultureCode`) must reject ICU's synthetic cultures (`xx`, `UI`), otherwise `Strings.UI.resx` would count as a culture file.
- The domain analysis runs once per resource group, not per language file.
- **Fill only, never overwrite.** Gaps are entries with an empty value, plus keys of the neutral (source) file that are absent from a culture file. `ProjectResxAnalyzer.SaveTranslations` writes only into empty or absent entries. It loads with `PreserveWhitespace`, keeps BOM, line endings and the trailing newline, and touches the file only if something was added. Never write placeholder text for missing answers: an empty entry is what causes a retry on the next run.
- New culture files are created with the header only and no `<data>`, so untranslated keys fall back to the neutral resource at runtime instead of `""`.
- `<data>` with a `type` or `mimetype` attribute (images, file refs) is not text and is skipped when reading.
- Keys containing `]` cannot round-trip through the `[KEY:…]` format and are never translated.
- Settings arrive as `TranslatorConfig` (language/mode) and `LlmConnectionSettings` (endpoint, model, key, timeout, extra `systemPrompt`, which is appended to each batch prompt).
