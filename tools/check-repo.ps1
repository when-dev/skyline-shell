<#
.SYNOPSIS
  Pre-push check: no personal data, user paths, signing key or local-only files in tracked files.

.DESCRIPTION
  Everything it looks for is read at run time (your Windows user name and profile folder, the content of the signing
  key), so this script itself contains nothing personal. Exit code 1 when something is found.
#>
param([string]$KeyFile = (Join-Path $env:USERPROFILE '.skyline-shell\update-signing.key'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$problems = New-Object System.Collections.Generic.List[string]

$needles = @{}
if ($env:USERNAME.Length -ge 3) { $needles['Windows user name'] = [regex]::Escape($env:USERNAME) }
$needles['user profile path'] = [regex]::Escape($env:USERPROFILE).Replace('\\\\', '[\\\\/]{1,2}')
if (Test-Path $KeyFile) { $needles['update signing key'] = [regex]::Escape((Get-Content $KeyFile -Raw).Trim()) }
$needles['private key block'] = '-----BEGIN [A-Z ]*PRIVATE KEY-----'

$files = git -C $root ls-files
foreach ($file in $files) {
    if ($file -match '(^|/)(settings\.json|log[^/]*\.txt)$|\.(key|pem|pfx)$') { $problems.Add("$file is a local-only file and must not be tracked") }
    $path = Join-Path $root $file
    if (-not (Test-Path $path -PathType Leaf)) { continue }
    $text = [IO.File]::ReadAllText($path)
    foreach ($name in $needles.Keys) {
        if ([regex]::IsMatch($text, $needles[$name], 'IgnoreCase')) { $problems.Add("$file contains the $name") }
    }
}

if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    Write-Host "check-repo: $($problems.Count) problem(s); do not push." -ForegroundColor Red
    exit 1
}
Write-Host "check-repo: $($files.Count) tracked files clean." -ForegroundColor Green
