# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

NetAI.ResxTranslator fills in missing `.resx` translations using any OpenAI-compatible LLM endpoint (`/v1/chat/completions`). It ships as an MSBuild-task NuGet package (runs before every build of the consuming project) and as a `dotnet tool` CLI (`netai-resx`). Both are thin hosts over one engine. Everything is configured through `aitranssettings.json` in the target project's root. The repository is public on GitHub (`emineo-net/NetAI.ResxTranslator`).

## Solution structure

`NetAI.ResxTranslator.slnx` (XML solution format, needs a .NET 9+ SDK; CI uses .NET 10). There is no `global.json`, no `.editorconfig` and no `Directory.Build.props`.

| Project | Role | TFM |
|---|---|---|
| `src/Libraries/NetAI.ResxTranslator.Core` | Engine: discovery, parsing, prompting, LLM client, write-back | netstandard2.0; net8.0; net9.0; net10.0 |
| `src/Libraries/NetAI.ResxTranslator.Tasks` | MSBuild task + `build/*.targets`, published to NuGet.org | netstandard2.0 |
| `src/Libraries/NetAI.ResxTranslator.Cli` | `dotnet tool` `netai-resx` (Spectre.Console.Cli) | net9.0 |
| `src/UI/WpftranlationTestApp` | Manual test host with ~30 `Locales/Resources.*.resx` files | net10.0-windows |

The dependency graph is strictly one-way: Tasks, Cli and the WPF app each depend on Core, and Core depends on nothing in the repo. The WPF app additionally **imports `Tasks/build/NetAI.ResxTranslator.Tasks.targets` directly** (not via NuGet). There is no DI container and no MVVM.

Each library has its own `CLAUDE.md` with project-specific rules.

## Commands

```bash
dotnet build NetAI.ResxTranslator.slnx
dotnet build NetAI.ResxTranslator.slnx -p:ResxTranslatorEnabled=false   # build WITHOUT calling the LLM
dotnet pack  src/Libraries/NetAI.ResxTranslator.Tasks/NetAI.ResxTranslator.Tasks.csproj -c Release
dotnet format NetAI.ResxTranslator.slnx

dotnet run --project src/Libraries/NetAI.ResxTranslator.Cli -- translate <projectDir> [--config FILE] [-v] [--json] [--no-color]
dotnet run --project src/Libraries/NetAI.ResxTranslator.Cli -- init <projectDir>
```

**There are no tests.** `tests/` contains only `INFO.md` placeholder folders (template names like `MyProjekt.*`), no `.csproj`, and the solution does not reference it. `dotnet test` finds nothing. When adding a test project, add it to the `.slnx` and its package versions to `Directory.Packages.props`.

Package versions are managed centrally in `Directory.Packages.props`. That file was copied from another repository and lists ~130 packages, of which only about 10 are used here. Do not read it as a statement of what this solution depends on.

## Non-obvious couplings

- **Building the whole solution calls the LLM and rewrites files.** Through the imported `.targets`, the WPF app's build runs the translator against `http://localhost:8081/` and writes into `src/UI/WpftranlationTestApp/Locales/*.resx`. Use `-p:ResxTranslatorEnabled=false` unless that is intended, and do not commit unintended `.resx` changes.
- The task DLL is found through `Tasks/build/`, which is filled by a post-build copy of the Tasks project (those DLLs are git-ignored). On a clean checkout, the WPF app can build before it, so you get warning `RESXT001` and nothing is translated.
- Every Tasks build also packs (`GeneratePackageOnBuild`). Debug builds copy the `.nupkg` to `C:\NuGetLocalSource`, which is outside the repo. Debug versions are `<VersionPrefix>-dev.<timestamp>`.
- `aiConfiguration` (`LlmConnectionSettings`) is passed by every host into `ResxTranslationOrchestrator.ProcessProject(..., connection)`, which forwards it to `LocalLlmClient`. That client sends `model`, `temperature` and a `Bearer` key to `{baseUrl}v1/chat/completions`. If `connection` is `null`, the defaults apply (`http://localhost:8081/`).
- The config file is `aitranssettings.json` and the schema file is `aitranssettings-schema.json` (both were formerly `aisettings*`). The name appears in the Tasks csproj (`Pack` item guarded by `Exists`, so a wrong name silently drops the file from the package), in the `.targets`, in `InitCommand`, and in the `$schema` field of the shipped JSON files. Keep all of them consistent.

## Release

The version lives in `<VersionPrefix>` in `NetAI.ResxTranslator.Tasks.csproj`. `.\release.ps1 -Version X.Y.Z` sets it, commits, tags `vX.Y.Z` and pushes. The tag triggers `.github/workflows/release.yml`, which packs **only the Tasks project** (the version comes from the tag) and pushes to NuGet.org via OIDC. The CLI package is not published by CI.

## Known exceptions (leave as is unless asked)

- `WpftranlationTestApp` keeps its logic in code-behind (`MainWindow.TestButton_OnClick`) and has no ViewModel. `MainWindow.xaml.cs` and `ResxTranslatorRunner.cs` contain hardcoded `C:\Users\steph\…` paths, and `ResxTranslatorRunner.Run` swallows config-load exceptions.
- The repo root contains leftover files that are not part of the build: `$($_.File)`, `build_*.txt`, `warnings_analysiert.txt`, `Directory.Packages.bak`, and empty `.md` files. The `.bat` scripts contain hardcoded `C:\Users\steph\…` paths.
