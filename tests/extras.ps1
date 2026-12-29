# Run with -Decode for an independent QR round-trip, -Online for a live GitHub API check.
param([switch]$Decode, [switch]$Online)
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    & .\deps\qr.ps1
    $out = Join-Path $PWD 'build\extras-test'
    [void][IO.Directory]::CreateDirectory($out)
    $fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
    $compiler = @(
        '/nologo', '/codepage:65001', '/optimize+', '/target:exe', "/out:$out\ExtrasTest.exe",
        '/r:System.Xaml.dll', "/r:$fx\WPF\WindowsBase.dll", "/r:$fx\WPF\PresentationCore.dll",
        '/r:System.Net.Http.dll', '/r:System.Runtime.Serialization.dll',
        '/resource:build\deps\QRCoder.dll,QRCoder.dll',
        '/resource:deps\QRCoder.LICENSE.txt,QRCoder.LICENSE.txt'
    )
    if ($Decode) {
        # Test dependency only. Not referenced by, or bundled with, LanRelay.
        $package = Join-Path $PWD 'build\deps\zxing.net.0.16.11.nupkg'
        $hash = '7d39234d668e558b3d374d18116ed57021d7c0df482801f1e1db4f1db9314ec3'
        if (!(Test-Path -LiteralPath $package) -or (Get-FileHash -LiteralPath $package).Hash -ne $hash) {
            $tls = [Net.ServicePointManager]::SecurityProtocol
            try {
                [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
                Invoke-WebRequest -UseBasicParsing -TimeoutSec 90 -OutFile $package -Uri 'https://api.nuget.org/v3-flatcontainer/zxing.net/0.16.11/zxing.net.0.16.11.nupkg'
            } finally {
                [Net.ServicePointManager]::SecurityProtocol = $tls
            }
            if ((Get-FileHash -LiteralPath $package).Hash -ne $hash) { throw 'Unexpected ZXing.Net package checksum.' }
        }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($package)
        try {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('lib/net48/zxing.dll'), "$out\zxing.dll", $true)
        } finally {
            $zip.Dispose()
        }
        $compiler += @('/define:DECODE', '/r:System.Drawing.dll', "/r:$out\zxing.dll")
    }
    & "$fx\csc.exe" @compiler src\Extras.cs tests\ExtrasTest.cs
    if ($LASTEXITCODE -ne 0) { throw 'Extras test compilation failed.' }
    $options = @()
    if ($Online) { $options += '-Online' }
    & "$out\ExtrasTest.exe" @options
    if ($LASTEXITCODE -ne 0) { throw 'Extras tests failed.' }
} finally {
    Pop-Location
}
