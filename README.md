# SnapIt

A super lightweight, native Windows screenshot & quick-annotation tool — a personalized, local-only Lightshot clone built with C# / .NET 8 (WinForms + native Win32).

## Features

- **Ultra-lightweight footprint**: Runs quietly in the Windows System Tray with zero background bloat and releases capture buffers immediately after each screenshot.
- **Instant multi-monitor & Per-Monitor DPI v2 capture**: Freezes all monitors at native pixel resolution with zero flicker.
- **Lightshot-style selection**:
  - Click and drag to select any region, with live `W × H` dimensions badge
  - Drag to move or use 8 handles to resize the selection
  - `Ctrl+A` to select the current monitor (press twice for full virtual desktop)
- **Built-in annotation tools**:
  - **Pen** (freehand smooth strokes)
  - **Line** (hold `Shift` to snap to 45°)
  - **Arrow** (crisp filled arrowhead; hold `Shift` to snap to 45°)
  - **Rectangle** (hold `Shift` for square)
  - **Highlighter** (translucent wide marker)
  - **Text** (inline text placement)
  - **Color Picker** (10 curated swatches + custom color dialog)
  - **Undo / Redo** (`Ctrl+Z` / `Ctrl+Y`)
  - **Mouse Wheel** to adjust stroke thickness or font size on the fly
- **Fast actions**:
  - **Copy to Clipboard** (`Ctrl+C`, `Enter`, or double-click inside selection)
  - **Save to File** (`Ctrl+S` — PNG, JPG, or BMP)
  - **Cancel** (`Esc` or right-click)
- **Customizable Settings**:
  - Global hotkey (defaults to `Ctrl + Shift + X`, customizable to any key/combo)
  - Default save folder & image format
  - Optional **Start with Windows** toggle

## Shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl + Shift + X` *(configurable)* | Trigger screenshot overlay |
| `Left-click tray icon` | Trigger screenshot overlay |
| `Ctrl+A` | Select current monitor (press again for all monitors) |
| `Ctrl+C` / `Enter` / `Double-click` | Copy screenshot to clipboard |
| `Ctrl+S` | Save screenshot to file |
| `Ctrl+Z` / `Ctrl+Y` | Undo / Redo annotation |
| `Mouse Wheel` | Adjust stroke thickness / text font size |
| `Shift` *(while drawing)* | Constrain Line/Arrow to 45° or Rectangle to square |
| `Esc` / `Right-click` | Cancel active tool or close overlay |

> **Windows 11 Tip:** If Windows Snipping Tool already claims the `PrintScreen` key, disable **Settings → Accessibility → Keyboard → Use the Print screen key to open screen capture**, or choose a custom hotkey in SnapIt's Settings.

## Building from Source

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows.

```powershell
# Run in development
dotnet run --project src/SnapIt/SnapIt.csproj

# Build a compact single-file executable
dotnet publish src/SnapIt/SnapIt.csproj -c Release -r win-x64 --no-self-contained -o publish
```

Settings are stored locally in `%AppData%\SnapIt\settings.json`.

## License

[MIT](LICENSE)
