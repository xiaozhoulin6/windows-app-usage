param([string]$SdkPackage, [switch]$Verification, [switch]$Test, [string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$outputRoot = Join-Path $PSScriptRoot '..\.preview-output\mixed-build'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'The x64 .NET Framework C# compiler was not found.' }
if ($Test) {
    $testDirectory = Join-Path $outputRoot ('test-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force $testDirectory | Out-Null
    $testExecutable = Join-Path $testDirectory 'PreviewReportTests.exe'
    $testSources = 'UsageLog.cs', 'Ranking.cs', 'SiteLog.cs', 'preview\PreviewReport.cs', 'preview\PreviewReportTests.cs' |
        ForEach-Object { Join-Path $PSScriptRoot $_ }
    & $compiler /nologo /target:exe /codepage:65001 "/out:$testExecutable" /reference:System.Web.Extensions.dll @testSources
    if ($LASTEXITCODE -ne 0) { throw "Preview report test build failed with exit code $LASTEXITCODE." }
    & $testExecutable $testDirectory
    if ($LASTEXITCODE -ne 0) { throw "Preview report tests failed. Test fixture: $testDirectory" }
    return
}
$output = if ($OutputDirectory) {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
} else {
    Join-Path $outputRoot $(if ($Verification) { 'verification' } else { 'bin' })
}
$output = [IO.Path]::GetFullPath($output).TrimEnd('\')
if ($output -eq (Split-Path $PSScriptRoot -Parent) -or $output -eq $PSScriptRoot) {
    throw 'Choose an isolated output directory for the viewer.'
}
New-Item -ItemType Directory -Force $output | Out-Null
. (Join-Path $PSScriptRoot 'build-webview.ps1')
Install-WebView2Dependencies -Output $output -SdkPackage $SdkPackage -Platform x64 -Control WinForms

$references = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll' |
    ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$webviewReferences = 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll' |
    ForEach-Object { '/reference:' + (Join-Path $output $_) }
$sources = 'UsageLog.cs', 'Ranking.cs', 'SiteLog.cs', 'preview\PreviewHost.cs', 'preview\PreviewReport.cs' |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$executable = Join-Path $output 'AppUsagePreview.exe'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$executable" @references @webviewReferences @sources
if ($LASTEXITCODE -ne 0) { throw "Preview build failed with exit code $LASTEXITCODE." }

Copy-WebDashboardAssets (Join-Path $output 'site')
Write-Output $executable


