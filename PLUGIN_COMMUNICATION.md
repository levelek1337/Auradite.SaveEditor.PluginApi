# Auradite Save Editor — Plugin Communication

## 1. Directory Layout

```text
C:\Auradite\SaveEditor\
├── Helpers\
│   ├── Auradite.SaveEditor.PluginApi.dll
│   ├── CompressionHelper.dll
│   ├── Gvas.UnrealHelper.dll
│   └── SqliteHelper.dll
└── Plugins\
    └── <TitleId>\
        ├── MyPlugin.dll              (C# .NET 4.8 plugin)
        └── or plugin.py / plugin.json (Python / any external executable)
```

Examples:
* [Examples/PythonPluginExample/plugin.py](Examples/PythonPluginExample/plugin.py) (+ `plugin.json`)
* [Examples/CSharpPluginExample/ExampleSavePlugin.cs](Examples/CSharpPluginExample/ExampleSavePlugin.cs)

---

## 2. External Plugins (stdin/stdout IPC)

When `C:\Auradite\SaveEditor\Plugins\<TitleId>\` contains `plugin.py` or `plugin.json`, Auradite starts the process without writing any temporary save file to disk. Communicate with the host purely in memory over stdin/stdout IPC (`GET_BLOB`, `LIST_SAVES`, `READ_BLOB`, `WRITE_BLOB`, `COMMIT_B64`, `SAVE_B64`).

### Commands sent to `stdout` (flush after each line):

| Command | Host behavior |
|---|---|
| `ATTACH <hwnd>` | Embeds the native window (`HWND`) into the plugin panel (`610x254` default) |
| `DETACH` | Hides the custom UI overlay and restores Auradite's standard editor |
| `XUID` | Writes the signed-in user's decimal XUID to `stdin` |
| `XUIDHEX` | Writes the signed-in user's hex XUID to `stdin` |
| `UISIZE` | Writes the plugin panel client size as `<width>x<height>` to `stdin` |
| `INFO` | Writes single-line JSON with `titleIdHex`, `titleIdDecimal`, `gameName`, `blobName`, `xuid`, `xuidHex`, `uiWidth`, `uiHeight` to `stdin` |
| `GET_BLOB` | Writes the active blob in memory as `BLOB_DATA <base64>` (or `BLOB_ERR`) to `stdin` |
| `LIST_SAVES` | Writes JSON array of save containers (`fileName`, `displayName`, `size`, `modified`) to `stdin` |
| `READ_BLOB <containerB64> <blobB64>` | Reads a blob from a container; replies `BLOB_DATA <base64>` or `BLOB_ERR` on `stdin` |
| `WRITE_BLOB <containerB64> <blobB64> <dataB64>` | Writes a blob to a container; replies `OK` or `ERR <message>` on `stdin` |
| `COMMIT_B64 <base64>` | Commits edited bytes from memory; replies `OK` or `ERR <reason>` on `stdin` |
| `SAVE_B64 <base64>` | Commits, saves, and uploads from memory; replies `OK` or `ERR <reason>` on `stdin` |
| `COMMIT [path]` | Reloads `sys.argv[1]` (or `path`) locally; replies `OK` or `ERR <reason>` on `stdin` |
| `SAVE [path]` | Reloads `sys.argv[1]` (or `path`), uploads and verifies; replies `OK` or `ERR <reason>` on `stdin` |
| `STATUS <Info\|Success\|Warning\|Error> <text>` | Updates Auradite's status bar |

### `plugin.json`:

```json
{
  "name": "My Editor",
  "command": "my_editor.exe",
  "args": [],
  "blobFilter": ""
}
```
(`blobFilter` is an optional case-insensitive regex matching the blob name.)

---

## 3. C# Plugins (`.dll`, .NET 4.8 / C# 7.3)

Reference `Auradite.SaveEditor.PluginApi.dll` with `Copy Local = False` (`<Private>False</Private>`).

### Key `SaveContext` & `ISaveHost` members:
* `SaveContext`: `TitleIdHex`, `TitleIdDecimal`, `GameName`, `ContainerName`, `BlobName`, `UserXuid`, `RawData`, `RawStream`, `OpenRawMemoryStream()`.
* `ISaveHost` metadata: `CurrentTitleIdHex`, `CurrentTitleIdDecimal`, `CurrentGameName`, `CurrentUserXuid`, `PluginsDirectory`, `HelpersDirectory`, `HelpersDataDirectory`, `PluginUiHostHandle`, `PluginUiWidth`, `PluginUiHeight`.
* UI: `ShowPluginControl(controlOrForm)`, `AttachNativeWindow(hwnd)`, `HidePluginUi()`.
* Commit & save: `CommitEditedBytes(bytes)`, `CommitEditedStream(stream)`, `CommitEditedText(text)`, `SaveAndUploadAsync(bytes)`, `SaveAndUploadStreamAsync(stream)`.
* Saves & blobs: `ListSavesJson()`, `ReadBlob(container, blob)`, `WriteBlob(container, blob, bytes)`, `ReadSiblingBlob(name)`, `WriteSiblingBlob(name, bytes)`, `OpenSiblingBlobStream(name)`, `WriteSiblingBlobStream(name, stream)`.
* Helpers: `GetHelper<T>()` / `GetHelper(Guid)` — e.g. `CompressionFacade`, `GvasFacade`, `SqliteHelperFacade`.
* Feedback: `SetStatus(message)`, `Log(message)`.
