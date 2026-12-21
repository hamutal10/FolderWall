[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$DotnetPath = ''
)

# I test di integrazione creano regole firewall REALI in un gruppo temporaneo
# isolato, verificano il ciclo di vita e le rimuovono. NON toccano il gruppo
# FolderWall usato dall'applicazione.
# Devono essere eseguiti da una console con privilegi amministratore.

$ErrorActionPreference = 'Stop'
$scriptRoot = $PSScriptRoot
$projectRoot = Split-Path -Parent $scriptRoot

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error 'I test di integrazione richiedono privilegi amministratore. Avvia PowerShell come amministratore.'
    exit 1
}

if ([string]::IsNullOrWhiteSpace($DotnetPath)) {
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -eq $command) {
        throw 'SDK .NET non trovato. Passare -DotnetPath.'
    }
    $DotnetPath = $command.Source
}

$testProject = Join-Path $projectRoot 'tests\FolderWall.Tests\FolderWall.Tests.csproj'
& $DotnetPath build $testProject -c $Configuration --nologo -v minimal
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
$testDll = Join-Path $projectRoot "tests\FolderWall.Tests\bin\$Configuration\net8.0\FolderWall.Tests.dll"
& $DotnetPath $testDll --integration
exit $LASTEXITCODE
