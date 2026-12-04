#!/usr/bin/env bash
# Fetches the PDF test collections the stress test runs on, at fixed commits (so the results are comparable).
# About 210 MB, only the PDF files. Usage: tests/Stress/get-corpus.sh [folder]   (default: ../pdf-corpus)
# The files are test data from other projects: keep them outside this repository.
set -euo pipefail
dest="${1:-../pdf-corpus}"
mkdir -p "$dest"

fetch() { # name url commit sparse-pattern
  local dir="$dest/$1"
  if [ "$(git -C "$dir" rev-parse HEAD 2>/dev/null)" = "$3" ]; then echo "$1: already there"; return; fi
  rm -rf "$dir"
  git init -q "$dir"
  git -C "$dir" remote add origin "$2"
  git -C "$dir" sparse-checkout set --no-cone "$4"
  git -C "$dir" fetch -q --depth 1 --filter=blob:none origin "$3"
  git -C "$dir" checkout -q FETCH_HEAD
  echo "$1: $(find "$dir" -iname '*.pdf' | wc -l) PDF files"
}

fetch pdfjs  https://github.com/mozilla/pdf.js.git       1ddb90f674175e55e1eb453548993e360418e213 '/test/pdfs/*.pdf'
fetch py-pdf https://github.com/py-pdf/sample-files.git  ef81aaf7595f8662f063375a9cd5cb6671ffb295 '*.pdf'
fetch qpdf   https://github.com/qpdf/qpdf.git            534fa9a3c02378ea4725d9361dde16bf3d3d3d32 '*.pdf'
