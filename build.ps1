param([switch]$Test)

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
    $csc = Join-Path $fx 'csc.exe'
    [void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'build'))

    $references = @(
        '/r:System.Xaml.dll',
        "/r:$fx\WPF\WindowsBase.dll",
        "/r:$fx\WPF\PresentationFramework.dll",
        "/r:$fx\WPF\PresentationCore.dll"
    )
    $compiler = @('/nologo', '/codepage:65001', '/optimize+', '/platform:anycpu')
    $resources = @(
        '/resource:src\Main.xaml,Main.xaml',
        '/resource:src\Help.xaml,Help.xaml',
        '/resource:src\Rules.xaml,Rules.xaml',
        '/win32manifest:src\app.manifest',
        '/win32icon:build\App.ico'
    )
    $files = @('src\App.cs', 'src\RulesUI.cs', 'src\NetworkInfo.cs', 'src\Relay.cs', 'src\AccessPolicy.cs')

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
        & $csc @compiler @references @resources /define:PREVIEW /target:exe /out:build\Preview.exe @files
        if ($LASTEXITCODE -ne 0) { throw 'Preview failed to build.' }
        & $csc @compiler /target:exe /out:build\ServerTest.exe src\NetworkInfo.cs src\Relay.cs src\AccessPolicy.cs tests\ServerTest.cs
        if ($LASTEXITCODE -ne 0) { throw 'Test server failed to build.' }
    } else {
        & $csc @compiler @references @resources /target:winexe /out:build\LanRelay.exe @files
        if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
    }
} finally {
    Pop-Location
}
