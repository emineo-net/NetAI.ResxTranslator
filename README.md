# NetAI.ResxTranslator

[![License: MIT](https://img.shields.io/badge/license-MIT-yellow.svg)](https://opensource.org/license/mit) [![NuGet: NetAI.ResxTranslator.Tasks](https://img.shields.io/badge/NuGet-NetAI.ResxTranslator.Tasks-blue.svg)](https://www.nuget.org/packages/NetAI.ResxTranslator.Tasks) ![MSBuild task: netstandard2.0](https://img.shields.io/badge/MSBuild%20task-netstandard2.0-blueviolet.svg) ![Status: stable](https://img.shields.io/badge/status-stable-brightgreen.svg)

Fills in the missing translations of your `.resx` files every time you build.

You add a new string to `Resources.resx`, and from then on `Resources.de.resx` and `Resources.fr.resx` are out of date.
Nobody notices until a user sees English text in the middle of a German screen. Translating by hand, or copying
strings into a chat window, is slow and easy to forget.

<!-- SCREENSHOT: build output with the [AI-Translator] lines, next to a freshly filled Resources.de.resx -->

## Example

Your neutral `Resources.resx` contains `Save` → `Save` and `TotalLabel` → `Total: {0}`, and your settings list
`"supportedLanguages": ["de"]`. You run `dotnet build`:

```
[AI-Translator] File 'Resources.de.resx' recognized as language 'de'. 2 gaps found. Requesting API translation...
[AI-Translator] 'Resources.de.resx': 2 translation(s) written.
```

`Resources.de.resx` now exists and contains, for example, `Speichern` and `Gesamt: {0}`. The new file is embedded
in the same build.

## What it does

- **Creates** a satellite file (a `.resx` for one language) for every language you list, if it is missing.
- **Fills only gaps**: empty or missing entries. Existing translations are never sent and never overwritten.
- **Keeps placeholders intact**: a translation whose `{0}`, `{name}` or `%s` differs from the source is discarded and retried on the next build.
- **Translates in context**: it first works out what kind of software your strings belong to, and passes your project description and each entry's `<comment>` to the model.
- **Works with any OpenAI-compatible endpoint**: a local server (Ollama, LM Studio, llama.cpp) or a hosted API.

## Quick start

1. Add the package to the project that owns the `.resx` files:
   ```powershell
   dotnet add package NetAI.ResxTranslator.Tasks
   ```
2. Build once. This creates `aitranssettings.json` and its JSON schema in the project folder.
   ```powershell
   dotnet build
   ```
3. Open `aitranssettings.json` and set your languages and endpoint, for example for a local Ollama server:
   ```json
   "translator":      { "defaultLanguage": "en", "supportedLanguages": ["de", "fr"] },
   "aiConfiguration": { "baseUrl": "http://localhost:11434/", "model": "qwen2.5:14b" }
   ```
4. Make sure the model server is running, then build again:
   ```powershell
   dotnet build
   ```

## Configuration

Everything lives in `aitranssettings.json`; your editor offers autocomplete through the bundled schema.
Empty strings and `0` mean "not set" and fall back to the default.

| Field | What it does |
|---|---|
| `translator.defaultLanguage` | Language of your neutral `.resx` files (default `en`). |
| `translator.supportedLanguages` | Target languages, e.g. `["de", "fr"]`. Missing files are created. |
| `translator.context` | A short description of your app (industry, audience, tone) added to every prompt. |
| `translator.mode` | When to run: `all` (default) or a comma-separated list of `debug`, `release`, `publish`. |
| `aiConfiguration.baseUrl` | Endpoint, must end with `/` (default `http://localhost:8081/`). |
| `aiConfiguration.model` | Model name sent to the endpoint. |
| `aiConfiguration.apiKeyEnvVar` | Name of the environment variable that holds your API key. |
| `aiConfiguration.apiKey` | The key itself. Use either this or `apiKeyEnvVar`, not both. |
| `aiConfiguration.temperature`, `timeoutMinutes`, `systemPrompt` | Fine-tuning; `systemPrompt` is appended to every translation request. |

For hosted APIs, keep the key out of the file: set `"apiKeyEnvVar": "OPENAI_API_KEY"` and define that variable on
your machine or in CI.

## How it works

Before compilation, the task scans your project for `.resx` files and compares each language file with its neutral
source. It sends only the missing strings in small batches to your LLM and asks for answers in a strict
key-by-key format. It checks the answers and writes them back into the files, which are then compiled into
your assembly in the same build.

## Privacy & limitations

- The source texts and comments of missing entries are sent to the endpoint in `baseUrl`. With a local server, nothing leaves your machine; with a hosted API, the provider receives them.
- If translations are missing and the endpoint cannot be reached, the build fails. Turn the translator off for a single build with `dotnet build -p:ResxTranslatorEnabled=false`, or restrict it with `translator.mode`.
- Machine translations can be wrong. Review the changes before you commit them.
- `translator.glossaryPath` is reserved and currently ignored.
- Keys containing `]` and non-text resources (images, files) are skipped.

## For developers

Prerequisites: .NET 10 SDK. Building the whole solution also needs Windows, because it contains a WPF test app;
the libraries build on any OS.

```powershell
dotnet build NetAI.ResxTranslator.slnx
```

```powershell
dotnet pack src/Libraries/NetAI.ResxTranslator.Tasks/NetAI.ResxTranslator.Tasks.csproj -c Release -o artifacts
```

The repository also contains a command-line tool that runs the same engine on demand (not published on NuGet).
`--dry-run` lists the missing translations without calling the LLM:

```powershell
dotnet run --project src/Libraries/NetAI.ResxTranslator.Cli -- translate ./path/to/MyApp --dry-run
```

## License

MIT – https://opensource.org/license/mit
