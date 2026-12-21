[CmdletBinding()]
param(
    [string]$SourceDirectory = '',
    [string]$InstallDirectory = '',
    [switch]$DesktopShortcut,
    [switch]$NoStartMenuShortcut,
    [switch]$NoLaunch
)

# Installazione in Program Files (richiede privilegi amministratore): l'exe che parte elevato
# non deve essere sostituibile da processi senza privilegi.
# L'applicazione chiedera l'elevazione UAC solo quando si modificano le regole firewall.
# Non copia portable.flag: impostazioni e log restano in %LOCALAPPDATA%\FolderWall.

$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Eseguire install.ps1 da un PowerShell avviato come amministratore.'
}
$scriptRoot = $PSScriptRoot
$projectRoot = Split-Path -Parent $scriptRoot

if ([string]::IsNullOrWhiteSpace($SourceDirectory)) {
    $SourceDirectory = Join-Path $projectRoot 'dist\portable\FolderWall'
}
if ([string]::IsNullOrWhiteSpace($InstallDirectory)) {
    $InstallDirectory = Join-Path $env:ProgramFiles 'FolderWall'
}
$SourceDirectory = [System.IO.Path]::GetFullPath($SourceDirectory)
$InstallDirectory = [System.IO.Path]::GetFullPath($InstallDirectory)
$sourceExe = Join-Path $SourceDirectory 'FolderWall.exe'
if (-not (Test-Path -LiteralPath $sourceExe)) {
    throw "Eseguibile pubblicato non trovato: $sourceExe. Eseguire prima scripts\build.ps1."
}

$running = Get-Process -Name 'FolderWall' -ErrorAction SilentlyContinue
if ($null -ne $running) {
    throw 'FolderWall e in esecuzione. Chiuderlo dall''icona nella tray (Esci) e riprovare.'
}

New-Item -ItemType Directory -Force -Path $InstallDirectory | Out-Null
$targetExe = Join-Path $InstallDirectory 'FolderWall.exe'
Copy-Item -LiteralPath $sourceExe -Destination $targetExe -Force
foreach ($name in @('README-PORTABLE.txt', 'SHA256SUMS.txt')) {
    $sourceFile = Join-Path $SourceDirectory $name
    if (Test-Path -LiteralPath $sourceFile) {
        Copy-Item -LiteralPath $sourceFile -Destination (Join-Path $InstallDirectory $name) -Force
    }
}
$uninstallSource = Join-Path $scriptRoot 'uninstall.ps1'
if (Test-Path -LiteralPath $uninstallSource) {
    Copy-Item -LiteralPath $uninstallSource -Destination (Join-Path $InstallDirectory 'uninstall.ps1') -Force
}

# Se si sta aggiornando una vecchia copia portable, rimuove il flag per usare i dati utente standard.
$oldPortableFlag = Join-Path $InstallDirectory 'portable.flag'
if (Test-Path -LiteralPath $oldPortableFlag) {
    Remove-Item -LiteralPath $oldPortableFlag -Force
}

$shell = New-Object -ComObject WScript.Shell
$shortcuts = New-Object System.Collections.Generic.List[string]

if (-not $NoStartMenuShortcut) {
    $programs = [Environment]::GetFolderPath('Programs')
    $linkPath = Join-Path $programs 'FolderWall.lnk'
    $shortcut = $shell.CreateShortcut($linkPath)
    $shortcut.TargetPath = $targetExe
    $shortcut.WorkingDirectory = $InstallDirectory
    $shortcut.Description = 'FolderWall'
    $shortcut.IconLocation = "$targetExe,0"
    $shortcut.Save()
    $shortcuts.Add($linkPath)
}

if ($DesktopShortcut) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    $linkPath = Join-Path $desktop 'FolderWall.lnk'
    $shortcut = $shell.CreateShortcut($linkPath)
    $shortcut.TargetPath = $targetExe
    $shortcut.WorkingDirectory = $InstallDirectory
    $shortcut.Description = 'FolderWall'
    $shortcut.IconLocation = "$targetExe,0"
    $shortcut.Save()
    $shortcuts.Add($linkPath)
}

Write-Host "Installato in: $InstallDirectory" -ForegroundColor Green
foreach ($shortcut in $shortcuts) {
    Write-Host "Collegamento: $shortcut"
}
Write-Host 'Per disinstallare: eseguire uninstall.ps1 dalla cartella di installazione (o scripts\uninstall.ps1).'
Write-Host 'Eventuali regole firewall attive restano nel sistema: disattivare il blocco prima della disinstallazione.'

if (-not $NoLaunch) {
    Start-Process -FilePath 'explorer.exe' -ArgumentList "`"$targetExe`"" | Out-Null
}
