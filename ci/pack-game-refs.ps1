<#
.SYNOPSIS
Packs the game assemblies the mod compiles against into ci/game-refs.zip.gpg, for the GitHub Actions build.

.DESCRIPTION
GitHub's runners have no R.E.P.O. install, and the public GameLibs NuGet package lags behind the game.
This zips the DLLs that JustLateJoin.csproj references (read from its HintPaths, so the list stays in sync)
and encrypts the zip with a passphrase (gpg, AES256). Commit ci/game-refs.zip.gpg, and store the same
passphrase as the repository secret GAME_REFS_PASSPHRASE. Re-run after each game update that the mod needs.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File ci\pack-game-refs.ps1
#>
param(
    [string]$GameManaged = 'D:\SteamLibrary\steamapps\common\REPO\REPO_Data\Managed'
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $root 'JustLateJoin.csproj'
$out = Join-Path $PSScriptRoot 'game-refs.zip.gpg'

$gpg = (Get-Command gpg -ErrorAction SilentlyContinue).Source
if (-not $gpg) { $gpg = 'C:\Program Files\Git\usr\bin\gpg.exe' }
if (-not (Test-Path $gpg)) { throw 'gpg not found. It ships with Git for Windows (C:\Program Files\Git\usr\bin\gpg.exe).' }

[xml]$proj = Get-Content $csproj
$names = $proj.Project.ItemGroup.Reference | Where-Object { $_.HintPath -like '*$(GameManaged)*' } |
    ForEach-Object { Split-Path -Leaf $_.HintPath }
if (-not $names) { throw "No `$(GameManaged) references found in $csproj" }

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('jlj-refs-' + [guid]::NewGuid())
New-Item -ItemType Directory $tmp | Out-Null
try {
    foreach ($n in $names) {
        $src = Join-Path $GameManaged $n
        if (-not (Test-Path $src)) { throw "missing: $src" }
        Copy-Item $src $tmp
        Write-Host "  $n"
    }
    $zip = Join-Path $tmp 'game-refs.zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $stage = Join-Path $tmp 'stage'
    New-Item -ItemType Directory $stage | Out-Null
    Get-ChildItem $tmp -Filter *.dll | Move-Item -Destination $stage
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, 'Optimal', $false)

    # The passphrase comes from $env:GAME_REFS_PASSPHRASE when set, else a prompt.
    $pw = $env:GAME_REFS_PASSPHRASE
    if ([string]::IsNullOrEmpty($pw)) {
        $sec = Read-Host 'Passphrase (same value as the GAME_REFS_PASSPHRASE secret)' -AsSecureString
        $pw = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
    }
    if ([string]::IsNullOrEmpty($pw)) { throw 'Empty passphrase.' }

    if (Test-Path $out) { Remove-Item $out -Force }
    # --passphrase rather than a pipe: PowerShell 5.1 would append CRLF and the CR would become part of it.
    & $gpg --batch --yes --pinentry-mode loopback --passphrase $pw --symmetric --cipher-algo AES256 --output $out $zip
    if ($LASTEXITCODE -ne 0) { throw "gpg failed ($LASTEXITCODE)" }
    Write-Host ("OK -> {0} ({1:N1} MB)" -f $out, ((Get-Item $out).Length / 1MB))
}
finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
