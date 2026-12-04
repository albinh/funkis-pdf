# Installs the current build for the current user, without Inno Setup – the same folder, Start menu
# entry and registry keys as FunkisPdf.iss. Run again after each new build to update.
# Build first:  dotnet publish src/FunkisPdf -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true
#               -p:PublishSingleFile=true -p:PublishTrimmed=true -p:DebugType=none -o publish/installer
# Remove with:  installer\dev-uninstall.ps1
$ErrorActionPreference = 'Stop'

$AppName = 'Funkis PDF'
$AppExe  = 'FunkisPDF.exe'
$ProgId  = 'FunkisPDF.pdf'
$RegName = 'FunkisPDF'
$src = Join-Path $PSScriptRoot '..\publish\installer'
$app = Join-Path $env:LOCALAPPDATA "Programs\$AppName"
$exe = Join-Path $app $AppExe

# Run from inside a Store (MSIX) app – e.g. a terminal in such an app – the registry is virtualized:
# the keys would only exist inside that app's bubble, and Windows would never see the install.
$procId = $PID
for ($i = 0; $i -lt 20 -and $procId; $i++) {
    $p = Get-CimInstance Win32_Process -Filter "ProcessId = $procId" -ErrorAction SilentlyContinue
    if (-not $p) { break }
    if ($p.ExecutablePath -like '*\WindowsApps\*') {
        throw "Started from a Store app ($($p.Name)), where registry changes stay invisible to Windows. Run this from a PowerShell window opened from the Start menu."
    }
    $procId = $p.ParentProcessId
}

if (-not (Test-Path (Join-Path $src $AppExe))) { throw "No build in $src – publish first (see the top of this script)." }
if (Get-Process FunkisPDF -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
    throw "$AppName is running – close it and run this again."
}

$sv = (Get-UICulture).TwoLetterISOLanguageName -eq 'sv'
$docName = if ($sv) { 'PDF-dokument' } else { 'PDF document' }
$desc = if ($sv) { 'Snabb, avskalad PDF-läsare för ritningar: mät, sök och ändra sidor.' } else { 'Fast, minimal PDF viewer for drawings: measure, search and edit pages.' }

# Files
New-Item -ItemType Directory -Force $app | Out-Null
Copy-Item (Join-Path $src "*") $app -Recurse -Force -Exclude *.pdb

# Start menu
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) "$AppName.lnk"
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk); $s.TargetPath = $exe; $s.WorkingDirectory = $app; $s.IconLocation = "$exe,0"; $s.Save()

# Registry (HKCU), as in FunkisPdf.iss
function Set-Reg($key, $name, $value) {
    $path = "HKCU:\Software\$key"
    if (-not (Test-Path $path)) { New-Item -Path $path -Force | Out-Null }
    if ($name -eq '') { Set-Item -Path $path -Value $value } else { New-ItemProperty -Path $path -Name $name -Value $value -PropertyType String -Force | Out-Null }
}
$open = "`"$exe`" `"%1`""
Set-Reg "Classes\$ProgId" '' $docName
Set-Reg "Classes\$ProgId\DefaultIcon" '' "`"$exe`",0"
Set-Reg "Classes\$ProgId\shell\open\command" '' $open
# Name and icon in the "Open with" dialog (Windows 8 and later read these from the ProgId).
Set-Reg "Classes\$ProgId\Application" 'ApplicationName' $AppName
Set-Reg "Classes\$ProgId\Application" 'ApplicationIcon' "`"$exe`",0"
Set-Reg "Classes\$ProgId\Application" 'ApplicationDescription' $desc
Set-Reg "Classes\$ProgId\Application" 'ApplicationCompany' 'Albin Holmgren'
Set-Reg "Classes\.pdf\OpenWithProgids" $ProgId ''
Set-Reg "Classes\Applications\$AppExe" 'FriendlyAppName' $AppName
Set-Reg "Classes\Applications\$AppExe\SupportedTypes" '.pdf' ''
Set-Reg "Classes\Applications\$AppExe\shell\open\command" '' $open
Set-Reg "$RegName\Capabilities" 'ApplicationName' $AppName
Set-Reg "$RegName\Capabilities" 'ApplicationDescription' $desc
Set-Reg "$RegName\Capabilities" 'ApplicationIcon' "`"$exe`",0"
Set-Reg "$RegName\Capabilities\FileAssociations" '.pdf' $ProgId
Set-Reg 'RegisteredApplications' $RegName "Software\$RegName\Capabilities"

# Settings > Apps > Installed apps. Same key as the Inno Setup AppId, so a real install replaces it.
Copy-Item (Join-Path $PSScriptRoot 'dev-uninstall.ps1') (Join-Path $app 'uninstall.ps1') -Force
$version = (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*$', ''
$un = 'Microsoft\Windows\CurrentVersion\Uninstall\{6F1C2A0E-4B7D-4E59-9C3A-2D8B5E7F1A44}_is1'
Set-Reg $un 'DisplayName' $AppName
Set-Reg $un 'DisplayIcon' "`"$exe`",0"
Set-Reg $un 'DisplayVersion' $version
Set-Reg $un 'Publisher' 'Albin Holmgren'
Set-Reg $un 'InstallLocation' $app
Set-Reg $un 'UninstallString' "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$app\uninstall.ps1`""
Set-Reg $un 'InstallDate' (Get-Date -Format 'yyyyMMdd')
$sizeKb = [int]((Get-ChildItem $app -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
New-ItemProperty "HKCU:\Software\$un" -Name EstimatedSize -Value $sizeKb -PropertyType DWord -Force | Out-Null
New-ItemProperty "HKCU:\Software\$un" -Name NoModify -Value 1 -PropertyType DWord -Force | Out-Null
New-ItemProperty "HKCU:\Software\$un" -Name NoRepair -Value 1 -PropertyType DWord -Force | Out-Null

# Tell Explorer that file associations changed.
Add-Type -Namespace Win32 -Name Shell -MemberDefinition '[DllImport("shell32.dll")] public static extern void SHChangeNotify(int e, uint f, IntPtr a, IntPtr b);'
[Win32.Shell]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)

"Installed in $app"
