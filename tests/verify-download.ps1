param([string]$Executable = (Join-Path $PSScriptRoot '..\build\LanRelay.exe'))
$ErrorActionPreference = 'Stop'
# Load the network library directly. No GUI startup, process management or LAN listener.
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$upstream = [LanRelay.NetworkInfo]::DetectProxy()
if (!$upstream) {throw 'No Windows HTTP proxy configured.'}
$parts = $upstream.Split(':')
$lan = [LanRelay.LanOption]::new()
$lan.Address = [System.Net.IPAddress]::Parse('192.168.1.100')
$lan.Mask = [System.Net.IPAddress]::Parse('255.255.255.0')
$relay = [LanRelay.Relay]::new($lan, 0, $parts[0], [int]$parts[1], '', $true)
try {
    $port = $relay.Port
    $client = [System.Net.WebClient]::new()
    $client.Proxy = [System.Net.WebProxy]::new("http://127.0.0.1:$port")
    [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12
    $client.Headers['User-Agent'] = 'LanRelay-ReleaseCheck'
    $file = 'https://github.com/MrJack351/LanRelay/releases/download/v1.0.0/PadRelay.exe'
    $data = $client.DownloadData($file)
    $hasher = [System.Security.Cryptography.SHA256]::Create()
    $hash = [BitConverter]::ToString($hasher.ComputeHash($data)).Replace('-','')
    if ($hash -ne '7f4d932b36381cde24f4b9d0ab00220784d02ba5cb7703b072008513ffcca9f8') {throw 'Unexpected reference file digest'}
    if ($relay.Bytes -lt $data.Length) {throw 'No transfer observed'}
    Write-Output "Verified SHA-256 $hash ($($data.Length) bytes) via 127.0.0.1:$port"
    Write-Output "Redirect host $($relay.LastHost) / tunneled bytes $($relay.Bytes)"
} finally {
    if ($client) {$client.Dispose()}
    $relay.Dispose()
}
