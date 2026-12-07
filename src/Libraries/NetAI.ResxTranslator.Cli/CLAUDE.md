# NetAI.ResxTranslator.Cli

`dotnet tool` with the command name `netai-resx` (Spectre.Console.Cli, net9.0). Commands are registered in `Program.cs` and implemented in `Commands/`.

- **Exit codes are public API** (documented in `README.md`, used in CI scripts): `0` success, `1` configuration error, `2` translation failed, `99` unhandled, `130` cancelled. Use `ExitCodes` constants and keep the README in sync when changing them.
- **`--json` mode:** stdout carries only the final JSON result (camelCase via `System.Text.Json`). Spinner/markup output is suppressed, and verbose logs go to stderr. Keep stdout machine-parseable.
- `--dry-run` calls `ResxTranslationOrchestrator.AnalyzeGaps` (no LLM, no file changes). Ctrl+C is handled via `Console.CancelKeyPress` → `CancellationToken` → exit code `130`.
- Config discovery in `TranslateCommand.LoadConfig`: `--config FILE` if given, otherwise search upward from `<projectDir>` for `aitranssettings.json`. This differs from the MSBuild task, which only looks in the project dir.
- `init` writes `aitranssettings.json` and `aitranssettings-schema.json` and never overwrites existing files. Both templates are the files in `Tasks/`, embedded via `EmbeddedResource` in the csproj (`LogicalName` = file name), so there is no second copy to keep in sync.
- All translation logic belongs in Core. This project only parses arguments, loads config, and formats output (`Logging/SpectreLog`).
- Known exception: `Program.cs` contains the stray comment `//11111167dfhj`.
