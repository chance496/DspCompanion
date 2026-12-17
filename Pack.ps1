param(
    [Parameter(Mandatory)][string]$Package,
    [string]$PluginPath,
    [int]$Seed = 20261212,
    [string]$ResultsDirectory = (Join-Path $PSScriptRoot 'Learning')
)

# Use the exact binary from the offline tests. Compiling again changes its hash.
$ErrorActionPreference = 'Stop'
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Package)
if ([IO.Path]::GetExtension($destination) -ne '.zip') { throw 'Expected a ZIP path' }
if (Test-Path -LiteralPath $destination) { throw "Archive already exists at $destination" }
. (Join-Path $PSScriptRoot 'Learning/ReleaseFiles.ps1')
$parts = Get-CompanionReleaseFiles $PluginPath
$draft = Join-Path (Split-Path -Parent $destination) ([guid]::NewGuid().ToString('N') + '.tmp')
$archive = [IO.Compression.ZipFile]::Open($draft, [IO.Compression.ZipArchiveMode]::Create)
try {
    try {
        foreach ($part in $parts.GetEnumerator()) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $part.Value, $part.Key)
        }
    } finally { $archive.Dispose() }
    $proof = @(& (Join-Path $PSScriptRoot 'Learning/CheckRelease.ps1') -Package $draft -CandidatePath $PluginPath -Seed $Seed -ResultsDirectory $ResultsDirectory)
    if ($proof.Count -ne 12) { throw 'Incomplete release verification' }
    [IO.File]::Move($draft, $destination)
} finally {
    if ([IO.File]::Exists($draft)) { [IO.File]::Delete($draft) }
}
Get-FileHash -LiteralPath $destination
