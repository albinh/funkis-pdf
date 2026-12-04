# Removes what dev-install.ps1 installed (files, Start menu entry, registry keys). Leaves backups and screenshots.
$ErrorActionPreference = 'Stop'
$AppName = 'Funkis PDF'
$app = Join-Path $env:LOCALAPPDATA "Programs\$AppName"
$exe = Join-Path $app 'FunkisPDF.exe'
if (Get-Process FunkisPDF -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
    throw "$AppName is running – close it and run this again."
}
foreach ($k in 'Classes\FunkisPDF.pdf', 'Classes\Applications\FunkisPDF.exe', 'FunkisPDF',
              'Microsoft\Windows\CurrentVersion\Uninstall\{6F1C2A0E-4B7D-4E59-9C3A-2D8B5E7F1A44}_is1') {
    Remove-Item "HKCU:\Software\$k" -Recurse -Force -ErrorAction SilentlyContinue
}
Remove-ItemProperty 'HKCU:\Software\Classes\.pdf\OpenWithProgids' -Name 'FunkisPDF.pdf' -ErrorAction SilentlyContinue
Remove-ItemProperty 'HKCU:\Software\RegisteredApplications' -Name 'FunkisPDF' -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) "$AppName.lnk") -ErrorAction SilentlyContinue
Remove-Item $app -Recurse -Force -ErrorAction SilentlyContinue
Add-Type -Namespace Win32 -Name Shell -MemberDefinition '[DllImport("shell32.dll")] public static extern void SHChangeNotify(int e, uint f, IntPtr a, IntPtr b);'
[Win32.Shell]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
"Removed $AppName."
