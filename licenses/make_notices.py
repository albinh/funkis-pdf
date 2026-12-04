"""Builds THIRD-PARTY-NOTICES.txt from the licence texts in this folder: python licenses/make_notices.py

The texts come from the packages Funkis PDF ships with (NuGet packages, the .NET runtime, and the licences/
folder of the PDFium build from bblanchon/pdfium-binaries). When a dependency is updated, replace its text here
and run the script again.
"""
from pathlib import Path

here = Path(__file__).parent
root = here.parent

# (component, what it is used for, licence, website, files)
COMPONENTS = [
    ("PDFium", "reading and drawing PDF files", "Apache-2.0 / BSD-3-Clause",
     "https://pdfium.googlesource.com/pdfium", ["pdfium/pdfium.txt"]),
    ("pdfium-binaries", "prebuilt PDFium", "MIT", "https://github.com/bblanchon/pdfium-binaries", ["pdfium/pdfium-binaries.txt"]),
    ("Libraries built into PDFium", "", "see each text", "", [
        "pdfium/abseil.txt", "pdfium/agg23.txt", "pdfium/dragonbox-Apache2-LLVM.txt", "pdfium/dragonbox-Boost.txt",
        "pdfium/fast_float.txt", "pdfium/freetype.txt", "pdfium/harfbuzz.txt", "pdfium/highway.txt", "pdfium/icu.txt",
        "pdfium/lcms.txt", "pdfium/libjpeg_turbo.md", "pdfium/libjpeg_turbo.ijg", "pdfium/libopenjpeg.txt",
        "pdfium/libpng.txt", "pdfium/llvm-libc.txt", "pdfium/simdutf.txt", "pdfium/zlib.txt"]),
    ("Avalonia", "user interface", "MIT", "https://avaloniaui.net", ["avalonia.txt"]),
    ("Inter", "user interface font", "SIL Open Font License 1.1", "https://rsms.me/inter", ["inter-ofl.txt"]),
    ("SkiaSharp", "graphics", "MIT", "https://github.com/mono/SkiaSharp", ["skiasharp.txt"]),
    ("HarfBuzzSharp", "text shaping", "MIT", "https://github.com/mono/SkiaSharp", ["harfbuzzsharp.txt"]),
    ("Skia, HarfBuzz, ANGLE and others (in SkiaSharp/HarfBuzzSharp)", "", "see each text", "", ["skiasharp-harfbuzzsharp-third-party.txt"]),
    ("ANGLE (Avalonia build)", "OpenGL on Windows", "BSD-3-Clause", "https://github.com/AvaloniaUI/angle", ["angle.txt"]),
    ("MicroCom", "Avalonia on Windows", "MIT", "https://github.com/kekekeks/MicroCom", ["microcom.txt"]),
    ("Tmds.DBus", "Avalonia on Linux", "MIT", "https://github.com/tmds/Tmds.DBus", ["tmds-dbus.txt"]),
    (".NET runtime", "runs the program, included in the exe", "MIT", "https://github.com/dotnet/runtime",
     ["dotnet.txt", "dotnet-third-party.txt"]),
]

out = []
out.append("Funkis PDF – third-party software notices\n")
out.append("Funkis PDF is free software, licensed under the GNU General Public License, version 3 or (at your option)\n"
           "any later version (see LICENSE). It includes the following components, each under its own licence.\n"
           "All of them are compatible with GPL-3.0.\n\n")
for name, use, lic, url, _ in COMPONENTS:
    line = f"  - {name}"
    if use: line += f" ({use})"
    line += f": {lic}"
    if url: line += f"  {url}"
    out.append(line + "\n")
out.append("\nPortions of this software are copyright © The FreeType Project (www.freetype.org). All rights reserved.\n")
out.append("This software is based in part on the work of the Independent JPEG Group.\n")
for name, _, _, _, files in COMPONENTS:
    for f in files:
        text = (here / f).read_text(encoding="utf-8-sig", errors="replace").strip()
        out.append("\n\n" + "=" * 100 + f"\n{name} – {Path(f).name}\n" + "=" * 100 + "\n\n" + text + "\n")

(root / "THIRD-PARTY-NOTICES.txt").write_text("".join(out), encoding="utf-8", newline="\n")
print(f"THIRD-PARTY-NOTICES.txt: {sum(len(s) for s in out) // 1024} kB")
