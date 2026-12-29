$exitCode = 1
$logPath = $null
try {
    $logPath = Join-Path ([IO.Path]::GetTempPath()) ('app-usage-test-' + [Guid]::NewGuid().ToString('N') + '.log')
    $powershell = (Get-Command powershell.exe -CommandType Application -ErrorAction Stop).Source
    $buildScript = Join-Path $PSScriptRoot 'build.ps1'

    # Windows PowerShell 5.1 can represent native stderr as error records.
    $ErrorActionPreference = 'Continue'
    & $powershell -NoProfile -ExecutionPolicy Bypass -File $buildScript -Test 2>&1 |
        ForEach-Object { $_.ToString() } |
        Out-File -LiteralPath $logPath -Encoding utf8 -ErrorAction Stop
    $exitCode = $LASTEXITCODE
} catch {
    Write-Output ('FAIL (exit 1): ' + $_.Exception.Message)
    if ($logPath -and (Test-Path -LiteralPath $logPath)) {
        Write-Output "Log: $logPath"
    }
    exit 1
}

if ($exitCode -eq 0) {
    Write-Output 'PASS (exit 0)'
} else {
    Write-Output "FAIL (exit $exitCode)"
}
Write-Output "Log: $logPath"

if ($exitCode -ne 0) {
    $lines = Get-Content -LiteralPath $logPath
    $specific = $lines -match '\berror [A-Z]+\d+\b|\b\w+Exception:|\bfatal\b'
    $location = $lines -match '^\s*at\s|^At\s.+:\d+|^\s*\+\s+FullyQualifiedErrorId'
    $failure = $lines -match '\b(?:error|failed|failure|cannot|could not|not found)\b'
    @($specific; $failure; $location; $lines) |
        Where-Object { $_.Trim() -and $_ -notmatch '^\s*\+\s*(?:~+|CategoryInfo\b)' } |
        ForEach-Object { $_.Trim() } |
        Select-Object -Unique |
        Select-Object -First 4 |
        ForEach-Object {
            if ($_.Length -gt 240) { $_.Substring(0, 237) + '...' } else { $_ }
        }
}
exit $exitCode
