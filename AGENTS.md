# AGENTS.md

Guidance for AI coding agents (and humans) working on this repository.

## What this is

A Windows-native JSON editor: C# / .NET 10 / WPF. Three projects:

- `src/JsonEditor/JsonEditor.Core` — UI-independent document engine (node tree, serialization, validation, schema validation, undo/redo, settings). **No WPF references here — keep it that way.**
- `src/JsonEditor/JsonEditor.App` — the WPF application (tree view, text view, toolbar, dialogs, theming).
- `tests/JsonEditor.Core.Tests` — xUnit tests for Core only.

## Build / test commands

```powershell
dotnet build                                  # from repo root
dotnet test                                   # 70 tests; keep them green
dotnet run --project src/JsonEditor/JsonEditor.App -- <file.json>
publish-singlefile.cmd                         # self-contained exe (repo root)
"%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" installer\JsonEditor.iss   # Windows installer
```

Installer notes: run `publish-singlefile.cmd` first (the .iss packages its output). `MyAppVersion` in `installer\JsonEditor.iss` must stay in sync with `<Version>` in `JsonEditor.App.csproj`. Installer output goes to `installer\output\` (gitignored).

Note: piping `dotnet build` through `tail`/`grep` can hide failures — always grep for `error` explicitly and check the exit status.

## Release procedure

Full flow for cutting a release (done for v1.0.0; follow the same order):

1. **Bump the version in both places** (they must match):
   - `<Version>`, `<FileVersion>`, `<AssemblyVersion>` in `src/JsonEditor/JsonEditor.App/JsonEditor.App.csproj`
   - `MyAppVersion` in `installer/JsonEditor.iss` (drives the setup filename)
2. **Keep the repo green and pushed**: `dotnet test` (all passing), commit, `git push`.
3. **Publish the portable exe**: `publish-singlefile.cmd` → `src/JsonEditor/JsonEditor.App/bin/Release/net10.0-windows/win-x64/publish/JsonEditor.exe`. Verify `VersionInfo.FileVersion` matches the new version.
4. **Build the installer**: `"%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" installer\JsonEditor.iss` → `installer/output/JsonEditor-Setup-<version>.exe`. **Build it after step 3** — the installer packages whatever exe is in the publish folder at compile time.
5. **Checksum both assets**: `sha256sum` on the setup exe and the portable exe; include the hashes in the release notes.
6. **Create the GitHub release** (requires `gh` authenticated as the repo owner):
   ```powershell
   gh release create vX.Y.Z `
     installer/output/JsonEditor-Setup-X.Y.Z.exe `
     src/JsonEditor/JsonEditor.App/bin/Release/net10.0-windows/win-x64/publish/JsonEditor.exe `
     --title "JSON Editor vX.Y.Z" --notes-file <notes.md> --target master
   ```
   `gh release create` pushes the tag automatically.
7. **Update the README** download section if the asset names changed, then commit + push.

Release notes should cover: highlights, install table (installer vs portable), OS requirements, SHA-256 checksums, and the source commit the binaries were built from.

## Non-negotiable invariants

These were hard-won; do not regress them:

1. **Number fidelity** — numbers are stored as raw text (`JsonEditNode.NumberText`). `1.0` must never serialize as `1`. Never round-trip numbers through `double`.
2. **Unedited files save byte-identical** — `JsonFileDocument` keeps `_originalText`; if the document is unedited, `Save()` writes the original text verbatim (including encoding/BOM). Tests cover this.
3. **Encoding preservation** — BOM-aware detection (UTF-8 / UTF-8-BOM / UTF-16 LE/BE) on load, reused on save.
4. **Dirty state is computed**, not flagged: `CurrentText != _originalText`.
5. **Theming** — all colors come from semantic brush keys in `Themes/Dark.xaml` / `Themes/Light.xaml` via `DynamicResource`. Never hard-code colors in XAML or code-behind. Both theme files must define every key.
6. **WPF `RichTextBox` gotchas** (all previously broken, do not re-break):
   - Mutate the existing `FlowDocument` in place (`Blocks.Clear()` + re-add). Replacing `RichTextBox.Document` leaves the UIA text provider stale.
   - Reading a single-paragraph `FlowDocument` via `TextRange` appends one phantom `\n`; `GetEditorText()` strips exactly one trailing newline. Do not "fix" this by trimming differently.
   - `TextRange.Text` setters are unreliable on `RichTextBox`.
7. **`Window.Left/Top` is `NaN`** when the window was never explicitly placed; `NaN` is not valid JSON — settings persist `null` in that case.
8. **Parser depth**: `JsonDocumentOptions.MaxDepth` is matched to the tree guard (`MaxDepth = 1000`) in `JsonFileDocument.ParseOptions`. Keep them in sync.
9. **Minimal string escaping** in serialization (`QuoteString`): standard short escapes only, non-ASCII verbatim. `System.Text.Json`'s default encoder emits `\u0022`/`\u00e9` — don't switch back to it.

## Conventions

- No external runtime dependencies in Core or App (hand-rolled `RelayCommand`, validators, undo system). xUnit in tests is the only NuGet dependency in the solution.
- Code-behind over MVVM frameworks — this project deliberately avoids toolkit dependencies.
- Undo actions implement `IEditAction`; consecutive same-target edits implement `IMergeableEditAction` with a `MergeKey` so keystrokes collapse into one undo step.
- Errors in user-facing paths surface via the status bar (`SetStatus(text, brushKey)`), never unhandled exceptions. Settings I/O never throws.
- Large-file thresholds live in `MainWindow` (`LargeFileBytes`, `MaxOpenBytes`, `HighlightLimitChars`, `InteractiveHighlightLimitChars`). Keep the highlighting cutoff aligned with `LargeFileBytes` unless intentional.

## Testing the UI

There are no automated UI tests; desktop verification was done via PowerShell + Windows UI Automation:

- `Add-Type -AssemblyName UIAutomationClient` / `UIAutomationTypes`; find windows via `EnumWindows`.
- Emoji/glyph button names come back mangled through UIA (`Open…` → `Open.`, `⚙` → `?`) — match with `-like` wildcards.
- Native message boxes (`#32770`) expose no useful UIA children — enumerate with Win32 `EnumChildWindows` and click with `BM_CLICK`; button text includes accelerator prefixes (`&Yes`, `&No`).
- `TreeView.SelectedItem` is read-only — selection must go through the realized `TreeViewItem.IsSelected` via a visual-tree walk.
- Always `taskkill //F //IM JsonEditor.exe` and do a full `dotnet build` before UI testing against stale output.
- WPF drag & drop uses OLE, not `WM_DROPFILES` — synthesized drop messages will not work.

## Known limitations (documented in README too)

- `.jsonc` comments/trailing commas parse but are dropped by Reformat/Minify.
- Text-view highlighting refreshes on the 400 ms commit debounce, not per keystroke; skipped entirely above `HighlightLimitChars`.
- Undo entries referencing tree nodes replaced by a whole-text replacement can go stale.
- Schema validator: no `$ref`, no combinators (`allOf`/`anyOf`/`oneOf`/`not`), no `format`/`multipleOf`; object equality is order-sensitive.