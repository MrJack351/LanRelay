param([switch]$Test)

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
    $csc = Join-Path $fx 'csc.exe'
    [void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'build'))

    & .\deps\gost.ps1
    & .\deps\qr.ps1
    $core = @('/r:System.IO.Compression.dll', '/resource:build\deps\gost_3.3.3_windows_amd64.zip,gost.zip',
              '/resource:deps\GOST.LICENSE.txt,GOST.LICENSE.txt', 'src\NetworkInfo.cs', 'src\GostCore.cs', 'src\Relay.cs', 'src\AccessPolicy.cs')
    $references = @(
        '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Security.dll',
        '/r:System.Net.Http.dll', '/r:System.Runtime.Serialization.dll', '/r:System.Web.Extensions.dll',
        '/r:System.Xaml.dll',
        "/r:$fx\WPF\WindowsBase.dll",
        "/r:$fx\WPF\PresentationFramework.dll",
        "/r:$fx\WPF\PresentationCore.dll"
    )
    $compiler = @('/nologo', '/codepage:65001', '/optimize+', '/platform:x64')
    $resources = @(
        '/resource:build\deps\QRCoder.dll,QRCoder.dll',
        '/resource:deps\QRCoder.LICENSE.txt,QRCoder.LICENSE.txt',
        '/resource:src\Main.xaml,Main.xaml',
        '/resource:src\Help.xaml,Help.xaml',
        '/resource:src\Rules.xaml,Rules.xaml',
        '/win32manifest:src\app.manifest',
        '/win32icon:build\App.ico'
    )
    $files = @('src\App.cs', 'src\RulesUI.cs', 'src\Extras.cs', 'src\Preferences.cs', 'src\Devices.cs', 'src\Desktop.cs', 'src\Preview.cs')

    # Reuse the generated icon when compiling the second target immediately after the first.
    $icon = Get-Item -LiteralPath '.\build\App.ico' -ErrorAction SilentlyContinue
    $source = Get-Item -LiteralPath '.\src\Icon.cs'
    if (!$icon -or !$icon.Length -or $icon.LastWriteTimeUtc -lt $source.LastWriteTimeUtc) {
        & $csc @compiler @references /target:exe /out:build\MakeIcon.exe src\Icon.cs
        if ($LASTEXITCODE -ne 0) { throw 'Icon tool failed to build.' }
        & .\build\MakeIcon.exe .\build\App.ico
        if ($LASTEXITCODE -ne 0) { throw 'Icon generation failed.' }
    }

    if ($Test) {
        & $csc @compiler @references @resources /define:PREVIEW /target:exe /out:build\Preview.exe @core @files
        if ($LASTEXITCODE -ne 0) { throw 'Preview failed to build.' }
        & $csc @compiler /target:exe /out:build\ServerTest.exe @core tests\ServerTest.cs
        if ($LASTEXITCODE -ne 0) { throw 'Test server failed to build.' }
    } else {
        & $csc @compiler @references @resources /target:winexe /out:build\LanRelay.exe @core @files
        if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
    }
} finally {
    Pop-Location
}
