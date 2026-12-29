function Install-WebView2Dependencies(
    [string]$Output,
    [string]$SdkPackage,
    [ValidateSet('x86', 'x64')][string]$Platform,
    [ValidateSet('Wpf', 'WinForms')][string]$Control
) {
    $cache = Join-Path $PSScriptRoot '..\.preview-output'
    New-Item -ItemType Directory -Force $cache | Out-Null
    $version = '1.0.2903.40'
    $expectedHash = 'EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74'
    $archive = Join-Path $cache 'webview2.zip'
    if ($SdkPackage) {
        $archive = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SdkPackage)
    } elseif (-not (Test-Path -LiteralPath $archive)) {
        $url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg"
        $download = "$archive.download"
        & curl.exe -fsSL --max-time 120 $url -o $download
        if ($LASTEXITCODE -ne 0) { throw "WebView2 SDK download failed. Supply the pinned NuGet file with -SdkPackage." }
        Move-Item -LiteralPath $download -Destination $archive -Force
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $expectedHash) {
        throw "Unexpected WebView2 SDK checksum. Supply the official Microsoft.Web.WebView2 $version package with -SdkPackage."
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $package = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($path in @(
            'lib/net462/Microsoft.Web.WebView2.Core.dll',
            "lib/net462/Microsoft.Web.WebView2.$Control.dll",
            "runtimes/win-$Platform/native/WebView2Loader.dll"
        )) {
            $destination = Join-Path $Output ([IO.Path]::GetFileName($path))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($package.GetEntry($path), $destination, $true)
        }
    } finally {
        $package.Dispose()
    }
}

function Copy-WebDashboardAssets([string]$Destination) {
    New-Item -ItemType Directory -Force $Destination | Out-Null
    foreach ($name in 'index.html', 'report.css', 'report.js') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "preview\$name") -Destination $Destination -Force
    }
}
