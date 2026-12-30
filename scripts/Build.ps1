#Requires -Version 7.0
param(
    [string]$GameRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path

function Assert-Files([string]$root, [string[]]$files) {
    foreach ($file in $files) {
        $required = Join-Path $root $file
        if (!(Test-Path -LiteralPath $required -PathType Leaf)) {
            throw "Missing required package file: $required"
        }
    }
}

# 1. Validate language files (JSON syntax, non-empty string values, identical key sets).
$langFiles = @('Lang/en_us.json', 'Lang/zh_cn.json')
Assert-Files $projectRoot $langFiles
$enMap = Get-Content -LiteralPath (Join-Path $projectRoot 'Lang/en_us.json') -Raw | ConvertFrom-Json -AsHashtable
$zhMap = Get-Content -LiteralPath (Join-Path $projectRoot 'Lang/zh_cn.json') -Raw | ConvertFrom-Json -AsHashtable
if ($enMap.Count -eq 0 -or $zhMap.Count -eq 0) {
    throw 'Language files must not be empty.'
}
$enKeys = @($enMap.Keys | Sort-Object)
$zhKeys = @($zhMap.Keys | Sort-Object)
if (($enKeys -join "`n") -cne ($zhKeys -join "`n")) {
    $onlyEn = @($enKeys | Where-Object { $_ -notin $zhKeys })
    $onlyZh = @($zhKeys | Where-Object { $_ -notin $enKeys })
    throw "Language key mismatch. Only in en_us: [$($onlyEn -join ', ')]; Only in zh_cn: [$($onlyZh -join ', ')]"
}
foreach ($k in $enKeys) {
    if ($enMap[$k] -isnot [string] -or [string]::IsNullOrWhiteSpace($enMap[$k]) -or
        $zhMap[$k] -isnot [string] -or [string]::IsNullOrWhiteSpace($zhMap[$k])) {
        throw "Empty or non-string translation for key '$k'."
    }
}

# 2. Validate resourcepacks/default layout and loose PNG dimensions before compiling.
$packPath = 'resourcepacks/default'
$layoutRel = "$packPath/assets/modifyitemattributes/screens/workbench/workbench_gui.json"
$packFiles = @("$packPath/pack.json", $layoutRel)
Assert-Files $projectRoot $packFiles
$layout = (Get-Content -LiteralPath (Join-Path $projectRoot $layoutRel) -Raw | ConvertFrom-Json -AsHashtable).images
if ($layout -isnot [System.Collections.IDictionary] -or $layout.Count -eq 0) {
    throw "Missing images table in $layoutRel"
}
foreach ($entry in $layout.GetEnumerator()) {
    $frame = $entry.Value
    if ($frame.texture -isnot [string] -or $frame.texture -cnotmatch '\Amodifyitemattributes:(textures/gui/(?:[a-z0-9_-]+/)*[a-z0-9_-]+\.png)\z') {
        throw "Invalid texture path for '$($entry.Key)' in ${layoutRel}: $($frame.texture)"
    }
    $relTex = "$packPath/assets/modifyitemattributes/$($Matches[1])"
    $fullTex = Join-Path $projectRoot $relTex
    if (!(Test-Path -LiteralPath $fullTex -PathType Leaf)) {
        throw "Missing loose texture file: $relTex"
    }
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($fullTex))
    try {
        $header = $reader.ReadBytes(24)
        if ($header.Length -ne 24 -or [BitConverter]::ToString($header, 0, 8) -ne '89-50-4E-47-0D-0A-1A-0A' -or
            [Text.Encoding]::ASCII.GetString($header, 12, 4) -ne 'IHDR') {
            throw "Invalid PNG header: $relTex"
        }
        $w = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($header, 16))
        $h = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($header, 20))
        $r = $frame.srcRect
        if ($r.Count -ne 4 -or $r[0] -lt 0 -or $r[1] -lt 0 -or $r[2] -le 0 -or $r[3] -le 0 -or
            $r[0] + $r[2] -gt $w -or $r[1] + $r[3] -gt $h) {
            throw "Invalid srcRect [$($r -join ', ')] for '$($entry.Key)' in $relTex (${w}x${h})."
        }
    } finally {
        $reader.Dispose()
    }
    $packFiles += $relTex
}
$packFiles = @($packFiles | Sort-Object -Unique)
$requiredStaged = @('ModifyItemAttributes.dll', 'README.md') + $langFiles + $packFiles

# 3. Build into a clean staging folder under dist/ and verify tests.
$dist = Join-Path $projectRoot 'dist'
if ((Test-Path -LiteralPath $dist) -and ((Get-Item -LiteralPath $dist -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw "Refusing to build into a linked output directory: $dist"
}
[IO.Directory]::CreateDirectory($dist) | Out-Null
$packageDir = Join-Path $dist 'ModifyItemAttributes'
$stagingDir = Join-Path $dist ('.staging-' + [guid]::NewGuid().ToString('N'))
$stagedPackage = Join-Path $stagingDir 'ModifyItemAttributes'
$stagedDll = Join-Path $stagedPackage 'ModifyItemAttributes.dll'

try {
    & dotnet build (Join-Path $projectRoot 'src\ModifyItemAttributes\ModifyItemAttributes.csproj') -c Release -o $stagedPackage "-p:GameRoot=$GameRoot" --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Plugin build failed.' }

    Assert-Files $stagedPackage $requiredStaged

    & dotnet run --project (Join-Path $projectRoot 'tests\Smoke.csproj') -c Release "-p:GameRoot=$GameRoot"
    if ($LASTEXITCODE -ne 0) { throw 'Regression tests failed.' }

    # Remove SDK/debug sidecars from the distributable package.
    foreach ($sidecarName in @('ModifyItemAttributes.deps.json', 'ModifyItemAttributes.pdb', 'ModifyItemAttributes.xml')) {
        $sidecar = Join-Path $stagedPackage $sidecarName
        if (Test-Path -LiteralPath $sidecar -PathType Leaf) { Remove-Item -LiteralPath $sidecar -Force }
    }

    $version = (Get-Item -LiteralPath $stagedDll).VersionInfo.ProductVersion.Split('+')[0]
    $zipName = "ModifyItemAttributes-$version.zip"
    $zipPath = Join-Path $dist $zipName
    $checksumPath = "$zipPath.sha256"
    $stagedZip = Join-Path $stagingDir $zipName
    $stagedChecksum = "$stagedZip.sha256"

    # Archive the ModifyItemAttributes/ folder itself so users can drop it directly into BepInEx/plugins.
    Compress-Archive -LiteralPath $stagedPackage -DestinationPath $stagedZip
    $sha256 = (Get-FileHash -LiteralPath $stagedZip -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath $stagedChecksum -Value "$sha256  $zipName`n" -Encoding ascii -NoNewline

    foreach ($file in @($zipPath, $checksumPath)) {
        if (Test-Path -LiteralPath $file -PathType Container) { throw "Expected a file, not a directory: $file" }
    }
    if (Test-Path -LiteralPath $packageDir -PathType Container) {
        $previousPackage = Get-Item -LiteralPath $packageDir -Force
        if ($previousPackage.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Refusing to replace a linked package directory: $packageDir"
        }
        Remove-Item -LiteralPath $packageDir -Recurse -Force
    }
    Move-Item -LiteralPath $stagedPackage -Destination $packageDir
    [IO.File]::Move($stagedZip, $zipPath, $true)
    [IO.File]::Move($stagedChecksum, $checksumPath, $true)

    Write-Output "Package directory: $packageDir"
    Write-Output "Package archive: $zipPath"
    Write-Output "SHA-256: $sha256"
    Write-Output "Checksum file: $checksumPath"
} finally {
    if (Test-Path -LiteralPath $stagingDir -PathType Container) {
        Remove-Item -LiteralPath $stagingDir -Recurse -Force
    }
}
