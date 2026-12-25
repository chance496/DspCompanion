[CmdletBinding()]
param(
    [switch]$CompileOnly,
    [string]$GameRoot = $env:DSP_GAME_ROOT
)

# Compiling never writes into a game or a loader directory.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
if ([string]::IsNullOrWhiteSpace($GameRoot)) {
    $nearby = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
    if (Test-Path -LiteralPath (Join-Path $nearby 'DSPGAME_Data/Managed/Assembly-CSharp.dll') -PathType Leaf) {
        $GameRoot = $nearby
    } else {
        throw 'Use -GameRoot or set DSP_GAME_ROOT to a Dyson Sphere Program folder containing the game and BepInEx.'
    }
}
$game = (Resolve-Path -LiteralPath $GameRoot).Path
$managed = Join-Path $game 'DSPGAME_Data/Managed'
$loader = Join-Path $game 'BepInEx/core'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The Windows .NET Framework 4.x 64-bit C# compiler is required.'
}
$gameReferences = @(
    'mscorlib.dll', 'netstandard.dll', 'System.dll', 'System.Core.dll', 'Assembly-CSharp.dll', 'UnityEngine.dll',
    'UnityEngine.CoreModule.dll', 'UnityEngine.IMGUIModule.dll', 'UnityEngine.InputLegacyModule.dll',
    'UnityEngine.PhysicsModule.dll', 'UnityEngine.TextRenderingModule.dll', 'UnityEngine.ParticleSystemModule.dll',
    'Newtonsoft.Json.dll', 'UnityEngine.ScreenCaptureModule.dll', 'UnityEngine.ImageConversionModule.dll'
)
$loaderReferences = @('BepInEx.dll', '0Harmony.dll')
$files = @($gameReferences | ForEach-Object { Join-Path $managed $_ })
$files += @($loaderReferences | ForEach-Object { Join-Path $loader $_ })
$references = foreach ($file in $files) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing reference $file" }
    '/reference:' + $file
}
$sourceRoot = Join-Path $PSScriptRoot 'src'
$names = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Sources.txt') -Encoding ASCII)
if (!$names.Count -or ($names | Sort-Object -Unique).Count -ne $names.Count) { throw 'Invalid source list.' }
$sources = foreach ($name in $names) {
    if ($name -cnotmatch '^[A-Za-z0-9_]+\.cs$') { throw "Invalid source name $name" }
    $path = Join-Path $sourceRoot $name
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing source $name" }
    $path
}
$notice = Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICE.txt'
if (!(Test-Path -LiteralPath $notice -PathType Leaf)) { throw 'Missing third-party notice.' }
$bin = Join-Path $PSScriptRoot 'bin'
[void][IO.Directory]::CreateDirectory($bin)
$output = Join-Path $bin 'DspCompanion.dll'
& $compiler /nologo /nostdlib+ /noconfig /target:library /optimize+ /codepage:65001 "/out:$output" $references /define:COMPANION_ONLY $sources | Out-Host
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $output -PathType Leaf)) { throw 'DspCompanion compilation failed.' }
Copy-Item -LiteralPath $notice -Destination $bin -Force
Write-Output $output