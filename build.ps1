[CmdletBinding()]
param([switch]$Test, [switch]$Demo)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    if (-not [Environment]::Is64BitProcess) { throw 'Use x64 PowerShell on Windows.' }
    $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $null = New-Item -ItemType Directory -Force -Path dist
    function Build-DesktopTarget {
        param([string]$Target, [string[]]$Sources, [string[]]$Options)
        $common = @('/nologo','/optimize+','/platform:x64','/codepage:65001','/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll')
        & $csc @common "/out:dist\$Target.exe" @Options @Sources
        if ($LASTEXITCODE -ne 0) { throw "C# compilation failed for $Target." }
    }
    & go build -buildvcs=false -trimpath -ldflags '-s -w' -o dist\ContextSwitch.exe .\bridge
    if ($LASTEXITCODE -ne 0) { throw 'Go compilation failed.' }
    $panel = @('panel\Data.cs','panel\Toggle.cs','panel\Language.cs','panel\Popup.cs')
    $desktop = @('/target:winexe','/win32manifest:setup\app.manifest')
    Build-DesktopTarget 'ContextToggle' $panel $desktop
    $resources = @(
        '/resource:dist\ContextSwitch.exe,ContextSwitch.exe',
        '/resource:dist\ContextToggle.exe,ContextToggle.exe',
        '/resource:LICENSE,LICENSE',
        '/resource:NOTICE,NOTICE',
        '/resource:third_party\context-control.LICENSE,context-control.LICENSE',
        '/resource:third_party\go.LICENSE,go.LICENSE'
    )
    Build-DesktopTarget 'Codex-Context-Toggle-Setup' @('setup\Setup.cs') ($desktop + $resources)
    if ($Test -or $Demo) {
        Build-DesktopTarget 'UITest' ($panel + 'tests\UITest.cs') @('/target:exe','/main:LocalContext.UITest')
    }
    if ($Test) {
        & go test -count=1 ./bridge
        if ($LASTEXITCODE -ne 0) { throw 'Adapter tests failed.' }
        Build-DesktopTarget 'MenuTest' ($panel + 'tests\MenuTest.cs') @('/target:exe','/main:LocalContext.MenuTest')
        & .\dist\MenuTest.exe
        if ($LASTEXITCODE -ne 0) { throw 'Menu test failed.' }
        Build-DesktopTarget 'InstallerTest' @('setup\Setup.cs','tests\InstallerTest.cs') ($resources + @('/target:exe','/main:InstallerTest'))
        & .\dist\InstallerTest.exe
        if ($LASTEXITCODE -ne 0) { throw 'Installer test failed.' }
        & python -X utf8 tests\config.py
        if ($LASTEXITCODE -ne 0) { throw "Config test failed." }
        & python -X utf8 tests\integration.py
        if ($LASTEXITCODE -ne 0) { throw 'Loopback test failed.' }
        & python -X utf8 tests\integration.py --legacy
        if ($LASTEXITCODE -ne 0) { throw 'Legacy layout test failed.' }
    }
    if ($Demo) {
        & .\dist\UITest.exe demo
        if ($LASTEXITCODE -ne 0) { throw 'Widget rendering failed.' }
        & ffmpeg -v error -loglevel error -y -framerate 12 -i 'dist/frames/%03d.png' -filter_complex 'split[a][b];[a]palettegen[p];[b][p]paletteuse=dither=bayer:bayer_scale=3' -loop 0 docs/toggle.gif
        if ($LASTEXITCODE -ne 0) { throw 'Demo generation failed.' }
    }
    $hash = (Get-FileHash dist\Codex-Context-Toggle-Setup.exe -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  Codex-Context-Toggle-Setup.exe" | Set-Content -Path dist\SHA256SUMS.txt -Encoding ascii
    Write-Output "Built dist\Codex-Context-Toggle-Setup.exe"
} finally {
    Pop-Location
}
