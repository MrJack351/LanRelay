param([string]$Executable = (Join-Path $PSScriptRoot '..\build\PadRelay.exe'))
$ErrorActionPreference = 'Stop'
# Load the network library directly. No GUI startup, process management or LAN listener.
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$upstream = [PadRelay.NetworkInfo]::DetectProxy()
if (!$upstream) {throw 'No Windows HTTP proxy configured.'}
$parts = $upstream.Split(':')
$lan = [PadRelay.LanOption]::new()
$lan.Address = [System.Net.IPAddress]::Parse('192.168.1.100')
$lan.Mask = [System.Net.IPAddress]::Parse('255.255.255.0')
$relay = [PadRelay.Relay]::new($lan, 0, $parts[0], [int]$parts[1], '', $true)
try {
    $port = $relay.Port
    $client = [System.Net.WebClient]::new()
    $client.Proxy = [System.Net.WebProxy]::new("http://127.0.0.1:$port")
    [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12
    $client.Headers['User-Agent'] = 'PadRelay-ReleaseCheck'
    $file = 'https://github.com/yzddmr6/onepluspad-2pro-macos/releases/download/v1.0.0/prebuilt-manifest.json'
    $data = $client.DownloadData($file)
    $hasher = [System.Security.Cryptography.SHA256]::Create()
    $hash = [BitConverter]::ToString($hasher.ComputeHash($data)).Replace('-','')
    if ($hash -ne 'e3af2a68dbbf7f8a151f731fa34ae30e72ae779e7979b9353f0115c870c870da') {throw 'Incorrect release manifest'}
    if ($relay.Bytes -lt $data.Length) {throw 'No transfer observed'}
    Write-Output "Verified SHA-256 $hash ($($data.Length) bytes) via 127.0.0.1:$port"
    Write-Output "Redirect host $($relay.LastHost) / tunneled bytes $($relay.Bytes)"
} finally {
    if ($client) {$client.Dispose()}
    $relay.Dispose()
}
