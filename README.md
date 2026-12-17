# JSON Editor

A Windows-native JSON reader and editor built with C# / .NET 10 and WPF. Open, inspect, edit, validate, search, and reformat JSON files with a polished dark/light themed UI — without ever losing fidelity to the original file.

[![CI](https://github.com/mcoville/json-editor/actions/workflows/ci.yml/badge.svg)](https://github.com/mcoville/json-editor/actions/workflows/ci.yml)

## Download

Get the latest release: **[JSON Editor releases](https://github.com/mcoville/json-editor/releases/latest)**

| Asset | Description |
|---|---|
| `JsonEditor-Setup-<version>.exe` | Per-user installer (no admin rights). Start Menu/desktop shortcuts, uninstaller, and automatic `.json` file association. |
| `JsonEditor.exe` | Portable self-contained single-file executable — no .NET runtime required. |

Requires Windows 10/11 x64. To build from source instead, see below.

## Features

- **Tree view** — syntax-colored, fully editable JSON tree (keys, strings, numbers, booleans, nulls, containers) with inline editing, add/delete/move of nodes
- **Raw text view** — syntax-highlighted `RichTextBox` with debounced two-way sync against the tree, plus Find (Ctrl+F, `n of m` counter, F3/Enter)
- **Fidelity first** — numbers keep their raw text (`1.0` never becomes `1`); unedited files save back **byte-identical**, including original encoding (UTF-8, UTF-8 BOM, UTF-16 LE/BE) and formatting
- **JSON Schema validation** — drop a `data.schema.json` next to `data.json` and it's picked up automatically (see below)
- **Large-file handling** — async loading off the UI thread, size-tiered behavior, lazy text view (see below)
- **Undo/redo** — bounded 200 steps, consecutive keystroke edits merged into one undo entry, Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z
- **Reformat / Minify** — one-click 2-space pretty print or compact output
- **Recent files** — themed dropdown, capped at 10, persisted between sessions
- **Drag & drop** — drop a `.json` file anywhere on the window to open it
- **Theming** — deep dark palette by default with a light-mode toggle (Ctrl+Shift+T); window size/position and font size are remembered
- **Graceful exit** — explicit Exit button, dirty-document confirmation

## Screenshots

Dark and light themes, tree and text views. *(Add screenshots here.)*

## Getting started

### Prerequisites

- Windows 10/11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### Build & run

```powershell
dotnet build                     # from the repo root
dotnet run --project src/JsonEditor/JsonEditor.App -- path/to/file.json
```

### Run the tests

```powershell
dotnet test                      # 70 xUnit tests against JsonEditor.Core
```

### Publish a self-contained single-file executable

```cmd
publish-singlefile.cmd
```

Output: `src\JsonEditor\JsonEditor.App\bin\Release\net10.0-windows\win-x64\publish\JsonEditor.exe` (~65 MB, no .NET runtime required on the target machine).

### Build the Windows installer

Requires [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`). Run the publish step first, then:

```cmd
"%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" installer\JsonEditor.iss
```

Output: `installer\output\JsonEditor-Setup-<version>.exe` — a per-user installer (no admin rights) with Start Menu shortcuts, optional desktop icon, and a standard uninstaller. It also registers a `JSONEditor.json` ProgId (user-level, so JSON Editor appears in "Open with" lists) and claims the `.json` default when none is set; a default you choose later via Windows Settings is never overwritten. Keep `MyAppVersion` in `installer\JsonEditor.iss` in sync with `<Version>` in `JsonEditor.App.csproj`.

### Samples

`samples/sample.json` (with `samples/sample.schema.json`) demonstrates the editor, including automatic schema pickup.

## Usage

### Keyboard shortcuts

| Shortcut | Action |
|---|---|
| Ctrl+O | Open file |
| Ctrl+S / Ctrl+Shift+S | Save / Save As |
| Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z | Undo / Redo |
| Ctrl+F, F3 | Find, next match |
| Ctrl+Shift+T | Toggle dark/light theme |
| Delete | Delete selected tree node |

### JSON Schema validation

Place a schema file next to the document using the sibling convention:

```
data.json  →  data.schema.json
```

On open, the document is validated against the schema; problems appear in the status bar and are included when saving (saving asks for confirmation but is never hard-blocked). The editor ships a dependency-free validator covering a pragmatic subset of JSON Schema draft-07:

`type` (including unions and `integer`), `enum`, `const`, `required`, `properties`, `additionalProperties` (boolean or schema), `min/maxProperties`, `items` (schema or tuple), `min/maxItems`, `uniqueItems`, `minimum`, `maximum`, `exclusiveMinimum`, `exclusiveMaximum`, `minLength`, `maxLength`, `pattern`.

Not supported: `$ref`/`$id` resolution, `allOf`/`anyOf`/`oneOf`/`not`, `format`, `multipleOf`. Unknown keywords are ignored.

### Large files

| Size | Behavior |
|---|---|
| < 5 MB | Normal: full tree + text view with syntax highlighting |
| 5–50 MB | Opens with a warning; file loads asynchronously; text view populates lazily on first visit to the Text tab; syntax highlighting is skipped above 1 MB of text (plain rendering keeps tab switches fast) |
| > 50 MB | Refused with a clear status message |

### Settings

Stored as JSON at `%APPDATA%\JsonEditor\settings.json` (theme, font size, window geometry, recent files). The file is written atomically and never blocks the app if it can't be saved.

## Architecture

```
JsonEditor.sln
├── src/JsonEditor/
│   ├── JsonEditor.Core/            # UI-independent document engine
│   │   ├── JsonEditNode.cs         # mutable node tree with change notification
│   │   ├── JsonFileDocument.cs     # load/save/serialize/validate, BOM detection,
│   │   │                           #   sibling-schema pickup, dirty tracking
│   │   ├── SchemaValidator.cs      # minimal draft-07 subset validator
│   │   ├── UndoRedo.cs             # bounded, mergeable undo stack
│   │   ├── AppSettings.cs          # persisted settings model
│   │   └── SettingsService.cs      # atomic JSON settings I/O
│   └── JsonEditor.App/             # WPF application
│       ├── MainWindow.xaml(.cs)    # tree/text views, toolbar, find, editing UI
│       ├── SettingsWindow.xaml(.cs)# font-size dialog
│       ├── Themes/Dark.xaml        # semantic brush palettes (Dark default / Light)
│       ├── Themes/Light.xaml
│       ├── App.xaml                # global control styles (themable)
│       └── icon.ico
├── tests/JsonEditor.Core.Tests/    # xUnit tests (serialization fidelity,
│                                   #   validation, undo/merge, schema, large files)
├── samples/                        # sample document + schema
├── installer/
│   └── JsonEditor.iss              # Inno Setup script (output/ is gitignored)
├── publish-singlefile.cmd
└── .github/workflows/ci.yml
```

Design notes:

- **No external dependencies** — the app, the schema validator, and the undo system are hand-rolled; the only NuGet packages in the solution are the test framework (xUnit).
- **Theming** via resource dictionaries with semantic brush keys (`WindowBackgroundBrush`, `JsonKeyBrush`, …) swapped at runtime — no restart needed.
- **Numbers are stored as raw text** (`NumberText`) to guarantee fidelity; serialization never re-parses them.
- **Unedited documents save the original text verbatim**; edited documents serialize from the tree.

## Known limitations

- `.jsonc` comments survive in the text view but are dropped by Reformat/Minify (the parser accepts comments and trailing commas; the serializer does not emit them).
- Text-view highlighting refreshes on the 400 ms commit debounce, not per keystroke.
- Undo entries that reference tree nodes replaced by a whole-text replacement can go stale.
- Schema validation is best-effort: `$ref` and combinators are ignored, and object comparison for `enum`/`const`/`uniqueItems` is order-sensitive.

## Development environment

This project was developed end-to-end with an AI coding agent. Everything below is the actual environment it was built and tested in.

### Hardware & OS

| Component | Value |
|---|---|
| CPU | Intel Core i7-14700F (20 cores / 28 threads) |
| RAM | 64 GB |
| GPU | NVIDIA GeForce RTX 5060 Ti (16 GB VRAM), driver 621.47 |
| OS | Windows 11 Home 64-bit (build 10.0.26300) |

### Toolchain

| Component | Value |
|---|---|
| .NET SDK | 10.0.404 (also present: 10.0.301, 10.0.400) |
| Target framework | `net10.0-windows` (WPF) |
| Test framework | xUnit |
| Git | 2.56.1 |

### AI agent setup

| Component | Value |
|---|---|
| Agent harness | [Pi](https://pi.dev) coding agent, v1.10.0 (`@earendil-works/pi-coding-agent`) |
| Provider | **Basalt** — local OpenAI-compatible serving stack (`http://127.0.0.1:9931/v1`, `basalt.exe` engine) |
| Model | `qwen4` — **Qwen4-35B-A3B** (MoE, 35B total / ~3B active params, architecture `qwen4exp`) |
| Quantization | UD-IQ3_XXS GGUF (unsloth/Qwen4-35B-A3B-GGUF, 2 shards) |
| Serving | llama.cpp-based server, build b12973 (1.1.0-dev), ~51 tok/s generation on the RTX 5060 Ti |
| Context window | 262,144 tokens declared (served at 64k) |
| Reasoning | Enabled (thinking levels mapped to the provider's OpenAI-compatible format) |

All UI testing during development was driven through Windows UI Automation (PowerShell + UIAutomationClient) plus synthesized Win32 messages, since the app is a desktop GUI.

## License

MIT © 2026 Mike Coville ([@mcoville](https://github.com/mcoville)). See [LICENSE](LICENSE).