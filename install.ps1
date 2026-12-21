# Copyright 2026 Arden Arrison
# SPDX-License-Identifier: Apache-2.0

# Builds Procedural Fairings and installs it into the KSA mods folder, then enables it in manifest.toml.
#   powershell -ExecutionPolicy Bypass -File install.ps1            # build + install
#   powershell -ExecutionPolicy Bypass -File install.ps1 -NoBuild   # install the already-built files
#   powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall
param(
    [switch]$NoBuild,
    [switch]$Uninstall,
    [string]$GameData = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'My Games\Kitten Space Agency')
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$modId = 'ProceduralFairings'
$src = Join-Path $root "mod\$modId"
$dest = Join-Path $GameData "mods\$modId"
$manifest = Join-Path $GameData 'manifest.toml'

if (-not (Test-Path $GameData)) { throw "KSA user folder not found: $GameData (pass -GameData)" }

if ($Uninstall) {
    if (Test-Path $dest) { Remove-Item -Recurse -Force $dest -Confirm:$false }
    if (Test-Path $manifest) {
        $text = Get-Content $manifest -Raw
        $text = [regex]::Replace($text, "(?ms)\r?\n?\[\[mods\]\]\s*\r?\nid = `"$modId`"\s*\r?\nenabled = (true|false)\s*", "`n")
        [IO.File]::WriteAllText($manifest, $text.TrimEnd() + "`n", (New-Object Text.UTF8Encoding($false)))
    }
    Write-Host "Uninstalled $modId"
    return
}

if (-not $NoBuild) {
    python (Join-Path $root 'tools\gen_assets.py')
    if ($LASTEXITCODE -ne 0) { throw 'asset generation failed' }
    dotnet build (Join-Path $root "src\$modId") -c Release
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
}

New-Item -ItemType Directory -Force -Path (Join-Path $dest 'Meshes') | Out-Null
Copy-Item (Join-Path $src 'mod.toml') $dest -Force
Copy-Item (Join-Path $src '*.xml') $dest -Force
Copy-Item (Join-Path $src "$modId.dll") $dest -Force
Copy-Item (Join-Path $src 'Meshes\*.glb') (Join-Path $dest 'Meshes') -Force
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'NOTICE') $dest -Force

if (Test-Path $manifest) {
    $text = Get-Content $manifest -Raw
    if ($text -notmatch "id = `"$modId`"") {
        $text = $text.TrimEnd() + "`n`n[[mods]]`nid = `"$modId`"`nenabled = true`n"
        [IO.File]::WriteAllText($manifest, $text, (New-Object Text.UTF8Encoding($false)))
        Write-Host "Enabled $modId in $manifest"
    }
}
Write-Host "Installed $modId to $dest"
Write-Host 'Launch the game through StarMap so the plugin DLL is loaded.'
