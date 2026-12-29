param([string]$Executable = (Join-Path $PSScriptRoot '..\build\LanRelay.exe'))
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) {
    throw 'Run this test in Windows PowerShell 5.1 (powershell.exe).'
}

# Load the assembly without running its GUI. Both proxy hops bind only to loopback.
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Executable).Path)
$upstream = [LanRelay.NetworkInfo]::DetectProxy()
if (!$upstream) {throw 'No Windows HTTP proxy configured.'}
$parts = $upstream.Split(':')
if (![System.Net.IPAddress]::IsLoopback([System.Net.IPAddress]::Parse($parts[0]))) {
    throw 'This test requires a loopback Windows HTTP proxy.'
}
$lan = [LanRelay.LanOption]::new()
$lan.Address = [System.Net.IPAddress]::Parse('192.168.1.100')
$lan.Mask = [System.Net.IPAddress]::Parse('255.255.255.0')
$tls = [System.Net.ServicePointManager]::SecurityProtocol
$relay = $client = $hasher = $engine = $null
$gost = [LanRelay.GostCore]::Start($parts[0], [int]$parts[1])
try {
    $listener = Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort $gost.Port -State Listen
    $engine = [System.Diagnostics.Process]::GetProcessById($listener.OwningProcess)
    if ($engine.ProcessName -ne 'gost' -or !$gost.Running) {throw 'GOST is not listening.'}
    $password = [Guid]::NewGuid().ToString('N')
    $relay = [LanRelay.Relay]::new($lan, 0, '127.0.0.1', $gost.Port, '', $true, $null,
                                   $false, 'release-test', $password)
    $port = $relay.Port
    $client = [System.Net.WebClient]::new()
    $client.Proxy = [System.Net.WebProxy]::new("http://127.0.0.1:$port")
    $client.Proxy.Credentials = [System.Net.NetworkCredential]::new('release-test', $password)
    [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12
    $client.Headers['User-Agent'] = 'LanRelay-ReleaseCheck'
    # Download into memory only. Never execute or write the reference file.
    $file = 'https://github.com/MrJack351/LanRelay/releases/download/v1.0.0/PadRelay.exe'
    $data = $client.DownloadData($file)
    $events = $relay.Events()
    if ($events[0].Result -ne 'auth' -or $events.Result -notcontains 'allowed') {
        throw 'Expected a 407 challenge followed by a successful authenticated retry.'
    }
    if ($data.Length -ne 108544) {throw "Unexpected reference file length $($data.Length)"}
    $hasher = [System.Security.Cryptography.SHA256]::Create()
    $hash = [BitConverter]::ToString($hasher.ComputeHash($data)).Replace('-','')
    if ($hash -ne '7f4d932b36381cde24f4b9d0ab00220784d02ba5cb7703b072008513ffcca9f8') {throw 'Unexpected reference file digest'}
    if ($relay.Bytes -lt $data.Length -or $relay.Uploaded -le 0) {throw 'Incomplete transfer counters.'}
    Write-Output "Verified SHA-256 $hash ($($data.Length) bytes)"
    Write-Output "407 retry succeeded via Relay :$port and GOST :$($gost.Port)"
    Write-Output "Redirect host $($relay.LastHost) / downloaded $($relay.Bytes) / uploaded $($relay.Uploaded)"
} finally {
    try {
        [System.Net.ServicePointManager]::SecurityProtocol = $tls
        if ($hasher) {$hasher.Dispose()}
        if ($client) {$client.Dispose()}
        if ($relay) {$relay.Dispose()}
    } finally {
        $gost.Dispose()
        if ($engine) {
            try {
                if (!$engine.WaitForExit(3000)) {throw 'GOST is still running after disposal.'}
            } finally {
                $engine.Dispose()
            }
        }
    }
}
Write-Output 'GOST process exited.'
