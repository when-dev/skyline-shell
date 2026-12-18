<#
.SYNOPSIS
  Prepares a Skyline Shell release: version bump, installer, SHA-256, signed site/latest.json and release notes.

.DESCRIPTION
  Stops before anything public happens: it does not commit, tag, push or upload. It prints those steps at the end.
  The private signing key stays outside the repository (default: %USERPROFILE%\.skyline-shell\update-signing.key).

.EXAMPLE
  .\tools\release.ps1 -Version 1.1.0 -NotesFile .\notes-1.1.0.json
  notes-1.1.0.json: { "en": "What changed", "ru": "Что изменилось", "uk": "Що змінилося" }
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$NotesFile,
    [string]$KeyFile = (Join-Path $env:USERPROFILE '.skyline-shell\update-signing.key'),
    [string]$MinimumVersion = '1.0.0',
    [switch]$Mandatory,
    [string]$Repo = 'when-dev/skyline-shell'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
# The first dotnet with an SDK: the one on PATH can be a runtime-only host that cannot build the signing tool.
$dotnet = @('dotnet', "$env:LOCALAPPDATA\Microsoft\dotnet-sdk\dotnet.exe", "$env:ProgramFiles\dotnet\dotnet.exe") |
    Where-Object { (Get-Command $_ -ErrorAction SilentlyContinue) -and (& $_ --list-sdks 2>$null) } | Select-Object -First 1
if (-not $dotnet) { throw "No .NET SDK found (install the .NET 8 SDK)" }

# ---- checks before anything changes ----
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must be major.minor.patch, e.g. 1.1.0" }
if (-not (Test-Path $KeyFile)) { throw "Signing key not found: $KeyFile (create one with: dotnet run --project tools\UpdateSigner -- keygen <file>)" }
if ((Resolve-Path $KeyFile).Path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw "The signing key must not be inside the repository" }
$notes = Get-Content $NotesFile -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($lang in 'en', 'ru', 'uk') { if (-not $notes.$lang) { throw "Release notes for '$lang' are missing in $NotesFile" } }
if (-not (Select-String -Path "$root\CHANGELOG.md" -Pattern "^## \[$([regex]::Escape($Version))\]" -Quiet)) {
    throw "CHANGELOG.md has no '## [$Version]' section yet: move the Unreleased entries there first"
}
if (git -C $root status --porcelain) { throw "The working tree is not clean: commit or stash your changes first" }

# ---- version bump ----
$csproj = "$root\SkylineShell.csproj"
$text = [IO.File]::ReadAllText($csproj)
$text = [regex]::Replace($text, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
[IO.File]::WriteAllText($csproj, $text)
Write-Host "Version set to $Version"

# ---- installer ----
& "$root\installer\build-installer.ps1"
$setup = "$root\installer\Output\SkylineShell-Setup-$Version.exe"
if (-not (Test-Path $setup)) { throw "Installer not found: $setup" }
$sha256 = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item $setup).Length

# ---- signed manifest ----
$payload = [ordered]@{
    version        = $Version
    date           = (Get-Date -Format 'yyyy-MM-dd')
    url            = "https://github.com/$Repo/releases/download/v$Version/SkylineShell-Setup-$Version.exe"
    sha256         = $sha256
    size           = $size
    minimumVersion = $MinimumVersion
    mandatory      = [bool]$Mandatory
    notes          = [ordered]@{ en = $notes.en; ru = $notes.ru; uk = $notes.uk }
    notesUrl       = 'https://when-dev.github.io/skyline-shell/#changelog'
}
$payloadFile = Join-Path ([IO.Path]::GetTempPath()) "skyline-payload-$Version.json"
[IO.File]::WriteAllText($payloadFile, ($payload | ConvertTo-Json -Depth 4 -Compress), (New-Object Text.UTF8Encoding $false))
& $dotnet run --project "$root\tools\UpdateSigner" -c Release -- sign $KeyFile $payloadFile "$root\site\latest.json"
if ($LASTEXITCODE -ne 0) { throw "Signing failed" }
Remove-Item $payloadFile

# The app accepts only its embedded key: check the manifest against exactly that key.
$embedded = [regex]::Match((Get-Content "$root\Services\UpdateVerifier.cs" -Raw), 'PublicKey = "([^"]+)"').Groups[1].Value
& $dotnet run --project "$root\tools\UpdateSigner" -c Release -- verify $embedded "$root\site\latest.json" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "latest.json does not verify with the public key embedded in the app" }

# ---- release notes for the GitHub Release page ----
$notesMd = "$root\installer\Output\release-notes-$Version.md"
@"
$($notes.en)

**Русский.** $($notes.ru)

**Українська.** $($notes.uk)

SHA-256 of ``SkylineShell-Setup-$Version.exe``: ``$sha256``
"@ | Set-Content $notesMd -Encoding UTF8

Write-Host ""
Write-Host "Prepared Skyline Shell $Version" -ForegroundColor Green
Write-Host "  installer : $setup ($([math]::Round($size / 1MB, 1)) MB)"
Write-Host "  sha256    : $sha256"
Write-Host "  manifest  : site\latest.json (signed, verified with the embedded key)"
Write-Host "  notes     : $notesMd"
Write-Host ""
Write-Host "Next steps (not done by this script):"
Write-Host "  1. git add SkylineShell.csproj site/latest.json && git commit -m `"chore(release): v$Version`""
Write-Host "  2. git tag v$Version && git push origin main v$Version"
Write-Host "  3. Create the GitHub Release v$Version, upload $setup, paste the notes from $notesMd"
Write-Host "  4. The Pages workflow publishes site/latest.json; apps see the update within a day"
