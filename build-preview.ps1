param([string]$SdkPackage, [switch]$Verification, [switch]$Test, [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'src\build-preview.ps1') @PSBoundParameters
