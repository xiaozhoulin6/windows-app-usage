param([string]$OutputPath, [switch]$Test, [string]$SdkPackage)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'src\build.ps1') @PSBoundParameters
