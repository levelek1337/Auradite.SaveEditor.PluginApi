# Auradite Save Editor Plugin Api

**Any language** is supported via external process plugins (`command` + stdin/stdout IPC). **.NET Framework 4.8 `.dll`** plugins are preferred/recommended for direct API access without IPC overhead. They can use any GAC (.NET Framework 4.8) assembly and any dependency bundled with Auradite:

- `BrotliSharpLib.dll`
- `Guna.UI2.dll`
- `Lev.RestrictedProcess.dll`
- `Microsoft.IO.RecyclableMemoryStream.dll` (recommanded for loading big data into RAM)
- `Newtonsoft.Json.dll`
- `System.Buffers.dll`
- `System.Memory.dll`
- `System.Numerics.Vectors.dll`
- `System.Runtime.CompilerServices.Unsafe.dll`
- `ZstdSharp.dll`

Plugins can also include their own files and extra dependency `.dll`s inside their plugin folder (`C:\Auradite\SaveEditor\Plugins\<TitleId>\`). The list above is only so you can avoid copying dependencies that Auradite already ships.

## Directory Layout

- `C:\Auradite\SaveEditor\Plugins\<TitleId>\` — Title-scoped plugins (`plugin.json` + `.dll` or external command).
- `C:\Auradite\SaveEditor\Helpers\` — Shared helper `.dll` files.
- `C:\Auradite\SaveEditor\Helpers\Data\` — Shared helper data directory.

## Repository Contents

- `PluginApi\Auradite.SaveEditor.PluginApi\` — Core contracts (`Auradite.PluginApi` namespace).
- `Helpers\CompressionHelper\` — `CompressionHelper.dll` (`CompressionFacade`).
- `Helpers\Gvas.UnrealHelper\` — `Gvas.UnrealHelper.dll` (`GvasFacade`).
- `Helpers\SqliteHelper\` — `SqliteHelper.dll` (`SqliteHelperFacade`).
- `Examples\CSharpPluginExample\` — C# / .NET 4.8 example plugin (`ExampleSavePlugin.cs`).
- `Examples\PythonPluginExample\` — Python IPC example plugin (`plugin.py`, `plugin.json`).

## `plugin.json` Manifest

### .NET DLL Plugin
```json
{
  "entry": "MyPlugin.dll"
}
```

### External Process Plugin
```json
{
  "name": "MyExternalPlugin",
  "command": "python",
  "args": ["plugin.py"],
  "blobFilter": ".*",
  "uiMode": "embedded",
  "uiTrigger": "onMatchingBlob",
  "handlesSaveManagement": false
}
```

Supported values:
- `uiMode`: `none`, `embedded`, `standalone`, `fullTakeover`
- `uiTrigger`: `onMatchingBlob`, `onAnyBlob`, `onGameLoad` (`fullTakeover` always launches on game load)
- `handlesSaveManagement`: `true` / `false`

## Core Contracts (`Auradite.PluginApi`)

- `[SavePlugin]` — Marks the public entry class of a plugin.
- `ISavePlugin` — `Initialize(ISaveHost)`, `CanHandle(SaveContext)`, `Decode(SaveContext)`, `Encode(SaveContext, string, byte[], object)`.
- `ISavePluginUi` (optional) — `HasCustomUi(SaveContext)`, `ShowCustomUi(SaveContext, PluginDecodeResult)`, `CloseCustomUi()`.
- `ISavePluginUiMode` (optional) — `GetUiOptions(SaveContext)` returning `PluginUiOptions` (`Mode`, `Trigger`, `HandlesSaveManagement`).
- `ISaveHelper` — `HelperId`, `Name`, `Version`.

### UI Modes (`PluginUiMode`)

| Mode | Behavior |
| --- | --- |
| `None` (0) | No custom UI; data goes to Auradite's standard editor. |
| `Embedded` (1) | Overlay inside the right-hand editor panel (`610x254` default). |
| `StandaloneWindow` (2) | Separate window controlled by the plugin. |
| `FullTakeover` (3) | Launches on game load and hides Auradite's save list and standard editor (`826x254` default). |

### `ISaveHost`

- Metadata: `CurrentTitleIdHex`, `CurrentTitleIdDecimal`, `CurrentGameName`, `CurrentUserXuid`, `PluginsDirectory`, `HelpersDirectory`, `HelpersDataDirectory`, `PluginUiHostHandle`, `PluginUiWidth`, `PluginUiHeight`
- Status & logs: `SetStatus(message)`, `Log(message)`
- Saves & blobs: `ListSavesJson()`, `ReadBlob(container, blob)`, `WriteBlob(container, blob, data)`
- Sibling blobs: `ReadSiblingBlob(name)`, `WriteSiblingBlob(name, data)`, `OpenSiblingBlobStream(name)`, `WriteSiblingBlobStream(name, stream)`
- Helpers: `GetHelper(guid)`, `GetHelper<T>()`
- UI & saving: `ShowPluginControl(controlOrForm)`, `AttachNativeWindow(hwnd)`, `HidePluginUi()`, `CommitEditedBytes(bytes)`, `CommitEditedStream(stream)`, `CommitEditedText(text)`, `SaveAndUploadAsync(bytes)`, `SaveAndUploadStreamAsync(stream)`

## Using Helpers

Reference helper `.dll` files with `Copy Local = False` (`<Private>False</Private>`), then call them via `host.GetHelper<T>()`.

### `CompressionHelper` (`CompressionFacade`)
```csharp
var compression = host.GetHelper<CompressionFacade>();
byte[] decompressed;
CompressionKind kind;
if (compression != null && compression.TryDecompressAuto(rawBytes, out decompressed, out kind))
{
    byte[] recompressed = compression.Compress(decompressed, kind);
}
```
Supports `GZip`, `Zlib`, `Lz4Frame`, `Lz4Block`, `Zstd`, and `Brotli` (`Compress`/`Decompress`, `DetectFormat`, `TryDecompressAuto`).

### `SqliteHelper` (`SqliteHelperFacade` / `SqliteSession`)
```csharp
var sqlite = host.GetHelper<SqliteHelperFacade>();
if (sqlite != null && sqlite.IsSqlite(rawBytes))
{
    using (var session = SqliteSession.Open(rawBytes))
    {
        var tables = session.GetTableNames();
        var rows = session.Query("SELECT * FROM sqlite_master");
        byte[] updatedDb = session.ExportBytes();
    }
}
```
Also provides pure-managed read-only access via `sqlite.Open(rawBytes)` (`SqliteDatabase`).

## External Plugin IPC

See [PLUGIN_COMMUNICATION.md](PLUGIN_COMMUNICATION.md) for the full stdin/stdout protocol and examples.
