[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$DotnetPath = '',
    [string]$NuGetSource = '',
    [switch]$SkipTests,
    [switch]$SkipPortable
)

$ErrorActionPreference = 'Stop'
$scriptRoot = $PSScriptRoot
$projectRoot = Split-Path -Parent $scriptRoot

if ([string]::IsNullOrWhiteSpace($DotnetPath)) {
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -eq $command) {
        throw 'SDK .NET non trovato. Installare .NET 8 SDK (>= 8.0.4xx) e riprovare.'
    }
    $DotnetPath = $command.Source
}

$versionText = & $DotnetPath --version
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($versionText)) {
    throw 'Impossibile eseguire dotnet --version.'
}
$major = [int]($versionText.Trim().Split('.')[0])
if ($major -lt 8) {
    throw "Serve .NET SDK 8 o successivo. Trovato: $versionText"
}
Write-Host "SDK .NET: $versionText" -ForegroundColor Cyan

$appProject = Join-Path $projectRoot 'src\FolderWall.App\FolderWall.App.csproj'
$testsProject = Join-Path $projectRoot 'tests\FolderWall.Tests\FolderWall.Tests.csproj'

Push-Location $projectRoot
try {
    $buildArgs = @('build', $appProject, '-c', $Configuration, '--nologo', '-v', 'minimal')
    if (-not [string]::IsNullOrWhiteSpace($NuGetSource)) {
        $buildArgs += @('--source', $NuGetSource)
    }
    Write-Host 'Compilazione applicazione WPF e libreria Core...' -ForegroundColor Cyan
    & $DotnetPath @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Compilazione non riuscita (codice $LASTEXITCODE)."
    }

    if (-not $SkipTests) {
        $testBuildArgs = @('build', $testsProject, '-c', $Configuration, '--nologo', '-v', 'minimal')
        if (-not [string]::IsNullOrWhiteSpace($NuGetSource)) {
            $testBuildArgs += @('--source', $NuGetSource)
        }
        Write-Host 'Compilazione test...' -ForegroundColor Cyan
        & $DotnetPath @testBuildArgs
        if ($LASTEXITCODE -ne 0) {
            throw "Compilazione dei test non riuscita (codice $LASTEXITCODE)."
        }

        $testDll = Join-Path $projectRoot "tests\FolderWall.Tests\bin\$Configuration\net8.0\FolderWall.Tests.dll"
        if (-not (Test-Path -LiteralPath $testDll)) {
            throw "Test compilati non trovati: $testDll"
        }
        Write-Host 'Esecuzione test unitari...' -ForegroundColor Cyan
        & $DotnetPath $testDll
        if ($LASTEXITCODE -ne 0) {
            throw "Test unitari falliti (codice $LASTEXITCODE)."
        }
    }

    if (-not $SkipPortable) {
        $portableScript = Join-Path $scriptRoot 'make-portable.ps1'
        & $portableScript -Configuration $Configuration -DotnetPath $DotnetPath -NuGetSource $NuGetSource
        if ($LASTEXITCODE -ne 0) {
            throw "Creazione del pacchetto portable non riuscita (codice $LASTEXITCODE)."
        }
    }
}
finally {
    Pop-Location
}

Write-Host 'BUILD COMPLETATA.' -ForegroundColor Green
