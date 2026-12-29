$ErrorActionPreference = 'Stop'
# QRCoder 1.7.0 (MIT), https://www.nuget.org/packages/QRCoder/1.7.0
$target = Join-Path $PSScriptRoot '..\build\deps'
[void][IO.Directory]::CreateDirectory($target)
$dll = Join-Path $target 'QRCoder.dll'
$dllHash = '1fcb252a5f758d5f8af8581a9250bc2114420e15b7fee61df22289d8627fadcd'
if ((Test-Path -LiteralPath $dll) -and (Get-FileHash -LiteralPath $dll).Hash -eq $dllHash) { return }

$package = Join-Path $target 'qrcoder.1.7.0.nupkg'
$packageHash = 'b2cb124014c77f571458d418144109f0f44bb38f3a7220ec5edaf02fea336485'
$temp = Join-Path $target ([Guid]::NewGuid().ToString('N') + '.tmp')
try {
    if (!(Test-Path -LiteralPath $package) -or (Get-FileHash -LiteralPath $package).Hash -ne $packageHash) {
        $tls = [Net.ServicePointManager]::SecurityProtocol
        try {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            Invoke-WebRequest -UseBasicParsing -TimeoutSec 90 -OutFile $temp -Uri 'https://api.nuget.org/v3-flatcontainer/qrcoder/1.7.0/qrcoder.1.7.0.nupkg'
        } finally {
            [Net.ServicePointManager]::SecurityProtocol = $tls
        }
        if ((Get-FileHash -LiteralPath $temp).Hash -ne $packageHash) { throw 'Unexpected QRCoder package checksum.' }
        Move-Item -LiteralPath $temp -Destination $package -Force
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('lib/net40/QRCoder.dll'), $temp)
    } finally {
        $zip.Dispose()
    }
    if ((Get-FileHash -LiteralPath $temp).Hash -ne $dllHash) { throw 'Unexpected QRCoder DLL checksum.' }
    Move-Item -LiteralPath $temp -Destination $dll -Force
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
