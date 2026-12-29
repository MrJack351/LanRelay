$ErrorActionPreference = 'Stop'
$target = Join-Path $PSScriptRoot '..\build\deps'
[void][IO.Directory]::CreateDirectory($target)
$asset = 'gost_3.3.3_windows_amd64.zip'
$hash = 'b00441624a66ebed94a2ddcc01ab2832069f053e6ca0abf19d7104b84fad1f78'
$zip = Join-Path $target $asset
if (!(Test-Path -LiteralPath $zip) -or (Get-FileHash -LiteralPath $zip).Hash -ne $hash) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $download = $zip + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/go-gost/gost/releases/download/v3.3.3/$asset" -OutFile $download -TimeoutSec 180
        if ((Get-FileHash -LiteralPath $download).Hash -ne $hash) { throw 'Unexpected GOST archive checksum.' }
        Move-Item -LiteralPath $download -Destination $zip -Force
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
    }
}
