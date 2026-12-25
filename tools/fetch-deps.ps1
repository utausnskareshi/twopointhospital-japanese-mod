<#
.SYNOPSIS
  Downloads the third-party files that build.ps1 bundles (BepInEx, the source code of its loader
  Doorstop, and the Noto Sans JP font) into .cache\downloads and verifies their SHA-256. Needed
  once, before the first build.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$downloads = Join-Path $root '.cache\downloads'

$notoCommit = '165c01b46ea533872e002e0785ff17e44f6d97d8'
$files = @(
    @{
        Path   = 'bepinex\BepInEx_win_x64_5.4.23.6.zip'
        Url    = 'https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip'
        Sha256 = '6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755'
    },
    @{
        Path   = 'source\UnityDoorstop-4.6.0.zip'
        Url    = 'https://github.com/NeighTools/UnityDoorstop/archive/refs/tags/v4.6.0.zip'
        Sha256 = '95A3D62F5CB2FC792F1DFC61E6B09F78E685E0966401E6F9E6FA58540249E0EA'
    },
    @{
        Path   = 'fonts\NotoSansJP-Bold.otf'
        Url    = "https://raw.githubusercontent.com/notofonts/noto-cjk/$notoCommit/Sans/SubsetOTF/JP/NotoSansJP-Bold.otf"
        Sha256 = '1B0EDFB500B73A4FA8A4FCAAE1BBBD403994E08E73E3E0DA37E70D3853F42C5F'
    },
    @{
        Path   = 'fonts\LICENSE-NotoSansCJK.txt'
        Url    = "https://raw.githubusercontent.com/notofonts/noto-cjk/$notoCommit/LICENSE"
        Sha256 = '6A73F9541C2DE74158C0E7CF6B0A58EF774F5A780BF191F2D7EC9CC53EFE2BF2'
    }
)

foreach ($f in $files) {
    $target = Join-Path $downloads $f.Path
    if ((Test-Path $target) -and (Get-FileHash $target -Algorithm SHA256).Hash -eq $f.Sha256) {
        Write-Host "OK (cached) $($f.Path)"
        continue
    }
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Write-Host "Downloading $($f.Url)"
    Invoke-WebRequest -Uri $f.Url -OutFile "$target.part" -UseBasicParsing
    $hash = (Get-FileHash "$target.part" -Algorithm SHA256).Hash
    if ($hash -ne $f.Sha256) {
        Remove-Item "$target.part"
        throw "SHA-256 mismatch for $($f.Path): $hash"
    }
    Move-Item "$target.part" $target -Force
    Write-Host "OK $($f.Path)"
}
