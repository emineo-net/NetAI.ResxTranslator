# NetAI.ResxTranslator.Tasks

The MSBuild task shipped to NuGet.org. Its target framework is `netstandard2.0` only, because the task runs inside MSBuild and Visual Studio.

- **Package layout is hand-built.** `IncludeBuildOutput=false`, and the custom target `PackCustomTasksAndDependencies` puts the task DLL and *all* dependency DLLs (Core, Newtonsoft.Json, Microsoft.Bcl.Memory, …) into `tasks/netstandard2.0/`. A new dependency in Core or here must end up in that folder. Check the `.nupkg` after changing references.
- `Microsoft.Build.Utilities.Core` stays `PrivateAssets=all` + `ExcludeAssets=runtime`, because MSBuild provides it. Do not ship it.
- `build/NetAI.ResxTranslator.Tasks.targets` is the real integration surface. It finds the DLL in the NuGet layout (`../tasks/netstandard2.0/`) first, then in local `build/`. It loads the task with `TaskFactory="TaskHostFactory"` (out-of-process, so VS never locks the DLL), and it is skipped for `DesignTimeBuild`, `*_wpftmp` projects, non-first TFMs, and `-p:ResxTranslatorEnabled=false`.
- Newly created `.resx` files are added to `EmbeddedResource` in the same build (target `IncludeGeneratedResx`). The ordering `BeforeTargets="PrepareForBuild"` matters.
- `translator.mode` (`all` / `debug` / `release` / `publish`) is evaluated in `ResxTranslatorTask.Execute`, not in the `.targets`.
- `Execute` is synchronous and blocks on Core with `.GetAwaiter().GetResult()`, because MSBuild tasks are synchronous. The task implements `ICancelableTask`; `Cancel()` cancels the token passed to `ProcessProject`.
- The files the `.targets` copies into consumer projects (`aitranssettings.json`, `aitranssettings-schema.json`) are packed at the package root. Their `Pack` items are guarded by `Exists`, so a renamed file silently disappears from the package. Check the `.nupkg`.
- To test locally without NuGet: build this project (this fills `build/`), then build `WpftranlationTestApp`, which imports the `.targets` directly.
- Known exception: `TryOpenSummaryLog` is an empty stub.
