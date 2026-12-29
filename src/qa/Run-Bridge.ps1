param([Parameter(Mandatory=$true)][string]$Build)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$stamp = [Guid]::NewGuid().ToString('N')
$qa = Join-Path (Resolve-Path -LiteralPath $Build).Path ('qa\bridge-' + $stamp)
$release = Join-Path $qa 'release'
New-Item -ItemType Directory -Path $release | Out-Null
$bridge = Join-Path $qa 'ChromeBridge.cs'
$original = Get-Content -Encoding UTF8 -Raw -LiteralPath (Join-Path $root 'ChromeBridge.cs')
$isolated = $original.Replace('AppUsage.Chrome.v1.', "AppUsage.Test.$stamp.")
if ($original -eq $isolated -or !$isolated.Contains("AppUsage.Test.$stamp.")) {throw 'Could not isolate bridge.'}
Set-Content -Encoding UTF8 -LiteralPath $bridge -Value $isolated
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source = 'ChromeLink.cs', 'Ranking.cs', 'SiteLog.cs', 'UsageLog.cs' | ForEach-Object {Join-Path $root $_}
& $compiler /nologo /target:exe /platform:x64 /codepage:65001 /define:NATIVE_HOST "/out:$release\ChromeBridge.exe" $bridge
if ($LASTEXITCODE) {throw 'Bridge build failed'}
& $compiler /nologo /target:exe /platform:x64 /codepage:65001 /reference:System.Web.Extensions.dll "/out:$qa\BridgeTests.exe" $bridge @source (Join-Path $PSScriptRoot 'BridgeTests.cs')
if ($LASTEXITCODE) {throw 'Test compilation failed'}
Push-Location -LiteralPath $qa
try {
    & (Join-Path $qa 'BridgeTests.exe')
    if ($LASTEXITCODE) {throw 'Bridge checks failed'}
} finally {Pop-Location}
