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
- **No blank space, no white flash** — scrolling stops exactly flush at
  the page's top/bottom edges (Fit Width/Fit Page have no blank margin),
  and slide changes swap instantly from a pre-rendered previous/next
  cache: no white screen, no transition effect, the slide simply changes.
- **Ink anchored to the page** — annotations are stored in PDF page
  coordinates, so they stay exactly where you wrote them at any zoom.

## Features

### Library — 500+ files
- Open **many PDFs/images at once** (multi-select dialog, drag and drop files
  or folders), or **Import folder** (optionally including subfolders).
  No hard cap: the library comfortably holds **500+ files**.
- **Library panel** (`Ctrl+L`): searchable, virtualized list with an
  "✎ annotated" badge per file; click to switch documents, ✕ to remove.
  Only the active document is held in memory — the rest are path-only
  sessions, so 500 files cost almost no RAM. Switching autosaves first.
- **Export all annotated**: pick an output folder and every annotated file
  is exported as `<name>-annotated.pdf`, one at a time (load → export →
  release), with progress, cancel, and an exported/skipped/failed summary.

### Annotating
- Open **PDF** files and **images** (PNG, JPG, BMP, GIF, WebP). Fully
  self-contained: AhsAnnotate never requires any other software.
- View modes: **Fit Width**, **Fit Page**, **Free Zoom**, plus manual zoom
  − / % / + in the toolbar, Ctrl+mouse-wheel zoom anchored at the cursor,
  middle-mouse pan. Portrait A4 still opens Fit Width, filling the screen.
- **Mouse wheel**: scrolls through a tall page first; at the top/bottom
  edge the next notch changes the slide (with a cooldown so one flick
  doesn't skip slides). If the whole page fits, wheel changes slide
  directly. `Shift+wheel` always changes slide. Slide changer: prev/next,
  slide-count thumbnail toggle, page slider, and go-to-slide (`Ctrl+G`).
- **Movement lock** (toolbar, `K`): **Free** → **Vertical only** (page moves
  up/down, never left/right) → **Locked** (page fixed). Fullscreen defaults
  to Vertical only, so a hand/touch drag slides the page smoothly up and
  down while it stays horizontally centred exactly as positioned.
  One-finger touch pans with inertia and never draws; stylus still draws.
- Floating bottom-centre **toolbar** (draggable): pointer, pen, highlighter,
  eraser, **select**, **shapes**, 5 ink colours, 3 pen thicknesses,
  undo/redo, zoom, page previous/next, slide count, movement lock,
  fullscreen toggle.
- **Select tool** (`S`): drag a box around annotations, drag inside to move
  them, drag the corner handle to resize, `Delete` removes them — ideal
  with the page Locked, so the background stays fixed while only the ink
  moves. Undo/redo cover move/resize/delete.
- **Note-style pen options** (click the pen again): Fountain, Brush, Pencil
  and Marker pen types, thickness slider, 10-colour palette. Stylus pressure
  is supported for fountain/brush/pencil.
- **Shapes for maths/geometry** (`T`, Note 3 inspired): straight line,
  arrow, rectangle, ellipse, circle (centre + radius), triangle, right
  triangle, and coordinate axes. Drag to draw with live preview;
  `Shift` constrains to square/circle/45°. Shapes are stored in page
  coordinates and exported as vectors.
- **Ruler overlay** (cm/inch ticks + angle readout): drag to move, ⟳ handle
  or mouse wheel over it to rotate; pen strokes starting near its edge snap
  to a straight line along the edge. **Protractor overlay** with degree
  ticks. Overlays are never exported.
- **Laser pointer** (`L`): fading trail for presenting, never saved.
- **Eraser options**: stroke eraser and clear-all-ink for the page.
- **Air Command-style radial quick menu**: right-click with a drawing tool.

### Autosave, crash recovery, export
- **Strong autosave**: ink is saved ~150 ms after every stroke, shape,
  erase, undo or move, atomically (tmp + replace) with the previous good
  copy kept as `.bak`; a corrupt autosave falls back to the backup.
- **Crash recovery**: a session journal remembers the library, active file
  and page. If AhsAnnotate or the PC crashes, next startup offers to restore
  the previous library with annotations. Opening a file whose annotation
  came back shows a suggestion banner: export the annotated PDF now, or Later.
- **Export annotated PDF**: original pages preserved, strokes and shapes
  drawn on top as crisp vectors (highlighter transparency included).
  `Ctrl+Shift+E`. **Export page as PNG** for a single annotated page.
- Keyboard shortcuts: `V` pointer, `P` pen, `H` highlighter, `E` eraser,
  `S` select, `T` shapes, `L` laser, `K` movement lock, `Delete` delete
  selection, `Ctrl+Z` / `Ctrl+Y` undo/redo, `PageUp`/`PageDown` and
  `←`/`→` pages, `Ctrl+G` go to slide, `Ctrl+L` library, `+`/`−` zoom,
  `F11` fullscreen (covers the whole monitor, taskbar included),
  `Esc` exit/close, `Ctrl+O` open, `Ctrl+W` close file (back to start,
  file stays in the library).
- **Desktop shortcut + Open with**: first run offers a Desktop shortcut;
  the top-bar **Shortcut** button creates/repairs it anytime and adds
  AhsAnnotate to the PDF right-click "Open with" menu (per-user only,
  your default PDF app is untouched).
- **Close file** (← Close button or `Ctrl+W`): autosaves and returns to
  the start screen without quitting; the file stays in the library.
- Per-monitor DPI awareness: sharp on 1080p, 4K and mixed-DPI setups.
- Mouse, touch and stylus input.

## The name

**AhsAnnotate** = **AhsAn** + **Annotate**. The creator's name, AhsAn, shares its
"An" with Annotate: *Ahs**An**notate*. "Ahsan" also means *the best / most
beautiful* — annotate, beautifully.

Created by **AhsAn (Ahsanul Haque)**.

## Download

Two ways to get AhsAnnotate from the
[Releases](https://github.com/Ahsann4567/AhsAnnotate/releases) page.
Windows 10/11 (64-bit); neither needs a .NET runtime install.

### Install (recommended)

Download **`AhsAnnotate-Setup.exe`** and run it. It installs just for your
user account (no admin password) into
`%LocalAppData%\Programs\AhsAnnotate`, adds a Start Menu shortcut, and can
add a Desktop shortcut and a PDF right-click "Open with" entry (your
default PDF app is not changed). Uninstall any time from Windows Settings.
In-app updates keep working because the install folder is writable.

### Portable

Download **`AhsAnnotate.exe`** — a single self-contained file. Put it
anywhere and run it; no installation. On first run it offers to create a
Desktop shortcut and the PDF "Open with" entry.

## Updating

AhsAnnotate updates itself from inside the app. A few seconds after startup
it quietly checks the GitHub Releases page (silent if you are offline — it
never blocks annotating); you can also click **Update** in the top bar any
time to check manually. The current version is shown next to the app name.

When a newer version exists, a banner offers **Update now** or **Later**
(Later remembers that version and won't nag again until an even newer one
comes out). Update now downloads the new exe to
`%AppData%\AhsAnnotate\updates\` with progress and cancel, verifies it, then
asks to restart: annotations are autosaved, the portable exe is replaced in
place (the old one is kept as `.old` until the swap succeeds), and
AhsAnnotate relaunches with your file. If the exe lives somewhere not
writable (e.g. Program Files), the app says so, keeps the downloaded file,
and offers to open the release page instead.

If anything ever goes wrong, details are written to
`%AppData%\AhsAnnotate\error.log` (with the app version and stack trace),
so a bug report can include that file.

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
- Text boxes
- Two-page / continuous scroll view
- PPTX support only if a self-contained renderer becomes viable;
  AhsAnnotate will never require PowerPoint or LibreOffice.

## License

[MIT](LICENSE) — free to use, modify and share.
Copyright (c) 2026 AhsAn (Ahsanul Haque).
