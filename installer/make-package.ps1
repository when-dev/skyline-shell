# Builds the shareable package: installer, portable zip, README/LICENSE/notices and SHA256SUMS.txt in one folder.
#   installer\make-package.ps1 [-Out <folder>] [-SkipBuild]
# The macOS cursor pack is never included (see THIRD-PARTY-NOTICES.txt). Fails if any file contains the build user's
# name (personal paths leaking into the package).
param([string]$Out = (Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads\SkylineShell-Share'), [switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content "$root\SkylineShell.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$docs = 'README.txt', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt'

if (-not $SkipBuild) { & "$PSScriptRoot\build-installer.ps1" | Out-Host }
$setup = Get-Item "$PSScriptRoot\Output\SkylineShell-Setup-$version.exe"
$app = "$root\dist\app"
if (Test-Path "$app\Cursors") { throw "the cursor pack must not be in the shared build" }

# Fresh output folder.
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
New-Item -ItemType Directory $Out | Out-Null
Copy-Item $setup.FullName $Out
foreach ($doc in $docs) { Copy-Item "$PSScriptRoot\docs\$doc" $Out }

# Portable zip: one folder with the self-contained app and the documents.
$stage = Join-Path ([IO.Path]::GetTempPath()) "SkylineShell-Portable-$version"
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item $app $stage -Recurse
foreach ($doc in $docs) { Copy-Item "$PSScriptRoot\docs\$doc" $stage }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, (Join-Path $Out "SkylineShell-Portable-$version.zip"), [IO.Compression.CompressionLevel]::Optimal, $true)

# Privacy scan: the build user's name must not appear in any file (8-bit or UTF-16, case-insensitive).
Add-Type -TypeDefinition @"
using System.IO; using System.Text;
public static class PrivacyScan {
    public static bool Contains(string path, string needle) {
        byte[] hay = File.ReadAllBytes(path);
        return Find(hay, Encoding.ASCII.GetBytes(needle.ToLowerInvariant())) || Find(hay, Encoding.Unicode.GetBytes(needle.ToLowerInvariant()));
    }
    static byte Low(byte b) { return b >= 65 && b <= 90 ? (byte)(b + 32) : b; }
    static bool Letter(byte b) { b = Low(b); return (b >= 97 && b <= 122) || (b >= 48 && b <= 57); }
    // Whole word only: the name as a path segment, before "@" or followed by "." matches; longer identifiers that merely contain it do not.
    static bool Find(byte[] hay, byte[] n) {
        int step = n.Length > 1 && n[1] == 0 ? 2 : 1; // UTF-16: characters are two bytes apart
        for (int i = 0; i + n.Length <= hay.Length; i++) {
            if (Low(hay[i]) != n[0]) continue;
            int j = 1;
            while (j < n.Length && Low(hay[i + j]) == n[j]) j++;
            if (j < n.Length) continue;
            bool before = i - step >= 0 && Letter(hay[i - step]);
            bool after = i + n.Length < hay.Length && Letter(hay[i + n.Length]);
            if (!before && !after) return true;
        }
        return false;
    }
}
"@
$user = [Environment]::UserName
$scanned = @(Get-ChildItem $stage, $Out -Recurse -File)
$hits = @($scanned | Where-Object { [PrivacyScan]::Contains($_.FullName, $user) } | ForEach-Object { $_.FullName })
Remove-Item $stage -Recurse -Force
if ($hits.Count) { throw "personal data ('$user') found in: $($hits -join ', ')" }
"privacy scan: '$user' not found in $($scanned.Count) files (the portable app's files and the package folder)"

# Checksums.
$sums = Get-ChildItem $Out -File | Where-Object { $_.Extension -in '.exe', '.zip' } | Sort-Object Name | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
[IO.File]::WriteAllLines((Join-Path $Out 'SHA256SUMS.txt'), $sums)
Get-ChildItem $Out | Select-Object Name, @{ n = 'Bytes'; e = { $_.Length } } | Format-Table -AutoSize | Out-String
