# Funkis PDF

En snabb, avskalad PDF-läsare för ritningar. Avalonia (C#) och PDFium. Webbplats: [funkispdf.se](https://funkispdf.se) (källan ligger i `docs/`).

- **Låser inte filen** medan du tittar. Den laddas om automatiskt när den ändras på disk (t.ex. ny export från Revit).
- **Sidändringar sparas direkt.** Vid varje ändring låses filen, kontrolleras, skrivs och släpps – på några hundradelar. Är filen öppen i ett annat program, eller har den ändrats utifrån, görs ingen ändring alls. Ångra skriver tillbaka; "Återställ original" i statusraden ger exakt den ursprungliga filen. Före första ändringen läggs en kopia i `%LOCALAPPDATA%\FunkisPdf\Backup` (rensas efter 30 dagar). Bokmärken och formulär följer med.
- **Sidor**: dra i sidpanelen för att flytta, Delete för att ta bort (sidpanelen måste ha fokus), högerklick för fler val.
- **Mätning**: längd (med kedjemått), area, skala och kalibrering. Skalan gissas ur ritningshuvudet. Fäster mot ändpunkter, skärningar, mittpunkter, vinkelrätt och på linje.
- **Skiss**: penna och text ovanpå ritningen (i verktygsfältet; i helskärm i en list som fälls ner vid överkanten). Visas bara i läsaren – sparas aldrig i filen.
- **Kopiera bild** (Ctrl+C eller kameraknappen): det som syns av sidan, med mått och skisser, kopieras som bild. Toasten erbjuder "Spara", som lägger bilden i Windows mapp Skärmbilder (som Skärmklippverktyget) – aldrig bredvid PDF:en.
- **Sök i text** (Ctrl+F): träffarna markeras på sidorna, Enter/Shift+Enter (eller F3) bläddrar. Hittar text som ligger som text i PDF:en, inte text som exporterats som linjer.
- **En process, ett fönster per fil**. Öppnas en PDF medan programmet redan körs (t.ex. dubbelklick i Utforskaren) lämnas den över till det som körs – på under 0,1 s – och en fil som redan är öppen tas fram i sitt fönster.
- **Andra filer i mappen**: "Välj annan PDF i samma mapp" i verktygsfältet visar alla PDF:er i mappen med en förhandsvisning av första sidan, antal sidor och när filen ändrades. Skriv för att filtrera, pilar och Enter för att öppna. ← → (eller pilarna som syns när musen är vid ritningens kant) bläddrar direkt till föregående/nästa fil.

## Kortkommandon

| | |
|---|---|
| Ctrl+O / Ctrl+Shift+S | Öppna / Spara en kopia som |
| Ctrl+W | Stäng fönstret |
| Ctrl+C | Kopiera bild av vyn (med mått och skisser) |
| Ctrl+F, Enter / Shift+Enter, F3 | Sök i texten, nästa / föregående träff |
| Ctrl+Z / Ctrl+Y | Ångra / Gör om (sidordning och rotation; med penna/text valt: senaste skissen) |
| Ctrl+R / Ctrl+Shift+R | Rotera markerade sidor (eller aktuell sida) medurs / moturs |
| V, L, A, K | Panorera, Mät längd, Mät area, Skala/kalibrera |
| P, T | Penna, Text (Enter avslutar texten, Shift+Enter ny rad) |
| Enter / dubbelklick / högerklick | Avsluta mätning |
| Esc | Avbryt mätning, avmarkera, tillbaka till panorering |
| Delete | Ta bort markerad mätning eller skiss (markera med handen) |
| Shift (vid mätning) | Rak linje |
| Mellanknapp eller mellanslag + dra | Panorera i alla verktyg |
| Ctrl+hjul, Ctrl+Plus/Minus | Zooma |
| Ctrl+0 / Ctrl+1 / Ctrl+2 | Hela sidan / 100 % / Sidbredd |
| PgUp/PgDn, Home/End | Bläddra sidor |
| Ctrl+B | Visa/dölj sidpanel |
| ← / → | Föregående/nästa PDF i samma mapp |
| F11 eller Ctrl+L | Helskärm (presentation): pilar, mellanslag eller mushjul byter sida, Esc avslutar |
| Alt (vid mätning) | Mät utan fästning |

## Bygga och köra

```powershell
dotnet run --project src/FunkisPdf -- "C:\sökväg\ritning.pdf"
```

Fristående version för Windows:

```powershell
dotnet publish src/FunkisPdf -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -o publish/win
```

En enda portabel exe-fil (ca 33 MB, ingen installation, startar på ca 0,6 s):

```powershell
dotnet publish src/FunkisPdf -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish/portable
```

Exe-filen packar vid första starten upp PDFium och Skia till `%TEMP%\.net\FunkisPDF`.

Installera på den egna datorn utan Inno Setup (samma mapp, startmeny och registrering för .pdf som installationsprogrammet), till exempel för att testköra:

```powershell
dotnet publish src/FunkisPdf -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -p:PublishSingleFile=true -p:PublishTrimmed=true -p:DebugType=none -o publish/installer
powershell -ExecutionPolicy Bypass -File installer\dev-install.ps1
```

Kör samma två rader igen för att uppdatera. `installer\dev-uninstall.ps1` tar bort allt igen.

Kör skriptet i ett PowerShell-fönster öppnat från Startmenyn. Startat inifrån en Store-app (t.ex. Claude-appens terminal) virtualiseras registret, så Windows ser aldrig installationen – skriptet säger då ifrån.

**Ny version:** ändra `<Version>` i `src/FunkisPdf/FunkisPdf.csproj`, committa och pusha en tagg (`git tag v0.9.1 && git push origin v0.9.1`). GitHub Actions (`.github/workflows/release.yml`) kör testerna, bygger installationsprogrammet med Inno Setup och den portabla exe-filen, provinstallerar, startar och avinstallerar, och lägger filerna i en release.

## Tester

Testerna skapar egna, påhittade PDF-filer (`tests/Fixtures/TestPdf.cs`), så de behöver inga riktiga ritningar och kan köras var som helst. Varje kontroll skrivs ut som `ok` eller `FAIL`; avslutningskoden är 0 bara om allt gick igenom.

```
dotnet run --project tests/CoreCheck -c Release
dotnet run --project tests/Screens -c Release                      # språket följer Windows
FUNKIS_LANG=en dotnet run --project tests/Screens -c Release -- artifacts/screens-en
```

- `tests/CoreCheck` – kärnan utan gränssnitt: läsning, rendering, skalgissning, fästning, textsökning, direktsparning, backup, lås, ångra, ändrad på disk, rotation. Med egna filer som argument (`CoreCheck a.pdf b.pdf`) görs de allmänna kontrollerna på dem – **testet skriver till filerna, kör bara på kopior.**
- `tests/Screens` – kör det riktiga fönstret utan skärm, med simulerad mus och tangentbord: skalfråga, mätning med fästning, flytta/rotera sidor, toast-texter, ångra, omladdning, bläddring, fillistan, fullskärm, skiss, sök och kopiera/spara bild. Sparar skärmbilder i `artifacts/screens-<språk>/`.

- `tests/Stress` – kör allt programmet gör med en fil (öppna, rendera, text, skalgissning, fästning, sök, flytta sidor och ångra på en kopia) på varje PDF i en eller flera mappar. Varje fil körs i en egen process, så en krasch inne i PDFium stoppar bara den filen. Rapporten (`artifacts/stress/report.txt`) delar upp filerna i krasch, hänger sig, fel, fel resultat, långsam, vägrad med meddelande och ok. Kända problem som inte går att rätta i Funkis PDF står i `tests/Stress/known-problems.txt`.

```
bash tests/Stress/get-corpus.sh ../pdf-corpus                    # ca 1 900 test-PDF:er från pdf.js, qpdf och py-pdf (ca 210 MB)
dotnet run --project tests/Stress -c Release -- ../pdf-corpus
```

GitHub Actions (`.github/workflows/ci.yml`) kör båda på varje push och pull request, gränssnittstestet på engelska och svenska. Sedan byggs den portabla exe-filen och startas en gång. Skärmbilderna och exe-filen bifogas körningen. Stresstestet körs som ett eget jobb bredvid, och dess rapport bifogas också.

## Diagnostik

- `FUNKIS_LOG=<fil>` loggar filhändelser (omladdning m.m.).
- `FUNKIS_TIMING=<fil>` mäter starttiden och stänger appen direkt.
- `FUNKIS_SCREENSHOTS=<mapp>` sparar bilder där i stället för i Skärmbilder (används av testerna).
- `FUNKIS_BACKUPDIR=<mapp>` lägger säkerhetskopiorna där i stället för i `%LOCALAPPDATA%\FunkisPdf\Backup` (används av stresstestet).
- `FUNKIS_LANG=sv|en` tvingar fram ett språk (och talformat). Annars följer språket Windows visningsspråk: svenska om det är svenska, annars engelska.

## Fel och kraschloggar

Loggar sparas i `%LOCALAPPDATA%\FunkisPdf\Logs` (`FUNKIS_LOGDIR` ändrar mappen). Ingenting skickas någonstans.

- `session.log` – korta anteckningar om vad programmet gör (öppnad fil, verktyg, sidändringar). Bara filnamn, aldrig hela sökvägar eller innehåll.
- `crash-*.txt` – en rapport per oväntat fel: version, Windows, språk, felet och de senaste anteckningarna. De 20 senaste sparas.
- Fel i gränssnittet eller i en åtgärd fångas: programmet visar "Något gick fel" och fortsätter.
- En krasch som .NET inte kan fånga (t.ex. inne i PDFium) märks vid nästa start, eftersom markeringsfilen `running` finns kvar: då blir förra sessionens logg en rapport och en toast erbjuder "Visa logg".

## Språk

Texterna står på engelska i koden (`L.T("…")` / `L.F("…{0}", x)`) och den engelska texten är nyckeln. Svenska finns i `src/FunkisPdf/L.Sv.cs`. Ett nytt språk är en ny ordbok av samma slag plus en rad i `L.Pick()`. Mått och tal formateras enligt Windows regionala inställningar.

## Begränsningar just nu

- Mätningar, skisser och skalor sparas inte i filen; de finns kvar så länge filen är öppen (även vid omladdning).
- Ett fåtal extrema filer klarar PDFium inte (se `tests/Stress/known-problems.txt`): en kraschar, två tar minuter att rita. En sida som PDFium inte kan läsa visas tom.
- Fästning fungerar bara mot vektorlinjer, inte mot ritningar som ligger som bild i PDF:en.

## Licens

Funkis PDF är fri programvara under [GNU General Public License, version 3 eller senare](LICENSE) (GPL-3.0-or-later). Copyright © 2026 Albin Holmgren.

Programmet bygger på PDFium, Avalonia, SkiaSharp, typsnittet Inter och .NET. Alla har tillåtande licenser som fungerar med GPLv3. Texterna finns i [`licenses/`](licenses/) och samlade i [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) (byggs med `python licenses/make_notices.py`), och följer med programmet: som filer i installationsmappen och i "Om Funkis PDF" (F1 eller versionsnumret i statusraden).
