param([switch]$CompileOnly)

$ErrorActionPreference = 'Stop'
# Compile the shared C# sources directly into this DLL. No player plugin is loaded.
& (Join-Path $PSScriptRoot '../DspLayoutPlanner/Build.ps1') -CompanionOnly -CompileOnly:$CompileOnly
