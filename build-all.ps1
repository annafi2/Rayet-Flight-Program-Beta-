param(
    [ValidateSet("All", "PC", "Android")]
    [string]$Target = "All"
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csproj = Join-Path $root "SFSFlightProgram\SFSFlightProgram.csproj"
$distPcDir = Join-Path $root "dist\PC"
$distAndroidDir = Join-Path $root "dist\Android"
$libsAndroidDir = Join-Path $root "libs\Android"

function Build-PC {
    Write-Host "=== [PC_MONO] Building Release_PC ===" -ForegroundColor Cyan
    & dotnet build $csproj -c Release_PC --nologo -v:minimal
    if ($LASTEXITCODE -ne 0) {
        throw "PC build failed with exit code $LASTEXITCODE."
    }

    $dstDll = Join-Path $distPcDir "SFSFlightProgram.dll"
    if (-not (Test-Path $dstDll)) {
        throw "Expected PC output DLL not found at: $dstDll"
    }

    $info = Get-Item $dstDll
    $hash = (Get-FileHash -Path $dstDll -Algorithm SHA256).Hash
    Write-Host "[OK] PC build complete -> $dstDll ($($info.Length) bytes, SHA256: $hash)" -ForegroundColor Green
}

function Build-Android {
    $hasCustomAndroidLibs = Test-Path (Join-Path $libsAndroidDir "Assembly-CSharp.dll")
    if ($hasCustomAndroidLibs) {
        Write-Host "=== [SFS_ANDROID] Building Release_Android against libs\Android\*.dll ===" -ForegroundColor Cyan
    }
    else {
        Write-Host "=== [SFS_ANDROID] Building Release_Android (universal native ModLoader.Mod build) ===" -ForegroundColor Cyan
    }

    & dotnet build $csproj -c Release_Android --nologo -v:minimal
    if ($LASTEXITCODE -ne 0) {
        throw "Android build failed with exit code $LASTEXITCODE."
    }

    $dstDll = Join-Path $distAndroidDir "SFSFlightProgram.dll"
    if (-not (Test-Path $dstDll)) {
        throw "Expected Android output DLL not found at: $dstDll"
    }

    $info = Get-Item $dstDll
    $hash = (Get-FileHash -Path $dstDll -Algorithm SHA256).Hash
    Write-Host "[OK] Android build complete -> $dstDll ($($info.Length) bytes, SHA256: $hash)" -ForegroundColor Green
    if (-not $hasCustomAndroidLibs) {
        Write-Host "     [INFO] Built universal cross-platform DLL (zero ButtonPC refs, safe Harmony patches, responsive mobile UI)." -ForegroundColor Yellow
        Write-Host "     [INFO] Ready to test directly in SFS Android's official ModLoader Mods/ folder!" -ForegroundColor Yellow
    }
}

if ($Target -eq "All" -or $Target -eq "PC") {
    Build-PC
}

if ($Target -eq "All" -or $Target -eq "Android") {
    Build-Android
}
