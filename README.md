<div align="center">

<img src="Assets/icon.png" width="96" alt="AhsAnnotate icon"/>

# AhsAnnotate

**Your page. Your zoom. Your ink.**

A free, open-source PDF annotation app for Windows 10 and 11, built for teaching and presenting.

[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

</div>

## Why AhsAnnotate?

Annotate a portrait A4 PDF on a landscape monitor and most tools shrink the page
into a small compact rectangle in the middle of the screen, with wasted space on
both sides. AhsAnnotate breaks that limitation:

- **Fit Width by default** — the page fills the full width of your 1920×1080 or 4K
  monitor. Scroll or drag to move through it. The page is never forced small.
- **Your zoom, your position** — click with the pointer tool to zoom in exactly
  where you clicked, Alt/right-click to zoom out, drag to position the page.
  That zoom and position stay **fixed** when you switch to the pen, change
  pages, or enter fullscreen. Nothing ever auto-refits behind your back.
- **Neat, clean fullscreen** — the whole screen is just the PDF and a floating
  toolbar at the bottom centre. No app name, no top options, no clutter.
  Perfect for classes, recordings and presentations.
- **Ink anchored to the page** — annotations are stored in PDF page
  coordinates, so they stay exactly where you wrote them at any zoom.

## Features

- Open **PDF** files and **images** (PNG, JPG, BMP, GIF, WebP) — file dialog,
  drag and drop, or command-line argument. Fully self-contained: AhsAnnotate
  never requires any other software to be installed.
- View modes: **Fit Width**, **Fit Page**, **Free Zoom**, plus manual zoom
  − / % / + in the toolbar, Ctrl+mouse-wheel zoom anchored at the cursor,
  wheel scroll, middle-mouse pan.
- Floating bottom-centre **toolbar** (draggable): pointer, pen, highlighter,
  eraser, 5 ink colours, 3 pen thicknesses, undo/redo, zoom, page
  previous/next, slide count, fullscreen toggle.
- **Note-style pen options** (click the pen again): Fountain, Brush, Pencil
  and Marker pen types, thickness slider, 10-colour palette. Stylus pressure
  is supported for fountain/brush/pencil.
- **Eraser options**: stroke eraser and clear-all-ink for the page.
- **Air Command-style radial quick menu**: right-click with a drawing tool to
  switch tools, undo, or jump to the next page without reaching for the toolbar.
- **Slide list on demand**: click the slide count (e.g. `3 / 24`) to show page
  thumbnails, click it again to hide them — works in fullscreen too.
- **Autosave**: your ink is saved automatically per file and restored when you
  reopen it (`%AppData%\AhsAnnotate\annotations\`).
- **Export annotated PDF**: a new PDF with the original pages preserved and
  your strokes drawn on top as crisp vector lines (highlighter transparency
  included). `Ctrl+Shift+E`.
- **Export page as PNG** for sharing a single annotated page.
- Keyboard shortcuts: `V` pointer, `P` pen, `H` highlighter, `E` eraser,
  `Ctrl+Z` / `Ctrl+Y` undo/redo, `PageUp`/`PageDown` and `←`/`→` pages,
  `+`/`−` zoom, `F11` fullscreen, `Esc` exit/close, `Ctrl+O` open.
- Per-monitor DPI awareness: sharp on 1080p, 4K and mixed-DPI setups.
- Mouse, touch and stylus input.

## The name

**AhsAnnotate** = **AhsAn** + **Annotate**. The creator's name, AhsAn, shares its
"An" with Annotate: *Ahs**An**notate*. "Ahsan" also means *the best / most
beautiful* — annotate, beautifully.

Created by **AhsAn (Ahsanul Haque)**.

## Download

Grab the latest `AhsAnnotate.exe` from the
[Releases](https://github.com/Ahsann4567/AhsAnnotate/releases) page — a single
self-contained file, no installer and no .NET runtime needed. Windows 10/11
(64-bit).

## Build from source

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/Ahsann4567/AhsAnnotate.git
cd AhsAnnotate
dotnet build -c Release
dotnet run -c Release
```

Publish a self-contained single-file executable:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -o publish
```

## Technology

- C# / .NET 8 / WPF (Windows 10/11)
- [PDFtoImage](https://github.com/sungaila/PDFtoImage) (MIT) — PDF rendering
  via PDFium + SkiaSharp
- [PdfSharpCore](https://github.com/ststeiger/PdfSharpCore) (MIT) — vector
  annotated-PDF export

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Roadmap

- Screen annotation overlay (draw over any app)
- Shapes, arrows, text boxes and laser pointer
- Two-page / continuous scroll view
- PPTX support only if a self-contained renderer becomes viable;
  AhsAnnotate will never require PowerPoint or LibreOffice.

## License

[MIT](LICENSE) — free to use, modify and share.
Copyright (c) 2026 AhsAn (Ahsanul Haque).
