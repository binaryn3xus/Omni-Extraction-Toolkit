param(
    [string]$GamePath,
    [string]$OutputDir = "GameSource",
    [string]$DecompilerPath,
    [switch]$IncludeFirstpass,
    [switch]$Force
)

# R.E.P.O. Game Source Extractor
# Quickly decompiles the latest game assemblies into /GameSource using dnSpy.Console.exe (or ilspycmd).
# Usage:
#   .\ExtractGameSource.ps1
#   .\ExtractGameSource.ps1 -Force
#   .\ExtractGameSource.ps1 -IncludeFirstpass
#   .\ExtractGameSource.ps1 -GamePath "D:\SteamLibrary\steamapps\common\REPO"

$ErrorActionPreference = "Stop"

function Resolve-GamePath {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        return $ExplicitPath
    }

    # Try reading <GamePath> from OmniExtractionToolkit.csproj
    $csprojPath = Join-Path $PSScriptRoot "OmniExtractionToolkit\OmniExtractionToolkit.csproj"
    if (Test-Path $csprojPath) {
        [xml]$csproj = Get-Content $csprojPath
        $projGamePath = ($csproj.Project.PropertyGroup.GamePath | Where-Object { $_ } | Select-Object -First 1)
        if ($projGamePath -and (Test-Path $projGamePath)) {
            return $projGamePath
        }
    }

    # Common Steam locations
    $candidates = @(
        "C:\Program Files (x86)\Steam\steamapps\common\REPO",
        "C:\Program Files\Steam\steamapps\common\REPO",
        "D:\SteamLibrary\steamapps\common\REPO",
        "E:\SteamLibrary\steamapps\common\REPO",
        "F:\SteamLibrary\steamapps\common\REPO"
    )
    foreach ($candidate in $candidates) {
        if (Test-Path (Join-Path $candidate "REPO_Data\Managed\Assembly-CSharp.dll")) {
            return $candidate
        }
    }

    return $null
}

function Resolve-Decompiler {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (-not (Test-Path $ExplicitPath)) {
            throw "Specified decompiler not found at: $ExplicitPath"
        }
        $type = if ($ExplicitPath -like "*ilspycmd*") { "ilspycmd" } else { "dnspy" }
        return @{ Type = $type; Path = $ExplicitPath }
    }

    # 1. dnSpy.Console.exe on PATH
    $cmd = Get-Command "dnSpy.Console.exe" -ErrorAction SilentlyContinue
    if ($cmd) {
        return @{ Type = "dnspy"; Path = $cmd.Source }
    }

    # 2. Next to dnSpy.exe on PATH
    $dnSpyGui = Get-Command "dnSpy.exe" -ErrorAction SilentlyContinue
    if ($dnSpyGui) {
        $consoleSibling = Join-Path (Split-Path $dnSpyGui.Source -Parent) "dnSpy.Console.exe"
        if (Test-Path $consoleSibling) {
            return @{ Type = "dnspy"; Path = $consoleSibling }
        }
    }

    # 3. WinGet package directory for dnSpyEx
    $wingetPkgRoot = Join-Path $env:LOCALAPPDATA "Microsoft\WinGet\Packages"
    if (Test-Path $wingetPkgRoot) {
        $found = Get-ChildItem -Path $wingetPkgRoot -Filter "dnSpy.Console.exe" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found) {
            return @{ Type = "dnspy"; Path = $found.FullName }
        }
    }

    # 4. Fallback to ilspycmd if installed
    $ilspy = Get-Command "ilspycmd" -ErrorAction SilentlyContinue
    if ($ilspy) {
        return @{ Type = "ilspycmd"; Path = $ilspy.Source }
    }

    return $null
}

Write-Host "================================================" -ForegroundColor Cyan
Write-Host "      R.E.P.O. Game Source Extractor            " -ForegroundColor Cyan
Write-Host "================================================" -ForegroundColor Cyan

# 1. Locate game installation
$resolvedGamePath = Resolve-GamePath -ExplicitPath $GamePath
if (-not $resolvedGamePath) {
    Write-Error "Could not locate R.E.P.O. installation. Pass -GamePath <path> or update <GamePath> in OmniExtractionToolkit.csproj."
    exit 1
}

$managedDir = Join-Path $resolvedGamePath "REPO_Data\Managed"
$assemblyPath = Join-Path $managedDir "Assembly-CSharp.dll"
if (-not (Test-Path $assemblyPath)) {
    Write-Error "Assembly-CSharp.dll not found at: $assemblyPath"
    exit 1
}

$assembliesToExtract = @($assemblyPath)
if ($IncludeFirstpass) {
    $firstpassPath = Join-Path $managedDir "Assembly-CSharp-firstpass.dll"
    if (Test-Path $firstpassPath) {
        $assembliesToExtract += $firstpassPath
    } else {
        Write-Warning "Assembly-CSharp-firstpass.dll not found; continuing with Assembly-CSharp.dll only."
    }
}

# 2. Locate decompiler
$decompiler = Resolve-Decompiler -ExplicitPath $DecompilerPath
if (-not $decompiler) {
    Write-Error @"
No supported CLI decompiler found!
Install one of the following:
  - dnSpyEx (via WinGet): winget install dnSpyEx.dnSpy
  - ILSpy CLI (via dotnet): dotnet tool install -g ilspycmd
"@
    exit 1
}

# 3. Check metadata to skip redundant extraction unless -Force
$resolvedOutputDir = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $PSScriptRoot $OutputDir }
$metaPath = Join-Path $resolvedOutputDir ".extract-meta.json"

$dllInfo = Get-Item $assemblyPath
$dllHash = (Get-FileHash -Path $assemblyPath -Algorithm SHA256).Hash
$unityPlayerDll = Join-Path $resolvedGamePath "UnityPlayer.dll"
$unityVersion = if (Test-Path $unityPlayerDll) { (Get-Item $unityPlayerDll).VersionInfo.FileVersion } else { "Unknown" }

Write-Host "Game Path   : $resolvedGamePath" -ForegroundColor Gray
Write-Host "Assembly    : $($dllInfo.Name) ($([math]::Round($dllInfo.Length / 1MB, 2)) MB, Modified $($dllInfo.LastWriteTime))" -ForegroundColor Gray
Write-Host "Unity Ver   : $unityVersion" -ForegroundColor Gray
Write-Host "Decompiler  : $($decompiler.Type) ($($decompiler.Path))" -ForegroundColor Gray
Write-Host "Output Dir  : $resolvedOutputDir" -ForegroundColor Gray

if (-not $Force -and (Test-Path $metaPath)) {
    try {
        $existingMeta = Get-Content $metaPath -Raw | ConvertFrom-Json
        $sameFirstpass = ([bool]$existingMeta.includeFirstpass -eq [bool]$IncludeFirstpass)
        if ($existingMeta.sha256 -eq $dllHash -and $sameFirstpass) {
            Write-Host "`nGameSource is already up to date with the installed Assembly-CSharp.dll!" -ForegroundColor Green
            Write-Host "Use -Force to re-decompile anyway." -ForegroundColor DarkGray
            exit 0
        }
    } catch {
        # Ignore malformed metadata and proceed with extraction
    }
}

# 4. Clean output directory
Write-Host "`nCleaning $resolvedOutputDir..." -ForegroundColor Yellow
if (Test-Path $resolvedOutputDir) {
    Remove-Item -Path $resolvedOutputDir -Recurse -Force
}
New-Item -ItemType Directory -Path $resolvedOutputDir -Force | Out-Null

# 5. Decompile
$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
Write-Host "Decompiling $($assembliesToExtract.Count) assembly(ies)..." -ForegroundColor Yellow

if ($decompiler.Type -eq "dnspy") {
    $argsList = @(
        "--asm-path", $managedDir,
        "--no-gac",
        "--sdk-project",
        "-o", $resolvedOutputDir
    ) + $assembliesToExtract

    & $decompiler.Path @argsList
    if ($LASTEXITCODE -ne 0) {
        Write-Error "dnSpy.Console.exe failed with exit code $LASTEXITCODE."
        exit $LASTEXITCODE
    }
} elseif ($decompiler.Type -eq "ilspycmd") {
    foreach ($asm in $assembliesToExtract) {
        $asmName = [System.IO.Path]::GetFileNameWithoutExtension($asm)
        $subOut = Join-Path $resolvedOutputDir $asmName
        New-Item -ItemType Directory -Path $subOut -Force | Out-Null
        & $decompiler.Path -p -r $managedDir -o $subOut $asm
        if ($LASTEXITCODE -ne 0) {
            Write-Error "ilspycmd failed on $asmName with exit code $LASTEXITCODE."
            exit $LASTEXITCODE
        }
    }
}

$stopwatch.Stop()

# 6. Write metadata stamp
$meta = [ordered]@{
    extractedAt      = (Get-Date).ToString("o")
    gamePath         = $resolvedGamePath
    assemblyLastWrite = $dllInfo.LastWriteTime.ToString("o")
    assemblyBytes    = $dllInfo.Length
    sha256           = $dllHash
    unityVersion     = $unityVersion
    decompiler       = $decompiler.Type
    includeFirstpass = [bool]$IncludeFirstpass
}
$meta | ConvertTo-Json -Depth 3 | Set-Content -Path $metaPath -Encoding UTF8

$fileCount = (Get-ChildItem -Path $resolvedOutputDir -Filter "*.cs" -Recurse -File).Count
Write-Host "`n================================================" -ForegroundColor Green
Write-Host "Extraction Complete in $([math]::Round($stopwatch.Elapsed.TotalSeconds, 1))s!" -ForegroundColor Green
Write-Host "Decompiled $fileCount C# source files into $resolvedOutputDir" -ForegroundColor Green
Write-Host "================================================" -ForegroundColor Green
