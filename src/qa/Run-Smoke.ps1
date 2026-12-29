param([Parameter(Mandatory=$true)][string]$Build)
$ErrorActionPreference='Stop'
$folder=(Resolve-Path -LiteralPath $Build).Path
$qa=Join-Path $folder 'qa'
$release=Join-Path $folder 'release'
$viewer=Join-Path $folder 'viewer'
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$baseRefs= 'System.dll','System.Core.dll','System.Xaml.dll','System.Windows.Forms.dll','System.Drawing.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll' | ForEach-Object {'/reference:'+(Join-Path $framework $_)}
$smoke=Join-Path $release 'SmokeQA.exe'
$preview=Join-Path $viewer 'PreviewSmokeQA.exe'
if (!(Test-Path -LiteralPath (Join-Path $release '软件使用情况.exe')) -or !(Test-Path -LiteralPath (Join-Path $viewer 'AppUsagePreview.exe'))) {throw 'Expected isolated release and viewer outputs.'}
New-Item -ItemType Directory -Force -Path $qa | Out-Null
foreach ($item in @(@($smoke,'Smoke.cs','Wpf'),@($preview,'PreviewSmoke.cs','WinForms'))) {
    $dir=Split-Path -Parent $item[0]
    $refs=@($baseRefs)+"/reference:$dir\Microsoft.Web.WebView2.Core.dll"+"/reference:$dir\Microsoft.Web.WebView2.$($item[2]).dll"
    & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 @refs "/out:$($item[0])" (Join-Path $PSScriptRoot $item[1])
    if ($LASTEXITCODE) { throw 'Smoke compilation failed' }
}
function Invoke-SmokeWindow([string]$Exe,[string]$Log,[string]$Arg='') {
    $options=@{FilePath=$Exe;WorkingDirectory=$folder;WindowStyle='Hidden';PassThru=$true}
    if ($Arg) { $options.ArgumentList=@('"'+$Arg+'"') }
    $proc=Start-Process @options
    if (!$proc.WaitForExit(120000)) {throw "Smoke timed out PID $($proc.Id)"}
    $path=Join-Path $qa $Log
    if ($proc.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $path) { Get-Content -Encoding UTF8 -LiteralPath $path -Tail 8 }
        throw "Smoke failed $($proc.ExitCode)"
    }
    $lines=Get-Content -Encoding UTF8 -LiteralPath $path
    Write-Output "$Log PASS ($(@($lines -match '^PASS ').Count) checks)"
}
Invoke-SmokeWindow $smoke 'smoke.log'
$tag=(Get-Content -Encoding UTF8 -LiteralPath (Join-Path $qa 'smoke.log') -First 1) -replace '^QA ',''
if ($tag -notmatch '^test-[0-9a-f]{32}$') {throw 'Invalid sample directory'}
$sample=Join-Path $qa $tag
function Get-FixtureHashes {
    @(Get-ChildItem -LiteralPath $sample -File | Where-Object {$_.Extension -in @('.tsv','.json','.pair','.bak')} | Get-FileHash | ForEach-Object {$_.Hash}) -join '|'
}
$before=Get-FixtureHashes
Invoke-SmokeWindow $preview 'viewer.log' $sample
if ($before -ne (Get-FixtureHashes)) {throw 'Preview modified sample data'}
Write-Output 'PASS viewer is read-only'
