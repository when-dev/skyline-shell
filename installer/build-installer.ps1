# Builds installer\Output\SkylineShell-Setup-<version>.exe: a clean self-contained x64 build (no symbols) in dist\app, then
# Inno Setup. The version comes from SkylineShell.csproj. The macOS cursor pack is removed from dist\app (licence unclear), so
# neither the installer nor the portable zip made from dist\app contains it.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
# A dotnet with an SDK (the one on PATH may be a runtime-only install).
$dotnet = @("$env:LOCALAPPDATA\Microsoft\dotnet-sdk\dotnet.exe", (Get-Command dotnet -ErrorAction SilentlyContinue).Source) |
    Where-Object { $_ -and (Test-Path $_) -and (& $_ --list-sdks 2>$null) } | Select-Object -First 1
if (-not $dotnet) { throw ".NET 8 SDK not found" }
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found (winget install JRSoftware.InnoSetup --scope user)" }

$version = ([xml](Get-Content "$root\SkylineShell.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in SkylineShell.csproj" }
Remove-Item "$root\dist" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item "$root\obj\Release" -Recurse -Force -ErrorAction SilentlyContinue
& $dotnet publish "$root\SkylineShell.csproj" -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true `
    -p:DebugType=none -p:DebugSymbols=false -o "$root\dist\app" -nologo
if ($LASTEXITCODE) { throw "dotnet publish failed" }
Remove-Item "$root\dist\app\Cursors" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item "$PSScriptRoot\Output\SkylineShell-Setup*.exe" -Force -ErrorAction SilentlyContinue
& $iscc /Q "/DAppVersion=$version" "$PSScriptRoot\SkylineShell.iss"
if ($LASTEXITCODE) { throw "ISCC failed" }
Get-Item "$PSScriptRoot\Output\SkylineShell-Setup-$version.exe" | ForEach-Object { "{0} ({1:N0} bytes)" -f $_.FullName, $_.Length }
