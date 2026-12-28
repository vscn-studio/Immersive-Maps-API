[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$VintageStoryPath = '',
    [string]$ImmersiveMapsZip = '',
    [switch]$RunTests
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = (Resolve-Path -LiteralPath $PSScriptRoot).Path
if ([string]::IsNullOrWhiteSpace($VintageStoryPath)) {
    $VintageStoryPath = Join-Path $root '..\vs_client_linux-x64_1.22.7\vintagestory'
}
if ([string]::IsNullOrWhiteSpace($ImmersiveMapsZip)) {
    $ImmersiveMapsZip = Join-Path $HOME 'Downloads\immersivemaps_1.2.1.zip'
}

function Resolve-RequiredFile([string]$Path, [string]$Name) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "$Name not found: $Path" }
    return (Resolve-Path -LiteralPath $Path).Path
}

function Resolve-RequiredDirectory([string]$Path, [string]$Name) {
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { throw "$Name not found: $Path" }
    return (Resolve-Path -LiteralPath $Path).Path
}

function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

$VintageStoryPath = Resolve-RequiredDirectory $VintageStoryPath 'Vintage Story reference directory'
$ImmersiveMapsZip = Resolve-RequiredFile $ImmersiveMapsZip 'Immersive Maps 1.2.1 archive'
foreach ($required in @(
    (Join-Path $VintageStoryPath 'VintagestoryAPI.dll'),
    (Join-Path $VintageStoryPath 'VintagestoryLib.dll'),
    (Join-Path $VintageStoryPath 'Mods\VSEssentials.dll'),
    (Join-Path $VintageStoryPath 'Mods\VSSurvivalMod.dll'),
    (Join-Path $VintageStoryPath 'Lib\0Harmony.dll'),
    (Join-Path $VintageStoryPath 'Lib\protobuf-net.dll'),
    (Join-Path $VintageStoryPath 'Lib\Newtonsoft.Json.dll'),
    (Join-Path $VintageStoryPath 'Lib\cairo-sharp.dll'),
    (Join-Path $VintageStoryPath 'Lib\SkiaSharp.dll')
)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw "Required game reference is missing: $required" }
}

$metadata = Get-Content -LiteralPath (Join-Path $root 'modinfo.json') -Raw | ConvertFrom-Json
$project = [xml](Get-Content -LiteralPath (Join-Path $root 'ImmersiveMapsAPI.csproj') -Raw)
$projectVersion = $project.Project.PropertyGroup.Version
if ($metadata.modid -cne 'immersivemapsapi' -or $metadata.version -cne '1.0.0' -or $projectVersion -cne $metadata.version) {
    throw 'The package ID and project version must remain immersivemapsapi 1.0.0.'
}

$solution = Join-Path $root 'ImmersiveMapsAPI.slnx'
$testProject = Join-Path $root 'tests\Checks.csproj'
$properties = @("-p:VINTAGE_STORY=$VintageStoryPath", "-p:ImmersiveZip=$ImmersiveMapsZip")
Push-Location $root
try {
    Invoke-Dotnet (@('build', $solution, '--configuration', $Configuration, '--no-incremental', '--nologo') + $properties)
    if ($RunTests) {
        Invoke-Dotnet @('run', '--project', $testProject, '--configuration', $Configuration, '--no-build', '--no-restore')
    }
    Invoke-Dotnet (@('build', (Join-Path $root 'ImmersiveMapsAPI.csproj'), '--configuration', $Configuration,
        '-t:Package', '--nologo') + $properties)
} finally {
    Pop-Location
}

$archivePath = Join-Path $root "artifacts\$($metadata.modid)_$($metadata.version).zip"
$archivePath = Resolve-RequiredFile $archivePath 'Packaged mod'
$expectedEntries = @('ImmersiveMapsAPI.dll', 'modinfo.json', 'CHANGELOG.md')
$expectedEntries += @(Get-ChildItem -LiteralPath (Join-Path $root 'assets') -File -Recurse |
    ForEach-Object { [IO.Path]::GetRelativePath($root, $_.FullName).Replace('\', '/') })
$archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
} finally {
    $archive.Dispose()
}
$unexpected = @($entries | Where-Object { $_ -notin $expectedEntries })
$missing = @($expectedEntries | Where-Object { $_ -notin $entries })
$duplicates = @($entries | Group-Object | Where-Object Count -gt 1 | Select-Object -ExpandProperty Name)
if ($unexpected.Count -or $missing.Count -or $duplicates.Count) {
    throw "Package contents do not match the release allowlist. Unexpected: $($unexpected -join ', '); Missing: $($missing -join ', '); Duplicate: $($duplicates -join ', ')"
}

Write-Host "Built and verified $archivePath"
