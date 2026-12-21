[CmdletBinding()]
param(
    [string]$InstallDirectory = '',
    [switch]$RemoveUserData,
    [switch]$RemoveScheduledTask
)

# Disinstallazione (da amministratore). Non rimuove automaticamente le regole firewall:
# per sicurezza le regole restano finche non si usa DISATTIVA BLOCCO INTERNET
# nell'applicazione (o si rimuovono esplicitamente le regole del gruppo).

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($InstallDirectory)) {
    $InstallDirectory = Join-Path $env:ProgramFiles 'FolderWall'
}
$InstallDirectory = [System.IO.Path]::GetFullPath($InstallDirectory)
$installedExe = Join-Path $InstallDirectory 'FolderWall.exe'

$running = Get-Process -Name 'FolderWall' -ErrorAction SilentlyContinue
if ($null -ne $running) {
    throw 'FolderWall e in esecuzione. Scegliere Esci dall''icona nella tray e riprovare.'
}

$shell = New-Object -ComObject WScript.Shell
$shortcutPaths = @(
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'FolderWall.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'FolderWall.lnk')
)
foreach ($link in $shortcutPaths) {
    if (Test-Path -LiteralPath $link) {
        Remove-Item -LiteralPath $link -Force
        Write-Host "Rimosso collegamento: $link"
    }
}

if (Test-Path -LiteralPath $InstallDirectory) {
    if (-not (Test-Path -LiteralPath $installedExe)) {
        throw "La cartella non contiene FolderWall.exe; rimozione annullata per sicurezza: $InstallDirectory"
    }
    Remove-Item -LiteralPath $InstallDirectory -Recurse -Force
    Write-Host "Rimossa cartella di installazione: $InstallDirectory"
}

if ($RemoveUserData) {
    $data = Join-Path $env:LOCALAPPDATA 'FolderWall'
    if (Test-Path -LiteralPath $data) {
        Remove-Item -LiteralPath $data -Recurse -Force
        Write-Host "Rimossi dati utente e log: $data"
    }
}

if ($RemoveScheduledTask) {
    try {
        $task = Get-ScheduledTask -TaskName 'FolderWall-AutoStart' -ErrorAction SilentlyContinue
        if ($null -ne $task) {
            Unregister-ScheduledTask -TaskName 'FolderWall-AutoStart' -Confirm:$false
            Write-Host 'Rimosso il task di avvio automatico.'
        }
    }
    catch {
        Write-Warning "Impossibile rimuovere il task di avvio automatico (probabilmente servono privilegi amministratore): $($_.Exception.Message)"
    }
}

Write-Host ''
Write-Host 'Disinstallazione completata.' -ForegroundColor Green
Write-Host 'Le regole firewall del gruppo FolderWall restano attive se non sono state rimosse prima con DISATTIVA BLOCCO INTERNET.'
Write-Host 'Per rimuoverle, avviare l''app come amministratore prima della disinstallazione oppure usare lo script PowerShell di rimozione fornito.'
