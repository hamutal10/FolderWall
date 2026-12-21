[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [ValidateSet('win-x64', 'win-x86', 'win-arm64')]
    [string]$Runtime = 'win-x64',

    [string]$DotnetPath = '',
    [string]$NuGetSource = '',
    [string]$OutputRoot = '',
    [switch]$NoZip
)

$ErrorActionPreference = 'Stop'
$scriptRoot = $PSScriptRoot
$projectRoot = Split-Path -Parent $scriptRoot
$appProject = Join-Path $projectRoot 'src\FolderWall.App\FolderWall.App.csproj'
$packagingDir = Join-Path $projectRoot 'packaging'

if ([string]::IsNullOrWhiteSpace($DotnetPath)) {
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -eq $command) {
        throw 'SDK .NET non trovato. Installare .NET 8 SDK oppure passare -DotnetPath.'
    }
    $DotnetPath = $command.Source
}
if (-not (Test-Path -LiteralPath $DotnetPath)) {
    throw "dotnet non trovato: $DotnetPath"
}
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $projectRoot 'dist'
}
$OutputRoot = [System.IO.Path]::GetFullPath($OutputRoot)
$portableDir = Join-Path $OutputRoot 'portable\FolderWall'

$version = ([xml](Get-Content -LiteralPath $appProject -Raw)).Project.PropertyGroup.Version | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($version)) {
    $version = '1.0.0'
}

if (Test-Path -LiteralPath $portableDir) {
    # Pulizia della sola cartella di staging nota, per evitare di includere dati/log di test nello ZIP.
    Remove-Item -LiteralPath $portableDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $portableDir | Out-Null

$publishArgs = @(
    'publish', $appProject,
    '-c', $Configuration,
    '-r', $Runtime,
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-o', $portableDir,
    '--nologo',
    '-v', 'minimal'
)
if (-not [string]::IsNullOrWhiteSpace($NuGetSource)) {
    $publishArgs += @('--source', $NuGetSource)
}

Write-Host 'Pubblicazione self-contained single-file...' -ForegroundColor Cyan
& $DotnetPath @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish non riuscito (codice $LASTEXITCODE)."
}

Copy-Item -LiteralPath (Join-Path $packagingDir 'portable.flag') -Destination (Join-Path $portableDir 'portable.flag') -Force
Copy-Item -LiteralPath (Join-Path $packagingDir 'README-PORTABLE.txt') -Destination (Join-Path $portableDir 'README-PORTABLE.txt') -Force

Copy-Item -LiteralPath (Join-Path $projectRoot "LICENSE") -Destination $portableDir -Force
$exePath = Join-Path $portableDir 'FolderWall.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    throw 'Pubblicazione terminata ma eseguibile non trovato.'
}
$exe = Get-Item -LiteralPath $exePath
$sha = Get-FileHash -LiteralPath $exePath -Algorithm SHA256
Set-Content -LiteralPath (Join-Path $portableDir 'SHA256SUMS.txt') -Value "$($sha.Hash.ToLowerInvariant())  FolderWall.exe" -Encoding ASCII
Write-Host ("Eseguibile: {0} ({1:N1} MB)" -f $exe.FullName, ($exe.Length / 1MB)) -ForegroundColor Green
Write-Host ("SHA-256: {0}" -f $sha.Hash.ToLowerInvariant())

if (-not $NoZip) {
    $zipPath = Join-Path $OutputRoot ("FolderWall-{0}-portable-{1}.zip" -f $version, $Runtime)
    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }
    Compress-Archive -LiteralPath @(
        $exePath,
        (Join-Path $portableDir "LICENSE"),
        (Join-Path $portableDir 'portable.flag'),
        (Join-Path $portableDir 'README-PORTABLE.txt'),
        (Join-Path $portableDir 'SHA256SUMS.txt')
    ) -DestinationPath $zipPath -CompressionLevel Optimal
    Write-Host ("Pacchetto portable: {0}" -f $zipPath) -ForegroundColor Green
}
