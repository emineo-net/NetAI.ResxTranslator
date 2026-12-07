# NetAI.ResxTranslator.Core

The engine. It is used by the MSBuild task (in-process in MSBuild), by the CLI, and by any third-party code (the README documents `ResxTranslationOrchestrator` as the public API).

- **Must compile for `netstandard2.0`.** Every change has to build for all TFMs. `LangVersion=latest` allows modern syntax, but not newer BCL APIs (e.g. `string.Contains(char)`, `Path.GetRelativePath`, `System.Text.Json`). Use Newtonsoft.Json for JSON.
- **No host dependencies.** No MSBuild, Spectre.Console, WPF or console-output types. Report everything through the `Action<string>? logInfo` callback.
- **The log prefixes are a contract.** They live in `TranslatorLog` (`[AI-Translator Error]`, `[AI-Translator CRITICAL]`, `[AI-Translator Warning]`, `[AI-Translator]`). Write logs only via its extension methods (`logInfo.Info/Warning/Error(...)`); hosts classify with `TranslatorLog.Classify`. Keep the exact strings.
- `ProcessProject` returns `ResxTranslationResult.Fail(...)` instead of throwing. Keep that behaviour, because hosts rely on `Success`/`ErrorMessage`. It also returns `Fail` when any error was logged during the run, and aborts on `LlmUnavailableException` (endpoint unreachable, timeout, or HTTP 401/403/404 = wrong key/baseUrl/model) instead of trying every remaining file. Cancellation via the `CancellationToken` overloads also returns `Fail`, not an exception. If a batch fails, the translations of the earlier batches of that file are saved before the exception propagates.
- The LLM reply format `[KEY:name] translation`, the parser in `ResxTranslationOrchestrator.ParseAnswer`, and the prompts in `TranslationPromptBuilder` must change together. Keep the anti-hallucination check that drops keys not requested in the current batch. Multi-line source texts: continuation lines without prefix are accepted only for those keys (prompt rule 6).
- Culture detection (`TranslatorLanguageResolver.IsValidCultureCode`) must reject ICU's synthetic cultures (`xx`, `UI`), otherwise `Strings.UI.resx` would count as a culture file.
- The domain analysis runs once per resource group, not per language file.
- **Fill only, never overwrite.** Gaps are entries with an empty value, plus keys of the neutral (source) file that are absent from a culture file. `ProjectResxAnalyzer.SaveTranslations` writes only into empty or absent entries. It loads with `PreserveWhitespace`, keeps BOM, line endings and the trailing newline, and touches the file only if something was added. Never write placeholder text for missing answers: an empty entry is what causes a retry on the next run.
- New culture files are created with the header only and no `<data>`, so untranslated keys fall back to the neutral resource at runtime instead of `""`.
- `<data>` with a `type` or `mimetype` attribute (images, file refs) and WinForms designer metadata (keys starting with `>>`) are not text and are skipped when reading. Resource groups without any translatable text get no new language files.
- `ParseAnswer` discards translations whose placeholders (`{0}`, `{0:N2}`, `{name}`, `%s`, `%1$d`, compared as an unordered list) differ from the source text, with a warning; the entry stays empty for the next run.
- `LocalLlmClient.AskAsync` retries HTTP 429/500/502/503/504 up to 3 times (`Retry-After`, otherwise 2/4/8 s, max. 60 s). Transport errors, timeouts and 401/403/404 are not retried.
- `AnalyzeGaps` (dry run) returns `Success = false` when any error was logged, like `ProcessProject`.
- Translations get the leading/trailing whitespace of their source text re-applied (`ApplySourceWhitespace`), because the parser trims.
- `translator.context` and each entry's `<comment>` go into the **system prompt** (context line, `TRANSLATOR NOTES`), never into the `[KEY:…] ||| text` input, so the reply format and parser are unaffected.
- `EnsureSupportedLanguageFiles` never overwrites an existing file: an existing culture file that failed to parse is skipped with a warning. `PlanSupportedLanguageFiles` / `AnalyzeGaps` are the side-effect-free variants for dry runs.
- `SaveTranslations` writes atomically (temp file in the same folder + `File.Replace`).
- Keys containing `]` cannot round-trip through the `[KEY:…]` format and are never translated.
- Settings arrive as `TranslatorConfig` (language/mode) and `LlmConnectionSettings` (endpoint, model, key, timeout, extra `systemPrompt`, which is appended to each batch prompt).
