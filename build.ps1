#requires -Version 7
<#
.SYNOPSIS
  Builds the distributable Japanese patch:
    plugin DLL (checked against each edition of the game) -> translation data -> payload.zip
    -> TPHJapanesePatcher.exe -> dist\*.zip
  The same sources, tools and game files give the same ZIP file, byte for byte.

.DESCRIPTION
  Requirements:
    - PowerShell 7 (the "Windows PowerShell" 5.1 that comes with Windows is too old)
    - .NET SDK 10
    - Python 3.11 or later (for the translation data)
    - An installed copy of Two Point Hospital, from the Epic Games Store or Steam (the plugin is
      compiled against the game's assemblies, which are not part of this repository)
    - Third-party files in .cache\downloads (run tools\fetch-deps.ps1 once; their SHA-256 is checked)

.PARAMETER GameDir
  Folder(s) of the installed game. By default, every copy installed with the Epic Games Launcher
  or Steam is found automatically. The plugin is compiled against the first folder and checked
  against all of them. Install both editions before you publish a release.

.EXAMPLE
  .\build.ps1

.EXAMPLE
  .\build.ps1 -GameDir "D:\Epic Games\TwoPointHospital", "D:\Steam\steamapps\common\TPH"
#>
[CmdletBinding()]
param(
    [string[]]$GameDir
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = $PSScriptRoot

function Step($text) { Write-Host "`n=== $text" -ForegroundColor Cyan }
function Invoke-Checked {
    param([string]$File, [string[]]$Arguments)
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File failed (exit code $LASTEXITCODE)" }
}
# MSBuild takes environment variables for settings. With "Platform", which some PCs have, the output
# would go to another folder than the one where this script looks for it.
function Invoke-Dotnet([string[]]$Arguments) { Invoke-Checked dotnet ($Arguments + '-p:Platform=AnyCPU' + '-nologo' + '-v' + 'minimal') }

# PowerShell takes [ ] in a path for a pattern, MSBuild takes % and ; for special characters.
if ($root -match '[\[\]%;]') { throw "Move this folder to a place without [ ] % ; in its path: $root" }

# ---------------------------------------------------------------- versions and output
$props = [xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)
$group = $props.Project.PropertyGroup | Select-Object -First 1
$patchVersion = [string]$group.PatchVersion
$bepinexVersion = [string]$group.BepInExVersion
$doorstopVersion = '4.6.0' # the loader inside BepInEx; its license (LGPL) wants the source code to come with it
$testedGameVersion = '1.30.0'

# Nothing of an earlier build may stay: this one can fail.
$artifacts = Join-Path $root 'artifacts'
$payloadDir = Join-Path $artifacts 'payload'
$payloadZip = Join-Path $artifacts 'payload.zip'
$publishDir = Join-Path $artifacts 'publish'
$distName = "TPH-JapanesePatch-v$patchVersion"
$distDir = Join-Path $root "dist\$distName"
$distZip = Join-Path $root "dist\$distName.zip"
$pluginDll = Join-Path $root 'src\TPHJapanese.Plugin\bin\Release\TPHJapanese.dll'
$gameCheck = Join-Path $root 'tools\GameCheck\bin\Release\net10.0-windows\GameCheck.exe'
$bepinexDir = Join-Path $root ".cache\bepinex\BepInEx_win_x64_$bepinexVersion"
foreach ($path in $payloadDir, $payloadZip, $publishDir, $distDir, $distZip, "$distZip.sha256", $pluginDll, $gameCheck, $bepinexDir) {
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}

# ---------------------------------------------------------------- third-party files
$downloads = Join-Path $root '.cache\downloads'
$inputs = [ordered]@{
    "bepinex\BepInEx_win_x64_$bepinexVersion.zip" = '6C57A714A892EFB4E9E1FEF63D608A3391F30EC984031C465404E4EE381A0755'
    "source\UnityDoorstop-$doorstopVersion.zip"   = '95A3D62F5CB2FC792F1DFC61E6B09F78E685E0966401E6F9E6FA58540249E0EA'
    'fonts\NotoSansJP-Bold.otf'                   = [string]$group.FontSha256 # the plugin checks it as well
    'fonts\LICENSE-NotoSansCJK.txt'               = '6A73F9541C2DE74158C0E7CF6B0A58EF774F5A780BF191F2D7EC9CC53EFE2BF2'
}
Step "Checking third-party files"
foreach ($rel in $inputs.Keys) {
    $path = Join-Path $downloads $rel
    if (-not (Test-Path $path)) { throw "Missing $path. Run tools\fetch-deps.ps1 first." }
    $hash = (Get-FileHash $path -Algorithm SHA256).Hash
    if ($hash -ne $inputs[$rel]) { throw "SHA-256 mismatch for $path ($hash)" }
    Write-Host "  OK $rel"
}
# Extracted every time, so that exactly the files of the checked archive go into the patch.
Expand-Archive (Join-Path $downloads "bepinex\BepInEx_win_x64_$bepinexVersion.zip") -DestinationPath $bepinexDir
$bundled = (Get-Content (Join-Path $bepinexDir '.doorstop_version') -Raw).Trim()
if ($bundled -ne $doorstopVersion) { throw "BepInEx $bepinexVersion contains Doorstop $bundled, but the source code is that of $doorstopVersion." }

# ---------------------------------------------------------------- game
Step "Looking for Two Point Hospital"
Invoke-Dotnet @('build', (Join-Path $root 'tools\GameCheck\GameCheck.csproj'), '-c', 'Release')
if (-not $GameDir) {
    $encoding = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 # folder names can hold any character
        $GameDir = @(Invoke-Checked $gameCheck @('list'))
    } finally { [Console]::OutputEncoding = $encoding }
}
if (-not $GameDir) { throw "Two Point Hospital is not installed (needed to compile the plugin). Use -GameDir if it is." }
$GameDir = @(foreach ($dir in $GameDir) {
    if (-not (Test-Path -LiteralPath (Join-Path $dir 'TPH_Data\Managed\Assembly-CSharp.dll'))) { throw "Two Point Hospital not found in '$dir'." }
    (Get-Item -LiteralPath $dir).FullName
})
$GameDir | ForEach-Object { Write-Host "  $_" }
if ($GameDir.Count -lt 2) { Write-Warning "Only one edition of the game is available. The plugin is not checked against the other one." }

# ---------------------------------------------------------------- plugin
Step "Building the plugin"
# %3B: a ";" in the folder's name would end the setting.
$firstGame = $GameDir[0].Replace('%', '%25').Replace(';', '%3B')
Invoke-Dotnet @('build', (Join-Path $root 'src\TPHJapanese.Plugin\TPHJapanese.Plugin.csproj'), '-c', 'Release', "-p:TPHGameDir=$firstGame")

Step "Checking the plugin against the game"
Invoke-Checked $gameCheck (@('check', $pluginDll, (Join-Path $bepinexDir 'BepInEx\core'), (Join-Path $root 'translation\ja\Code.json')) + $GameDir)

# ---------------------------------------------------------------- payload
Step "Assembling the payload"
# Own texts contain more than ASCII: the byte order mark and the line ends are for the preview of the Explorer
# and the Notepad of older Windows versions.
function Copy-Text([string]$Source, [string]$Target) {
    $text = [System.IO.File]::ReadAllText($Source) -replace '\r?\n', "`r`n"
    [System.IO.File]::WriteAllText($Target, $text, [System.Text.UTF8Encoding]::new($true))
}
$license = Join-Path $root 'LICENSE'
$notices = Join-Path $root 'docs\THIRD-PARTY-NOTICES.txt'
$pluginDir = Join-Path $payloadDir 'BepInEx\plugins\TPHJapanese'
New-Item -ItemType Directory -Force (Join-Path $pluginDir 'fonts') | Out-Null
New-Item -ItemType Directory -Force (Join-Path $payloadDir 'BepInEx\core') | Out-Null
foreach ($f in 'winhttp.dll', 'doorstop_config.ini', '.doorstop_version') {
    Copy-Item (Join-Path $bepinexDir $f) $payloadDir
}
Copy-Item (Join-Path $bepinexDir 'BepInEx\core\*') (Join-Path $payloadDir 'BepInEx\core')
Copy-Item $pluginDll $pluginDir
Copy-Item (Join-Path $downloads 'fonts\NotoSansJP-Bold.otf') (Join-Path $pluginDir 'fonts')
Copy-Item (Join-Path $downloads 'fonts\LICENSE-NotoSansCJK.txt') (Join-Path $pluginDir 'fonts\OFL.txt')
Copy-Text $license (Join-Path $pluginDir 'LICENSE.txt')
Copy-Text $notices (Join-Path $pluginDir 'THIRD-PARTY-NOTICES.txt')

$tsv = Join-Path $pluginDir 'translation_ja.tsv'
Invoke-Checked python @((Join-Path $root 'tools\build_runtime.py'), $tsv)
$entries = @(Get-Content $tsv -Encoding utf8 | Where-Object { $_ -and -not $_.StartsWith('#') }).Count
# Every character of the translations must exist in the bundled font (otherwise the game shows boxes).
Invoke-Checked python @((Join-Path $root 'tools\check_glyphs.py'), (Join-Path $downloads 'fonts\NotoSansJP-Bold.otf'))

$info = [ordered]@{
    patchVersion       = $patchVersion
    bepInExVersion     = $bepinexVersion
    translationEntries = $entries
    testedGameVersion  = $testedGameVersion
}
$info | ConvertTo-Json | Set-Content (Join-Path $payloadDir 'payload.json') -Encoding utf8NoBOM

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
function New-DeterministicZip {
    param([string]$SourceDir, [string]$ZipPath, [string]$Prefix = '')
    $fixedTime = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    $stream = [System.IO.File]::Open($ZipPath, [System.IO.FileMode]::CreateNew)
    try {
        $zip = [System.IO.Compression.ZipArchive]::new($stream, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            $files = Get-ChildItem $SourceDir -Recurse -File -Force |
                Sort-Object { $_.FullName.Substring($SourceDir.Length + 1).Replace('\', '/') } -Culture ([cultureinfo]::InvariantCulture)
            foreach ($file in $files) {
                $name = $Prefix + $file.FullName.Substring($SourceDir.Length + 1).Replace('\', '/')
                $entry = $zip.CreateEntry($name, [System.IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = $fixedTime
                $out = $entry.Open()
                try {
                    $in = [System.IO.File]::OpenRead($file.FullName)
                    try { $in.CopyTo($out) } finally { $in.Dispose() }
                } finally { $out.Dispose() }
            }
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }
}
New-DeterministicZip $payloadDir $payloadZip
Write-Host ("  payload.zip: {0:N0} bytes, {1:N0} translations" -f (Get-Item $payloadZip).Length, $entries)

# ---------------------------------------------------------------- patcher
Step "Publishing TPHJapanesePatcher.exe (self-contained, single file)"
$patcherProject = Join-Path $root 'src\TPHJapanesePatcher\TPHJapanesePatcher.csproj'
Invoke-Dotnet @('publish', $patcherProject, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true', '-p:DebugType=none', '-p:GenerateDocumentationFile=false',
    "-p:PayloadZip=$payloadZip", '-o', $publishDir)
$exe = Join-Path $publishDir 'TPHJapanesePatcher.exe'
if (-not (Test-Path $exe)) { throw "Publish did not produce $exe" }

# ---------------------------------------------------------------- dist
Step "Creating $distName.zip"
New-Item -ItemType Directory -Force (Join-Path $distDir 'licenses\source') | Out-Null
Copy-Item $exe $distDir
Copy-Text (Join-Path $root 'docs\README-dist.txt') (Join-Path $distDir 'README.txt')
Copy-Text $license (Join-Path $distDir 'LICENSE.txt')
Copy-Text $notices (Join-Path $distDir 'THIRD-PARTY-NOTICES.txt')
Copy-Item (Join-Path $downloads 'fonts\LICENSE-NotoSansCJK.txt') (Join-Path $distDir 'licenses\NotoSansJP-OFL.txt')
Copy-Item (Join-Path $downloads "source\UnityDoorstop-$doorstopVersion.zip") (Join-Path $distDir "licenses\source\UnityDoorstop-$doorstopVersion-source.zip")

# License files of the .NET runtime bundled into the executable.
$assets = Get-Content (Join-Path $root 'src\TPHJapanesePatcher\obj\project.assets.json') -Raw | ConvertFrom-Json
$runtimePacks = @{}
foreach ($fw in $assets.project.frameworks.PSObject.Properties) {
    foreach ($dl in @($fw.Value.downloadDependencies)) {
        # Only the runtimes compiled into the executable (not ASP.NET Core, which is downloaded but unused).
        if ($dl -and $dl.name -in @('Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64')) {
            $runtimePacks[$dl.name] = ($dl.version -replace '[\[\]\s]', '').Split(',')[0]
        }
    }
}
if ($runtimePacks.Count -ne 2) { throw "The .NET runtime packs of the executable were not found in project.assets.json (needed for their licenses)." }
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
foreach ($pack in $runtimePacks.Keys) {
    $packDir = Join-Path $nugetRoot ("{0}\{1}" -f $pack.ToLowerInvariant(), $runtimePacks[$pack])
    $short = if ($pack -like 'Microsoft.WindowsDesktop*') { 'dotnet-windowsdesktop' } else { 'dotnet-runtime' }
    foreach ($name in 'LICENSE.TXT', 'LICENSE', 'THIRD-PARTY-NOTICES.TXT') {
        $src = Join-Path $packDir $name
        if (Test-Path $src) {
            $target = if ($name -like 'THIRD*') { "$short-THIRD-PARTY-NOTICES.txt" } else { "$short-LICENSE.txt" }
            Copy-Item $src (Join-Path $distDir "licenses\$target")
        }
    }
    if (-not (Test-Path (Join-Path $distDir "licenses\$short-LICENSE.txt"))) { throw "No license file found in $packDir." }
    Write-Host "  bundled $pack $($runtimePacks[$pack])"
}
# Microsoft's own terms for the parts of the runtime that become part of a single-file program.
$dotnetRoot = ([string](Invoke-Checked dotnet @('msbuild', $patcherProject, '-nologo', '-getProperty:NetCoreRoot'))).Trim()
$libraryLicense = Join-Path $dotnetRoot 'LICENSE.txt'
if (-not (Test-Path -LiteralPath $libraryLicense) -or (Get-Content -LiteralPath $libraryLicense -Raw) -notmatch 'MICROSOFT \.NET LIBRARY') {
    throw "The Microsoft .NET Library license was not found: $libraryLicense"
}
Copy-Item -LiteralPath $libraryLicense (Join-Path $distDir 'licenses\dotnet-library-LICENSE.txt')

New-DeterministicZip $distDir $distZip "$distName/"
$hash = (Get-FileHash $distZip -Algorithm SHA256).Hash
Set-Content -Path "$distZip.sha256" -Value "$hash  $distName.zip" -Encoding ascii
Write-Host ("`nDone: {0} ({1:N1} MB)`nSHA-256: {2}" -f $distZip, ((Get-Item $distZip).Length / 1MB), $hash) -ForegroundColor Green
