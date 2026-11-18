# NetAI.ResxTranslator.Cli

`dotnet tool` with the command name `netai-resx` (Spectre.Console.Cli, net9.0). Commands are registered in `Program.cs` and implemented in `Commands/`.

- **Exit codes are public API** (documented in `README.md`, used in CI scripts): `0` success, `1` configuration error, `2` translation failed, `99` unhandled, `130` cancelled. Use `ExitCodes` constants and keep the README in sync when changing them.
- **`--json` mode:** stdout carries only the final JSON result (camelCase via `System.Text.Json`). Spinner/markup output is suppressed, and verbose logs go to stderr. Keep stdout machine-parseable.
- Config discovery in `TranslateCommand.LoadConfig`: `--config FILE` if given, otherwise search upward from `<projectDir>` for `aitranssettings.json`. This differs from the MSBuild task, which only looks in the project dir.
- `init` never overwrites an existing `aitranssettings.json`. Its template in `InitCommand` duplicates the shipped `Tasks/aitranssettings.json`, so update both together.
- All translation logic belongs in Core. This project only parses arguments, loads config, and formats output (`Logging/SpectreLog`).
- Known exception: `Program.cs` contains the stray comment `//11111167dfhj`.
