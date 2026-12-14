[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    # OAuth client id GGG registered for this app (public client). Leave empty to ship without account import.
    [string]$PoeApiClientId = "",
    [string]$PoeApiRedirectUri = "",
    [string]$PoeApiContact = ""
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$overlayDir = Split-Path -Parent $scriptDir
$repoRoot = Split-Path -Parent $overlayDir
$csproj = Join-Path $overlayDir "PoB2Overlay\PoB2Overlay.csproj"
$distRoot = Join-Path $overlayDir "dist"
$stageDir = Join-Path $distRoot "PoB2Overlay-win-x64"
$zipPath = Join-Path $distRoot "PoB2Overlay-win-x64.zip"

if (Test-Path $stageDir) { Remove-Item -Recurse -Force $stageDir }
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

Write-Host "[1/5] Publishing self-contained win-x64 app..."
$publishArgs = @($csproj, "-c", $Configuration, "-r", "win-x64", "--self-contained", "true", "-o", $stageDir, "--nologo")
if ($PoeApiClientId) { $publishArgs += "-p:PoeApiClientId=$PoeApiClientId" }
if ($PoeApiRedirectUri) { $publishArgs += "-p:PoeApiRedirectUri=$PoeApiRedirectUri" }
if ($PoeApiContact) { $publishArgs += "-p:PoeApiContact=$PoeApiContact" }
dotnet publish @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Get-ChildItem -Path $stageDir -File | Where-Object {
    $_.Extension.ToLowerInvariant() -in @(".pdb", ".xml")
} | Remove-Item -Force

Write-Host "[2/5] Staging minimal headless PoB2 src/..."
$pobStage = Join-Path $stageDir "pob2"
$srcDest = Join-Path $pobStage "src"
$rtDest = Join-Path $pobStage "runtime"
New-Item -ItemType Directory -Force -Path $srcDest, $rtDest | Out-Null

$manifestSrc = Join-Path $repoRoot "manifest.xml"
if (Test-Path $manifestSrc) {
    Copy-Item $manifestSrc -Destination (Join-Path $pobStage "manifest.xml") -Force
}

$srcRoot = Join-Path $repoRoot "src"
Get-ChildItem -Path $srcRoot -File | Where-Object {
    $_.Extension -in @(".lua", ".xml", ".txt", ".json")
} | ForEach-Object {
    Copy-Item $_.FullName -Destination (Join-Path $srcDest $_.Name) -Force
}

$excludedAssetExts = @(".png", ".dds", ".jpg", ".jpeg", ".webp", ".tga")

foreach ($dirName in @("Classes", "Modules", "Data")) {
    $fromDir = Join-Path $srcRoot $dirName
    $toDir = Join-Path $srcDest $dirName
    if (Test-Path $fromDir) {
        Get-ChildItem -Path $fromDir -Recurse -File | Where-Object {
            ($_.Name -notlike "*.dds.zst") -and ($_.Extension.ToLowerInvariant() -notin $excludedAssetExts)
        } | ForEach-Object {
            $rel = $_.FullName.Substring($fromDir.Length).TrimStart('\', '/')
            $targetFile = Join-Path $toDir $rel
            $targetParent = Split-Path -Parent $targetFile
            if (-not (Test-Path $targetParent)) {
                New-Item -ItemType Directory -Force -Path $targetParent | Out-Null
            }
            Copy-Item $_.FullName -Destination $targetFile -Force
        }
    }
}

$treeSrc = Join-Path $srcRoot "TreeData"
$treeDest = Join-Path $srcDest "TreeData"
if (Test-Path $treeSrc) {
    Get-ChildItem -Path $treeSrc -Recurse -File | Where-Object {
        ($_.Name -notlike "*.dds.zst") -and
        ($_.Name.ToLowerInvariant() -ne "tree.json") -and
        ($_.Extension.ToLowerInvariant() -notin $excludedAssetExts)
    } | ForEach-Object {
        $rel = $_.FullName.Substring($treeSrc.Length).TrimStart('\', '/')
        $targetFile = Join-Path $treeDest $rel
        $targetParent = Split-Path -Parent $targetFile
        if (-not (Test-Path $targetParent)) {
            New-Item -ItemType Directory -Force -Path $targetParent | Out-Null
        }
        Copy-Item $_.FullName -Destination $targetFile -Force
    }
}

Write-Host "[3/5] Staging headless runtime/ (stripping GUI binaries)..."
$rtRoot = Join-Path $repoRoot "runtime"
$guiFiles = @(
    "SimpleGraphic.dll",
    "glfw3.dll",
    "libGLESv2.dll",
    "libEGL.dll",
    "d3dcompiler_47.dll",
    "libwebpdecoder.dll",
    "Update.exe"
)

Get-ChildItem -Path $rtRoot -File | Where-Object {
    $name = $_.Name
    ($name -notlike "Path*Building*.exe") -and ($guiFiles -notcontains $name)
} | ForEach-Object {
    Copy-Item $_.FullName -Destination (Join-Path $rtDest $_.Name) -Force
}

$rtLuaSrc = Join-Path $rtRoot "lua"
if (Test-Path $rtLuaSrc) {
    Copy-Item -Recurse -Force $rtLuaSrc (Join-Path $rtDest "lua")
}

Write-Host "[4/5] Compressing $zipPath..."
Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $zipPath -CompressionLevel Optimal

Write-Host "[5/5] Running out-of-repo extraction smoke test..."
$smokeDir = Join-Path $env:TEMP ("PoB2Overlay_SmokeTest_" + [Guid]::NewGuid().ToString("N"))
$smokeLog = Join-Path $smokeDir "self-test.log"
try {
    Expand-Archive -Path $zipPath -DestinationPath $smokeDir -Force

    foreach ($forbidden in @("SimpleGraphic.dll", "libGLESv2.dll", "d3dcompiler_47.dll", "glfw3.dll")) {
        $found = Get-ChildItem -Path $smokeDir -Recurse -Filter $forbidden
        if ($found) {
            throw "Forbidden GUI binary '$forbidden' found in staged release zip!"
        }
    }

    $foundTextures = Get-ChildItem -Path $smokeDir -Recurse -Filter "*.dds.zst"
    if ($foundTextures) {
        throw "Forbidden GPU texture(s) (*.dds.zst) found in staged release zip ($($foundTextures.Count) files)!"
    }

    $exePath = Join-Path $smokeDir "PoB2Overlay.exe"
    if (-not (Test-Path $exePath)) {
        throw "Missing PoB2Overlay.exe inside extracted zip!"
    }

    $proc = Start-Process -FilePath $exePath -ArgumentList @("--headless-self-test", $smokeLog) -Wait -PassThru
    if ($proc.ExitCode -ne 0) {
        $logText = if (Test-Path $smokeLog) { Get-Content $smokeLog -Raw } else { "<no log>" }
        throw "Out-of-repo smoke test exited with $($proc.ExitCode): $logText"
    }

    if (-not (Test-Path $smokeLog)) {
        throw "Smoke test exited 0 but did not write $smokeLog"
    }
    $resultText = (Get-Content $smokeLog -Raw).Trim()
    if ($resultText -notmatch "^SELF_TEST_OK") {
        throw "Unexpected smoke test output: $resultText"
    }
    if ($resultText -match "version=\?") {
        throw "Smoke test reported unresolved PoB2 version ('version=?'): $resultText"
    }

    $zipSizeMb = [Math]::Round((Get-Item $zipPath).Length / 1MB, 2)
    if ($zipSizeMb -ge 120) {
        throw "Release archive size ($zipSizeMb MB) exceeded 120 MB budget!"
    }
    Write-Host "Smoke test PASSED: $resultText"
    Write-Host "Release archive ready: $zipPath ($zipSizeMb MB)"
}
finally {
    if (Test-Path $smokeDir) {
        Remove-Item -Recurse -Force $smokeDir
    }
}
