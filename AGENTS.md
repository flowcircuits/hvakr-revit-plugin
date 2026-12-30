# AGENTS.md

This repo is the **HVAKR Revit Plugin** — a .NET 8 and .NET 10 / WPF plugin that connects Autodesk Revit to the HVAKR cloud platform (`https://api.hvakr.com/v0`). It lets mechanical engineers send spaces, boundaries, and building data from Revit to HVAKR to create or update a project, so they can run load calcs and design equipment without re-keying the model. It changes the Revit model only to save the HVAKR project link (`DocumentProjectLink`) and to import calculated loads and airflows into the design parameters of MEP spaces (`ImportHandler`). The import is previewed first: `SpaceImportPlan` is built from a read-only pass over the model, and at apply it is built again from freshly fetched results and only written, in one transaction, if it still matches.

This file documents the conventions and architecture for anyone (human or AI) working in the codebase.

## Engineering Practices

Keep the code simple and direct.

- Avoid unnecessary abstractions. No IoC containers, no mediator patterns, no repository wrappers around `HttpClient`.
- Don't add defensive code for scenarios that can't happen. Trust Revit's invariants and the project's own types.
- Validate at system boundaries only (user input in the pane, HVAKR API responses, Revit API return values that are documented to be nullable).
- Inline one-off helpers rather than building a utility class for code used once.
- Prefer LINQ and standard BCL collections over hand-rolled loops (`GroupBy`, `OrderBy`, `ToDictionary`).

HVAC domain context: ASHRAE 62.1 (ventilation), ANSI/ASHRAE/ACCA 183 (load calculations), ASHRAE 90.1 (energy). Revit units are always internal (feet, Fahrenheit, radians) — HVAKR API values are in data units (inches, Fahrenheit, cfm, BTU/h). Always convert at the boundary with `UnitUtils`.

## Repo Layout

Project folders, solution file, and assembly names all match each other (`HVAKR.X` → `HVAKR.X\HVAKR.X.csproj` → `HVAKR.X.dll`).

| Project                  | Purpose                                                                     |
| ------------------------ | --------------------------------------------------------------------------- |
| `HVAKR.Api`              | `HttpClient` wrapper for the HVAKR REST API. No Revit dependency.           |
| `HVAKR.Api.Tests`        | xUnit integration tests that hit the real HVAKR API (read token from env).  |
| `HVAKR.Revit.UI`         | WPF `UserControl` + `IExternalEventHandler`s. Referenced by plugin + harness. |
| `HVAKR.Revit`            | Revit add-in entry point (`IExternalApplication`, ribbon, dockable pane).   |
| `HVAKR.Revit.UI.Harness` | Standalone WPF app that hosts the dockable pane — iterate here, not in Revit. |

Shared csproj settings (`TargetFramework`, `Nullable`, `LangVersion`, etc.) live in `Directory.Build.props`. Style rules live in `.editorconfig`. Don't duplicate those in individual csproj files.

Namespace convention is one-to-one with the project name (e.g. `HVAKR.Api.Client`, `HVAKR.Revit.UI.MainPane`). Use `HVAKR` for types, namespaces, and user-facing text, and `hvakr` for URLs and package names. Don't use the mixed-case form `Hvakr`.

`HVAKR.Api` targets `net8.0-windows` only because of inheritance from `Directory.Build.props`. Drop `-windows` to `net8.0` if the API tests need to run cross-platform.

## Workflow

### HSF tasks and pull requests

HSF (HVAKR software factory) is the team's work tracker in Notion. Before changing code, link an `HSF-<n>` task under [Revit & gbXML](https://app.notion.com/p/Revit-gbXML-409c597105c981639179e07e441bca04).

The [HSF workflow](https://github.com/flowcircuits/hvakr/blob/master/.agents/workflows/hsf.md) documents the CLI and its conventions. Use your own `HSF_API_KEY` (an integration key for unattended agents). The CLI is `pnpm run hsf` in `flowcircuits/hvakr`; run its script directly from the plugin checkout (for example, `node ../hvakr/scripts/hsf.mjs`) so `start` links the plugin workspace, not the reference checkout. Do not commit the local `.context/hsf-task.json` link.

1. Search first with `tasks list --search "<words>"`, then link the matching task with `start HSF-<n>`. If none fits, use `start --new "<title>" --priority P2 --tags Development --topics <Revit & gbXML topic URL> --body-file <task body file>`. Follow the HSF workflow's task body template. `start` sets the task to `In Progress`; don't set it to `Ready`, which dispatches another agent.
2. For cloud work, check `sessions list --task HSF-<n> --json` before adding a duplicate. If the session isn't listed, record it with `sessions create "<what this session does>" --task HSF-<n> --status Running --platform Devin --session <session ID> --link <session URL>` (use the actual platform, ID, and URL). When the session ends, update the session record to `Done`, `Failed`, or `Stopped` as appropriate.
3. Title the PR `[HSF-<n>] <type>(<scope>): <subject>` and link the Notion task in the PR body. Set the task to `In Review` when the PR opens and `Shipped` only after it merges (`tasks update HSF-<n> --status "<status>"`).

### Iterate fast — don't open Revit for every change

Use `HVAKR.Revit.UI.Harness` as the dev harness:

```
dotnet run --project HVAKR.Revit.UI.Harness
```

It hosts `MainPane` in a plain WPF window. Login and project list loading work without booting Revit. Export, and anything inside `IExternalEventHandler.Execute`, requires Revit — that code path only fires when `ExternalEvent.Raise()` is called inside Revit's API context, and outside Revit the handler has no `UIApplication` to act on.

### Commands

```bash
dotnet restore                                   # restore NuGet packages
dotnet build HVAKR.Revit.sln -c Debug            # build all — fast path
dotnet build HVAKR.Revit.sln -c Release          # build only; never installs implicitly
dotnet msbuild HVAKR.Revit/HVAKR.Revit.csproj /t:BuildBundle /p:Configuration=Release   # package HVAKR-Revit-Plugin-<v>.zip
dotnet msbuild HVAKR.Revit/HVAKR.Revit.csproj /t:InstallLocal /p:Configuration=Release  # explicit local install
pwsh scripts/Test-Bundle.ps1 -Zip <zip> -Version <v>                                    # verify a bundle zip
dotnet test HVAKR.Api.Tests                      # integration tests (read HVAKR_ACCESS_TOKEN)
dotnet run --project HVAKR.Revit.UI.Harness      # standalone UI harness
dotnet format HVAKR.Revit.sln                    # run formatter / style analyzers
```

`BuildBundle` stages `HVAKR.Revit\Deploy\Bundle\HVAKR.bundle` and zips it to `HVAKR.Revit\Deploy\HVAKR-Revit-Plugin-<v>.zip`. It works on macOS too. `InstallLocal` refuses to run while Revit is open or while the old installer's manifests exist, then copies `HVAKR.bundle` into `%AppData%\Autodesk\ApplicationPlugins`. A normal Release build never installs anything.

### Cross-platform caveats

The solution targets `net8.0-windows` everywhere. `HVAKR.Revit` and `HVAKR.Revit.UI` also target `net10.0-windows` for Revit 2027 (set in `Directory.Build.props`), so a build needs both the .NET 8 and .NET 10 SDKs. The Revit API comes from compile-only NuGet packages (`Nice3point.Revit.Api.*`), so Revit does not need to be installed to compile. Practically:

- On macOS/Linux, the whole solution compiles with `dotnet build HVAKR.Revit.sln -p:EnableWindowsTargeting=true`. Do this before pushing; CI is not a compiler.
- `HVAKR.Api.Tests` also runs there with the same flag, and every test should pass.
- `InstallLocal` and the signature checks in `Test-Bundle.ps1 -RequireSignature` are Windows-only.
- To check Revit API compatibility locally, add `-p:Revit2025ApiVersion=<v> -p:Revit2026ApiVersion=<v>` with the same version for both. CI does this for 2025 and 2026. Every build already compiles the `net10.0-windows` target against Revit 2027.

### Pre-commit

There's no pre-commit hook. Treat `dotnet build -c Debug` + `dotnet test HVAKR.Api.Tests` as the minimum gate before pushing. The `.editorconfig` drives the `dotnet format` analyzer rules; `EnforceCodeStyleInBuild` is on, so style violations are build warnings.

## Code Style

- 4-space indentation, allman braces, file-scoped namespaces (`namespace HVAKR.Revit;`)
- Nullable reference types are on — fix warnings rather than suppressing them with `!`
- `ImplicitUsings` is on — skip `using System;` / `using System.Linq;` in new files
- Prefer `var` when the type is obvious on the right-hand side
- Prefer expression-bodied members for trivial properties/methods
- Prefer `using var x = ...;` over `using (var x = ...) { ... }`
- Prefer primary constructors where they fit (`public sealed class Client(HttpClient http, string apiKey)`)
- Prefer pattern matching (`if (foo is Bar bar)` over `as`/`!= null`)
- Private fields are `_camelCase`; the `.editorconfig` enforces this
- No `async void` except for WPF event handlers — those are `async void` by design
- Avoid `.GetAwaiter().GetResult()` on hot paths. `ExportHandler.Execute` is the one allowed site, because `IExternalEventHandler.Execute` is synchronous by Revit's design

### JSON (Newtonsoft.Json)

- Outbound payloads are camelCase: serialize with `CamelCasePropertyNamesContractResolver`. The API expects it.
- Inbound models in `HVAKR.Api.Models` use PascalCase property names and rely on Newtonsoft's case-insensitive matching. Don't add `[JsonProperty]` unless the wire name actually differs.
- Use `JObject`/`JToken` for one-off dynamic extraction; use typed deserialization for well-known shapes (`ProjectListResponse`, `ProjectDetails`).

### Unit system — important

Revit stores every length in **decimal feet** and every angle in **radians**, regardless of the project's display units. HVAKR stores lengths in **inches** (data units) and angles in **degrees**. Always convert at the handler boundary:

```csharp
// Revit -> HVAKR
double inches  = UnitUtils.ConvertFromInternalUnits(feet,   UnitTypeId.Inches);
double degrees = UnitUtils.ConvertFromInternalUnits(radians, UnitTypeId.Degrees);

// HVAKR -> Revit
double feet    = UnitUtils.ConvertToInternalUnits(inches,  UnitTypeId.Inches);
double radians = UnitUtils.ConvertToInternalUnits(degrees, UnitTypeId.Degrees);
```

Don't do `feet / 12.0` or `degrees * PI / 180` inline. `UnitUtils` is the single source of truth.

**Exception — Revit ingestion exports.** `ExportHandler.BuildPayloadJson` deliberately sends geometry (areas, lengths, volumes) in raw Revit feet and only converts the project rotation to degrees. The `/revit/v0` contract has the HVAKR backend do the length conversion (see `.claude/skills/hvakr-api/SKILL.md`). Do **not** "fix" the export by converting lengths to inches — that double-converts and silently corrupts every exported model. The convert-at-the-boundary rule above applies to anything we read **back** from HVAKR into Revit.

**Spatial sources.** `ExportHandler.CollectSpatialElements` exports the host model's MEP spaces, or its rooms when it has no enclosed MEP space. When the host has neither, it exports the spaces (or rooms) of each loaded Revit link, transformed into host coordinates. Cloud models are usually one discipline model of a federated set, so the host often has no MEP spaces. Host and links are never combined, so nothing is sent twice. Each document exports one phase only: the latest phase with an enclosed element (`ROOM_PHASE`, which spaces use too). Revit keeps one room per phase, so two phases would double areas and loads. The rule is `HVAKR.Api.SpatialSelection`, which has unit tests. Linked element ids are prefixed with the link instance `UniqueId`.

## Revit Plugin Patterns

### Ribbon + dockable pane

The plugin adds one panel (`HVAKR`) to Revit's **Add-Ins** tab, with one button (`HVAKR`), and registers one dockable pane GUID (`App.DockablePaneGuid` = `3c649293-...`). Changing the pane GUID or the `AddInId` (`F6EF6882-...` in `HVAKR.Revit/Bundle/HVAKR.addin`) orphans every user's existing state, so don't change them. Autodesk's Revit publisher guidelines put a plug-in with a single panel on the Add-Ins tab; only a plug-in with several panels may add its own tab, so don't add one for a single button.

F1 on the `HVAKR` button opens `App.HelpUrl` (https://docs.hvakr.com/api/revit-plugin/), set with `RibbonItem.SetContextualHelp`. `OnlineDocumentation` in `HVAKR.Revit/Bundle/PackageContents.xml` points at the same page; change both together.

The pane's **Privacy policy** link, on the login view and in the account menu, opens `MainPane.PrivacyPolicyUrl` (https://www.hvakr.com/privacy) in the default browser. The Autodesk Marketplace listing needs a visible privacy policy, so keep the link in both places.

### `IExternalCommand` vs `IExternalEventHandler`

- **`IExternalCommand`** (`ToggleDockablePaneCommand`) — called when the user clicks a ribbon button. Runs in Revit's API context; safe to call Revit API directly.
- **`IExternalEventHandler`** (`ExportHandler`) — the only safe way to call Revit API from a WPF event handler. Create an `ExternalEvent` in the `UserControl` constructor, set fields on the handler, call `.Raise()`. Revit invokes `Execute(UIApplication)` on its own thread when it's safe.

Don't call Revit API directly from a WPF button handler. It will throw (modeless) or silently misbehave. Always go through `ExternalEvent`.

### Transactions

Any document mutation must happen inside `using var t = new Transaction(doc, "...");` followed by `t.Start()` / `t.Commit()`. Name the transaction descriptively — it shows up in Revit's undo stack.

Read-only extraction (`FilteredElementCollector`, reading element properties) does **not** need a transaction. `ExportHandler` is read-only.

### Revit API version skew

Revit 2025 and 2026 run .NET 8. Revit 2027 runs .NET 10. `HVAKR.Revit` and `HVAKR.Revit.UI` build once per runtime:

- `net8.0-windows`: `HVAKR.Revit.csproj` references Revit **2026** DLLs, and `HVAKR.Revit.UI.csproj` references Revit **2025** DLLs. The bundle ships this build in `Contents/2025` and `Contents/2026`.
- `net10.0-windows`: both projects reference Revit **2027** DLLs. The bundle ships this build in `Contents/2027`.

The `net8.0-windows` skew is intentional: the UI library targets the older surface to avoid APIs that break on 2025. When you add a Revit API call, verify it exists in 2025, 2026, and 2027 before merging. Annotate version-gated usage with a trailing `// 2025.3`-style comment when it matters.

## Logging

One logger: `HVAKR.Api.Logger`. Writes to `%LOCALAPPDATA%\HVAKR\plugin.log` (falls back to `%TEMP%` if `LOCALAPPDATA` is unavailable). Handles file-locking internally and swallows its own exceptions — logging never throws.

`HVAKR.Api.CredentialStore` saves the API key in `%LOCALAPPDATA%\HVAKR\credentials.bin`, encrypted with DPAPI for the current Windows user. The pane loads it on start, saves it after each login, and deletes it only on **Log out** or when a saved key gets a 401. A 403 means the key is valid but the account has no license or no API access in its plan, so the key stays. A failed manual login never deletes the saved key. Never write the key anywhere else, and never log it.

User-facing error surfaces:
- Inside Revit context: `TaskDialog.Show("HVAKR", ...)`
- Inside WPF code (before an `ExternalEvent` is raised): `MessageBox.Show(...)`

Extend `HVAKR.Api.Logger` rather than introducing a second logger or a third dialog style.

## HVAKR API

Project data lives in the HVAKR backend, not in this repo. To work with real project data during development, use the HVAKR REST API directly:

```bash
# Set the auth header (token doesn't expand correctly inline)
HVAKR_AUTH="Authorization: Bearer $(echo -n $HVAKR_ACCESS_TOKEN | tr -d '[:space:]')"

# List projects
curl -s -H "$HVAKR_AUTH" https://api.hvakr.com/v0/projects

# Get a project with subcollections expanded
curl -s -H "$HVAKR_AUTH" "https://api.hvakr.com/v0/projects/{id}?expand=true"
```

Endpoints currently consumed by the plugin:

| Method | Path                                   | Caller                                  |
| ------ | -------------------------------------- | --------------------------------------- |
| GET    | `/v0/projects`                         | `Client.GetProjectsAsync`               |
| GET    | `/v0/projects/{id}[?expand=true]`      | `Client.GetProjectDetailsAsync`         |
| POST   | `/revit/v0/projects`                   | `Client.CreateProjectFromRevitAsync`    |
| PATCH  | `/revit/v0/projects/{id}?commit=true`  | `Client.UpdateProjectFromRevitAsync`    |
| GET    | `/v0/projects/{id}?expand=spaces`      | `Client.GetSpaceImportDataAsync`        |
| GET    | `/v0/projects/{id}/calculations?include=loads,airflows` | `Client.GetSpaceImportDataAsync` |

The Revit ingestion namespace is versioned independently from the core `/v0` API. Its request body is `{ projectAddress, projectName, projectRotationDegrees, revitSpaces[] }`. When field names change on one side, update the other in the same release cycle.

See `.claude/skills/hvakr-api/SKILL.md` for the API reference, or the interactive docs at https://api.hvakr.com/v0/docs/.

## Testing

- **xUnit** (`HVAKR.Api.Tests`). Tests are integration tests — they hit the real API.
- Tests read `HVAKR_ACCESS_TOKEN` (and optionally `HVAKR_TEST_PROJECT_ID`) from the environment. If the env vars aren't set, the tests no-op so CI stays green without secrets.
- Never commit a real API key. Tests read it from `HVAKR_ACCESS_TOKEN`.
- There are no UI tests yet. `HVAKR.Revit.UI.Harness` is the manual dev loop, not an automated one.

## Deploy & Bundle

- The shipped artifact is an Autodesk Autoloader bundle zip, not an installer. Users unzip `HVAKR.bundle` into `%AppData%\Autodesk\ApplicationPlugins`. The same bundle is the input for an Autodesk App Store submission.
- Templates live in `HVAKR.Revit/Bundle/`. `PackageContents.xml` has one `Components` entry per Revit release, each pointing at `Contents/<year>/HVAKR.addin`. The `.addin` uses a relative `Assembly` path.
- The AddInId GUID (`F6EF6882-...`) is stable — changing it leaves users with two plugins installed. `UpgradeCode` in `PackageContents.xml` is stable for the same reason.
- There is no version to bump in the repo. The Release workflow passes one version through every assembly, `PackageContents.xml`, the zip name, and the tag.
- `release.yml` only creates a draft GitHub release. Publishing the draft triggers `publish-to-gcs.yml`, the only path to `gs://hvakr-desktop-releases/revit/`. Never write outside `revit/` in that bucket.
- `BuildBundle` packages without installing. `InstallLocal` is the only developer target that installs.
- The plugin does not check for updates. The Autodesk App Store installs and updates it, and its guidelines reject unexpected internet calls, so the pane calls only the HVAKR API. The self-update code (`HVAKR.Api/Updates` and the `HVAKR.Revit.Updater` executable) was deleted after 1.0.0; don't add an update check or updater back. Publishing no longer writes `revit/latest.json`, the manifest only that code read.

## Common Pitfalls

- **Don't call Revit API from the WPF thread.** Use `IExternalEventHandler`.
- **Don't forget the Transaction.** Revit throws if you mutate the document outside one.
- **Don't hardcode unit strings or conversion factors.** Use `UnitUtils.ConvertFromInternalUnits` / `ConvertToInternalUnits`.
- **Don't use the mixed-case `Hvakr`** — it's `HVAKR` (types, namespaces, UI) or `hvakr` (URLs, package names).
- **Don't add `[JsonProperty]` unless the wire name genuinely differs.** Newtonsoft matches case-insensitively by default.
- **Don't commit a real HVAKR API key.** Tests read from `HVAKR_ACCESS_TOKEN`.
- **Don't assume Revit 2025, 2026, and 2027 have identical APIs.** Test against all three before shipping.
- **Don't change `DockablePaneGuid`, `AddInId`, or the assembly name `HVAKR.Revit`.** All three are stable identifiers users depend on.
- **Don't introduce a second logger or dialog helper.** One `Logger`, one `TaskDialog`/`MessageBox` split based on context.
