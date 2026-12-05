# Funkis PDF

A fast, uncluttered PDF reader for drawings – for everyone who reads them: architects, engineers, builders and clients. Windows, free and open source (GPLv3). C#, Avalonia and PDFium.

> 🇸🇪 En snabb, avskalad PDF-läsare för ritningar. Programmet finns på svenska och engelska – läs mer och ladda ner på **[funkispdf.se](https://funkispdf.se)**.

**Download:** [latest release](https://github.com/albinh/funkis-pdf/releases/latest) – an installer for Windows 10 and 11 (no admin rights needed). The website's source is in [`docs/`](docs/).

## Features

- **Doesn't lock the file** while you look at it. It reloads by itself when the file changes on disk (e.g. a new export from Revit). Measurements, sketches and scales follow their page by its content, not its page number: they stay on pages that are unchanged (even if moved), and are removed from pages that changed or disappeared, so they never end up on a different drawing.
- **Page changes are saved directly.** For each change the file is locked and checked, the new version is written in full to a temporary file next to it, and that file then replaces the original in one step – so a crash or a lost network drive never leaves a half-written PDF. If the file is open in another program, or has changed from outside, nothing is changed at all. Undo writes back; "Restore original" in the status bar gives exactly the original file. Before the first change a copy is put in `%LOCALAPPDATA%\FunkisPdf\Backup` (cleared after 30 days); if that copy can't be made, the change is not made either. Bookmarks and forms are kept.
- **Pages**: drag in the page panel to move, Delete to remove (with the page panel focused), right-click for more.
- **Measuring**: length (with chained dimensions), area, scale and calibration. The scale is guessed from the title block. Snaps to endpoints, intersections, midpoints, perpendicular and on-line.
- **Sketching**: pen and text on top of the drawing (in the toolbar; in full screen in a bar that drops down at the top edge). Shown in the reader only – never saved to the file.
- **Copy image** (Ctrl+C or the camera button): what you see of the page, with measurements and sketches, is copied as an image. The toast offers "Save", which puts the image in Windows' Screenshots folder (like the Snipping Tool) – never next to the PDF.
- **Text search** (Ctrl+F): hits are highlighted on the pages, Enter/Shift+Enter (or F3) steps through them. Finds text stored as text in the PDF, not text exported as lines.
- **One process, one window per file.** A PDF opened while the program runs (e.g. a double-click in Explorer) is handed to the running program in under 0.1 s, and a file that is already open is brought forward in its window.
- **Other files in the folder**: "Choose another PDF in the same folder" in the toolbar lists every PDF in the folder with a preview of its first page, page count and when it changed. Type to filter, arrows and Enter to open. ← → (or the arrows that appear when the mouse is at the edge of the drawing) go straight to the previous/next file.
- **Printing** (Ctrl+P or the printer button): the Windows print dialog, then every page at 100 %, so drawings keep their scale. Only if a page is larger than the chosen paper (say A1 on A3) are you asked: shrink it to the paper, or print at 100 % and cut the edges. Portrait/landscape follows each page. Measurements and sketches are not printed.
- **Resizing the window** (or maximising it) zooms the drawing with it; a page fitted to the window stays fitted. Showing or hiding the page panel or the search bar does not change the zoom.
- **Full screen** for meetings: arrows, space or the mouse wheel turn whole pages.

## Keyboard shortcuts

| | |
|---|---|
| Ctrl+O / Ctrl+Shift+S | Open / Save a copy as |
| Ctrl+P | Print |
| Ctrl+W | Close the window |
| Ctrl+C | Copy an image of the view (with measurements and sketches) |
| Ctrl+F, Enter / Shift+Enter, F3 | Search the text, next / previous hit |
| Ctrl+Z / Ctrl+Y | Undo / Redo (page order and rotation; with pen/text selected: the last sketch) |
| Ctrl+R / Ctrl+Shift+R | Rotate the selected pages (or the current page) clockwise / counter-clockwise |
| V, L, A, K | Pan, Measure length, Measure area, Scale/calibrate |
| P, T | Pen, Text (Enter finishes the text, Shift+Enter new line) |
| Enter / double-click / right-click | Finish measuring |
| Esc | Cancel measuring, deselect, back to panning |
| Delete | Delete the selected measurement or sketch (select with the hand) |
| Shift (while measuring) | Straight line |
| Alt (while measuring) | Measure without snapping |
| Middle button, or space + drag | Pan in any tool |
| Ctrl+wheel, Ctrl+Plus/Minus | Zoom |
| Ctrl+0 / Ctrl+1 / Ctrl+2 | Whole page / 100 % / Page width |
| PgUp/PgDn, Home/End | Page through |
| Ctrl+B | Show/hide the page panel |
| ← / → | Previous/next PDF in the same folder |
| F11 or Ctrl+L | Full screen (presentation): arrows, space or the wheel change page, Esc exits |
| F1 | About Funkis PDF, licence |

## Building and running

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet run --project src/FunkisPdf -- "C:\path\drawing.pdf"
```

A single portable exe (about 35 MB, no installation, starts in about 0.6 s):

```powershell
dotnet publish src/FunkisPdf -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish/portable
```

On first start the exe unpacks PDFium and Skia to `%TEMP%\.net\FunkisPDF`.

The installer is built with [Inno Setup 6](https://jrsoftware.org/isinfo.php) from [`installer/FunkisPdf.iss`](installer/FunkisPdf.iss). It installs per user without admin rights and registers the program for .pdf ("Open with" and Default apps).

To install on your own machine without Inno Setup (same folder, Start menu entry and .pdf registration), e.g. for test runs:

```powershell
dotnet publish src/FunkisPdf -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -p:PublishSingleFile=true -p:PublishTrimmed=true -p:DebugType=none -o publish/installer
powershell -ExecutionPolicy Bypass -File installer\dev-install.ps1
```

Run the same two lines again to update; `installer\dev-uninstall.ps1` removes everything. Run the script in a PowerShell window opened from the Start menu: started from inside a Store app (e.g. the Claude app's terminal) the registry is virtualised, so Windows never sees the installation – the script refuses then.

**New version:** change `<Version>` in `src/FunkisPdf/FunkisPdf.csproj`, commit, and push a tag (`git tag v0.9.1 && git push origin v0.9.1`). GitHub Actions ([`release.yml`](.github/workflows/release.yml)) runs the tests, builds the installer, installs, starts and uninstalls the program as a check, and publishes the files as a release.

## Tests

The tests make their own, made-up PDF files ([`tests/Fixtures/TestPdf.cs`](tests/Fixtures/TestPdf.cs)), so they need no real drawings and run anywhere. Each check prints `ok` or `FAIL`; the exit code is 0 only if everything passed.

```
dotnet run --project tests/CoreCheck -c Release
dotnet run --project tests/Screens -c Release                      # language follows Windows
FUNKIS_LANG=sv dotnet run --project tests/Screens -c Release -- artifacts/screens-sv
```

- `tests/CoreCheck` – the core without UI: reading, rendering, scale guessing, snapping, text search, direct saving (via a temporary file), backup (unique names; no backup = no change), locking, undo, changed on disk, rotation, measurements following their page by content, printing (through "Microsoft Print to PDF" where it exists), crash log. With your own files as arguments (`CoreCheck a.pdf b.pdf`) the general checks run on them – **the test writes to the files, run it on copies only.**
- `tests/Screens` – runs the real window headless, with simulated mouse and keyboard: scale prompt, measuring with snapping, moving/rotating pages, toast texts, undo, reload, folder browsing and the file list, full screen, sketching, search, copy/save image, error handling and About. Saves screenshots in `artifacts/screens-<language>/`.
- `tests/Stress` – does everything the program does with a file (open, render, text, scale guess, snapping, search, page edit and undo on a copy) on every PDF in one or more folders. Each file runs in its own process, so a crash inside PDFium only stops that file. The report (`artifacts/stress/report.txt`) sorts the files into crash, hang, error, wrong result, slow, refused with a message, and ok. Known problems that can't be fixed in Funkis PDF are listed in [`tests/Stress/known-problems.txt`](tests/Stress/known-problems.txt).

```
bash tests/Stress/get-corpus.sh ../pdf-corpus                    # ~1,900 test PDFs from pdf.js, qpdf and py-pdf (~210 MB)
dotnet run --project tests/Stress -c Release -- ../pdf-corpus
```

GitHub Actions ([`ci.yml`](.github/workflows/ci.yml)) runs CoreCheck and the UI test in English and Swedish on every push and pull request, then builds the portable exe and starts it once. The stress test runs as a separate job. Screenshots, the exe and the stress report are attached to each run.

## Diagnostics

- `FUNKIS_LOG=<file>` logs file events (reloads etc.).
- `FUNKIS_TIMING=<file>` measures the startup time and closes the app right away.
- `FUNKIS_SCREENSHOTS=<folder>` saves images there instead of in Screenshots (used by the tests).
- `FUNKIS_BACKUPDIR=<folder>` puts the backups there instead of in `%LOCALAPPDATA%\FunkisPdf\Backup` (used by the stress test).
- `FUNKIS_LANG=sv|en` forces a language (and number format). Otherwise the language follows Windows' display language: Swedish if it is Swedish, otherwise English.

## Errors and crash logs

Logs are kept in `%LOCALAPPDATA%\FunkisPdf\Logs` (`FUNKIS_LOGDIR` changes the folder). Nothing is sent anywhere.

- `session.log` – short notes of what the program does (file opened, tool, page changes). File names only, never full paths or contents.
- `crash-*.txt` – one report per unexpected error: version, Windows, language, the error and the latest notes. The 20 newest are kept.
- Errors in the UI or in an action are caught: the program shows "Something went wrong" and carries on.
- A crash .NET can't catch (e.g. inside PDFium) is noticed at the next start, because the `running` marker is still there: the previous session's log becomes a report and a toast offers "Show log".

## Languages

UI texts are written in English in the code (`L.T("…")` / `L.F("…{0}", x)`), and the English text is the key. Swedish is in [`src/FunkisPdf/L.Sv.cs`](src/FunkisPdf/L.Sv.cs). A new language is a new dictionary of the same kind plus a line in `L.Pick()`. Measurements and numbers follow Windows' regional settings.

## Current limitations

- Measurements, sketches and scales are not saved in the file; they stay while the file is open (also across reloads).
- A few extreme files are too much for PDFium (see `tests/Stress/known-problems.txt`): one crashes, two take minutes to draw. A page PDFium can't read is shown blank.
- Snapping works on vector lines only, not on drawings stored as images in the PDF.
- The program is not code-signed yet, so Windows SmartScreen warns on first start.

## How it's made

Funkis PDF is designed and tested by Albin Holmgren, an architect – not a programmer. The code is written with Claude, Anthropic's AI model: Albin decides what the program should do and how it should feel to use, and tries it on real drawings in daily work; Claude writes the code. Every change is checked by the automated tests above – the UI test run in two languages and a stress test against almost 1,900 real-world PDF files.

Nobody has reviewed the code line by line. Bug reports, code review and pull requests are very welcome.

## Licence

Funkis PDF is free software under the [GNU General Public License, version 3 or later](LICENSE) (GPL-3.0-or-later). Copyright © 2026 Albin Holmgren.

It builds on PDFium, Avalonia, SkiaSharp, the Inter typeface and .NET – all under permissive licences compatible with GPLv3. Their texts are in [`licenses/`](licenses/) and collected in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) (built with `python licenses/make_notices.py`). They ship with the program: as files in the install folder and under "About Funkis PDF" (F1, or the version number in the status bar).
