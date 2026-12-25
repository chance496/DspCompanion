[CmdletBinding()]
param(
    [string]$Dll,
    [string]$OutDir
)

# Packs the built mod as a ZIP that is merged into the game folder.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
Add-Type -AssemblyName System.IO.Compression
if (!$Dll) { $Dll = Join-Path $PSScriptRoot 'bin/DspCompanion.dll' }
if (!$OutDir) { $OutDir = Join-Path $PSScriptRoot 'bin' }
if (!(Test-Path -LiteralPath $Dll -PathType Leaf)) { throw 'Build the mod first with Build.ps1, or name a DLL with -Dll.' }
$plugin = Join-Path $PSScriptRoot 'src/CompanionPlugin.cs'
$found = [regex]::Match([IO.File]::ReadAllText($plugin), '\[BepInPlugin\([^,\r\n]+,\s*"[^"]+",\s*"([0-9.]+)"\)\]')
if (!$found.Success) { throw 'No version in CompanionPlugin.cs.' }
$version = $found.Groups[1].Value
$folder = 'BepInEx/plugins/DspCompanion/'
$files = @(
    @(($folder + 'DspCompanion.dll'), (Resolve-Path -LiteralPath $Dll).Path),
    @(($folder + 'THIRD-PARTY-NOTICE.txt'), (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICE.txt')),
    @(($folder + 'LICENSE.txt'), (Join-Path $PSScriptRoot 'LICENSE')),
    @('INSTALL.txt', (Join-Path $PSScriptRoot 'docs/INSTALL.txt'))
)
[void][IO.Directory]::CreateDirectory($OutDir)
$zip = Join-Path (Resolve-Path -LiteralPath $OutDir).Path "DSPCompanion-$version.zip"
$stream = [IO.File]::Create($zip)
try {
    $archive = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files) {
            $entry = $archive.CreateEntry($file[0], [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [IO.File]::GetLastWriteTime($file[1])
            $target = $entry.Open()
            try { $bytes = [IO.File]::ReadAllBytes($file[1]); $target.Write($bytes, 0, $bytes.Length) } finally { $target.Dispose() }
        }
    } finally { $archive.Dispose() }
} finally { $stream.Dispose() }
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($zip + '.sha256', "$hash  DSPCompanion-$version.zip`n", (New-Object Text.ASCIIEncoding))
Write-Output $zip
Write-Output $hash