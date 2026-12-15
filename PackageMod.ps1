param(
    [Alias("b")]
    [switch]$Build,
    [Alias("p")]
    [switch]$Publish,
    [string]$Token,
    [switch]$SkipValidate
)

# Omni-Extraction Toolkit Packaging & Publishing Script
# Creates a Thunderstore-ready .zip file and optionally publishes directly to Thunderstore via tcli.
# Usage:
#   .\PackageMod.ps1 -Build
#   .\PackageMod.ps1 -Build -Publish
#   .\PackageMod.ps1 -Publish

$ErrorActionPreference = "Stop"

$projectDir = "OmniExtractionToolkit"
$projectFile = "$projectDir/OmniExtractionToolkit.csproj"
$buildDir = "$projectDir/bin/Debug/net48"
$distDir = "dist"
$manifestPath = "$projectDir/manifest.json"
$tomlPath = "$projectDir/thunderstore.toml"
$tokenFile = Join-Path $PSScriptRoot ".thunderstore-token"

# 1. Build if requested
if ($Build.IsPresent) {
    Write-Host "--- Building Project ---" -ForegroundColor Yellow
    dotnet build $projectFile
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Build failed! Aborting packaging."
        exit $LASTEXITCODE
    }
} else {
    Write-Host "--- Skipping Build (Use -Build to compile) ---" -ForegroundColor Gray
}

# 2. Validate offline before packaging/publishing (when ValidateMod.ps1 is present)
$validatorScript = Join-Path $PSScriptRoot "ValidateMod.ps1"
if (-not $SkipValidate -and ($Publish.IsPresent -or $Build.IsPresent) -and (Test-Path $validatorScript)) {
    Write-Host "--- Running Offline Mod Validator ---" -ForegroundColor Yellow
    & $validatorScript
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Offline validation failed! Fix errors above (or pass -SkipValidate to override)."
        exit $LASTEXITCODE
    }
}

# 3. Read version from manifest.json
if (Test-Path $manifestPath) {
    $manifest = Get-Content $manifestPath | ConvertFrom-Json
    $version = $manifest.version_number
    $modName = $manifest.name
} else {
    Write-Error "manifest.json not found!"
    exit 1
}

$zipName = "${modName}_v${version}.zip"

Write-Host "--- Packaging $modName v$version ---" -ForegroundColor Cyan

# 4. Clean and create staging directory
if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
New-Item -ItemType Directory -Path "$distDir/plugins" | Out-Null

# 5. Copy files
Write-Host "Copying assets..."
Copy-Item "$projectDir/manifest.json" -Destination $distDir
Copy-Item "$projectDir/README.md" -Destination $distDir
if (Test-Path "$projectDir/icon.png") {
    Copy-Item "$projectDir/icon.png" -Destination $distDir
} else {
    Write-Warning "icon.png not found in $projectDir!"
}

Write-Host "Copying DLL..."
$dllPath = "$buildDir/OmniExtractionToolkit.dll"
if (Test-Path $dllPath) {
    Copy-Item $dllPath -Destination "$distDir/plugins"
} else {
    Write-Error "DLL not found at $dllPath! Did you build the project?"
    exit 1
}

# 6. Create ZIP
if (Test-Path $zipName) { Remove-Item $zipName -Force }
Write-Host "Creating $zipName..." -ForegroundColor Green
Compress-Archive -Path "$distDir/*" -DestinationPath $zipName

# 7. Cleanup
Remove-Item $distDir -Recurse -Force

Write-Host "--- Packaging Complete! ---" -ForegroundColor Cyan
Write-Host "Package created: $zipName"

# 8. Publish to Thunderstore if requested
if ($Publish.IsPresent) {
    Write-Host "`n--- Publishing $modName v$version to Thunderstore ---" -ForegroundColor Cyan

    if (-not (Get-Command "tcli" -ErrorAction SilentlyContinue)) {
        Write-Error "tcli is not installed! Install it once with: dotnet tool install -g tcli"
        exit 1
    }

    if (-not (Test-Path $tomlPath)) {
        Write-Error "thunderstore.toml not found at: $tomlPath"
        exit 1
    }

    # Keep thunderstore.toml versionNumber synced with manifest.json
    $tomlContent = Get-Content $tomlPath -Raw
    $updatedToml = [regex]::Replace($tomlContent, '(?m)^versionNumber\s*=\s*"[^"]*"', "versionNumber = `"$version`"")
    if ($updatedToml -ne $tomlContent) {
        Set-Content -Path $tomlPath -Value $updatedToml -NoNewline
    }

    # Resolve Thunderstore auth token: -Token -> env vars -> local gitignored .thunderstore-token -> prompt
    $authToken = $Token
    if ([string]::IsNullOrWhiteSpace($authToken)) { $authToken = $env:TCLI_AUTH_TOKEN }
    if ([string]::IsNullOrWhiteSpace($authToken)) { $authToken = $env:THUNDERSTORE_AUTH_TOKEN }
    if ([string]::IsNullOrWhiteSpace($authToken) -and (Test-Path $tokenFile)) {
        $authToken = (Get-Content $tokenFile -Raw).Trim()
    }
    if ([string]::IsNullOrWhiteSpace($authToken)) {
        $secToken = Read-Host "Enter your Thunderstore Service Account token (will not echo)" -AsSecureString
        $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($secToken)
        try {
            $authToken = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr).Trim()
        } finally {
            [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
        }
        if ([string]::IsNullOrWhiteSpace($authToken)) {
            Write-Error "No Thunderstore token provided. Aborting publish."
            exit 1
        }
        $saveChoice = Read-Host "Save token locally in gitignored '.thunderstore-token' for future publishes? (y/N)"
        if ($saveChoice -match '^[Yy]') {
            Set-Content -Path $tokenFile -Value $authToken -NoNewline
            Write-Host "Token saved to .thunderstore-token (gitignored)." -ForegroundColor Gray
        }
    }

    tcli publish --config-path $tomlPath --file $zipName --token $authToken
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Thunderstore publish failed with exit code $LASTEXITCODE."
        exit $LASTEXITCODE
    }

    Write-Host "`n--- Published $modName v$version to Thunderstore! ---" -ForegroundColor Green
}
