param([Parameter(Mandatory=$true)][string]$Build,[ValidateSet('release','baseline')][string]$Package='release')
$ErrorActionPreference = 'Stop'
$folder = (Resolve-Path -LiteralPath $Build).Path
$area = Join-Path $folder $Package
$qa = Join-Path $folder ('qa\position-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($qa)
$test = Join-Path $area 'WindowPositionTest.exe'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = 'System.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll' |
    ForEach-Object { '/reference:' + (Join-Path $framework $_) }
& (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /codepage:65001 @refs "/out:$test" (Join-Path $PSScriptRoot 'WindowPosition.cs')
if ($LASTEXITCODE) {throw 'Position QA build failed'}
foreach ($phase in 'first','restart') {
    $output = Join-Path $qa ($phase + '.log')
    $params = @('"' + $qa + '"')
    if ($phase -eq 'restart') {$params += 'restart'}
    $proc = Start-Process -FilePath $test -WorkingDirectory $area -PassThru -WindowStyle Hidden -ArgumentList $params -RedirectStandardOutput $output
    [void]$proc.Handle
    if (!$proc.WaitForExit(30000)) {throw 'Window position test timeout'}
    $proc.WaitForExit()
    Get-Content -LiteralPath $output -Tail 3
    if ($proc.ExitCode -ne 0) {throw "Window position test failed in $phase (exit $($proc.ExitCode))"}
}
Write-Output 'PASS window position, size and maximize state'
