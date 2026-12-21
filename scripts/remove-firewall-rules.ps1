[CmdletBinding()]
param(
    [switch]$Force
)

# Strumento di recupero manuale. Rimuove ESCLUSIVAMENTE le regole del gruppo
# dedicato dell'applicazione, anche se l'interfaccia non e piu installata.
# Non richiede l'applicazione ma richiede privilegi amministratore.

$ErrorActionPreference = 'Stop'
$group = 'FolderWall'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error 'Servono privilegi amministratore. Avvia PowerShell come amministratore.'
    exit 1
}

$rules = @(Get-NetFirewallRule -Group $group -ErrorAction Stop)
if ($rules.Count -eq 0) {
    Write-Host "Nessuna regola trovata nel gruppo $group."
    exit 0
}

if (-not $Force) {
    Write-Host "Verranno rimosse $($rules.Count) regole del solo gruppo $group."
    $answer = Read-Host 'Continuare? Digitare SI per confermare'
    if ($answer -ne 'SI') {
        Write-Host 'Operazione annullata.'
        exit 0
    }
}

$removed = 0
$failed = 0
foreach ($rule in $rules) {
    try {
        if ([string]$rule.Group -ne $group) {
            throw 'La regola non appartiene al gruppo previsto.'
        }
        Remove-NetFirewallRule -Name $rule.Name -ErrorAction Stop
        $removed++
    }
    catch {
        $failed++
        Write-Warning "Rimozione non riuscita per $($rule.Name): $($_.Exception.Message)"
    }
}

$remaining = @(Get-NetFirewallRule -Group $group -ErrorAction SilentlyContinue)
Write-Host "Regole rimosse: $removed. Errori: $failed. Regole rimaste nel gruppo: $($remaining.Count)."
if ($remaining.Count -gt 0 -or $failed -gt 0) {
    exit 1
}
