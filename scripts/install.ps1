param(
    [string]$Version = $(if ($env:HASPRA_VERSION) { $env:HASPRA_VERSION } else { 'latest' }),
    [string]$InstallDir = $(if ($env:HASPRA_INSTALL_DIR) { $env:HASPRA_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA 'Haspra\bin' }),
    [string]$Repo = $(if ($env:HASPRA_REPO) { $env:HASPRA_REPO } else { 'kevinap29/haspra' })
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Assert-TrustedGitHubUrl {
    param([string]$Url)

    if ([string]::IsNullOrWhiteSpace($Url)) {
        throw 'Download URL is empty.'
    }

    $uri = [Uri]$Url
    if ($uri.Scheme -ne 'https') {
        throw "Untrusted URL scheme '$($uri.Scheme)' for '$Url'. HTTPS is required."
    }

    $trustedHosts = @(
        'github.com',
        'objects.githubusercontent.com',
        'release-assets.githubusercontent.com'
    )
    if ($trustedHosts -notcontains $uri.Host.ToLowerInvariant()) {
        throw "Untrusted download host '$($uri.Host)' for '$Url'."
    }
}

function Invoke-SchtasksSafe {
    param([string[]]$Arguments)

    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & schtasks.exe @Arguments 2>&1
        $code = $LASTEXITCODE
        return [PSCustomObject]@{
            ExitCode = $code
            Output   = ($output | Out-String)
        }
    }
    finally {
        $ErrorActionPreference = $prevEap
    }
}

$headers = @{ 'User-Agent' = 'haspra-installer' }
$apiUrl = if ([string]::IsNullOrWhiteSpace($Version) -or $Version -eq 'latest') {
    "https://api.github.com/repos/$Repo/releases/latest"
}
else {
    "https://api.github.com/repos/$Repo/releases/tags/$Version"
}

Write-Host "Fetching release metadata from $apiUrl ..." -ForegroundColor Cyan
$release = Invoke-RestMethod -Uri $apiUrl -Headers $headers
$tagName = $release.tag_name
if ([string]::IsNullOrWhiteSpace($tagName)) {
    throw "Could not determine release tag from $apiUrl."
}

$assetName = 'haspra-win-x64.zip'
$sumsName = 'SHA256SUMS.txt'

$zipAsset = $release.assets | Where-Object { $_.name -eq $assetName } | Select-Object -First 1
$sumsAsset = $release.assets | Where-Object { $_.name -eq $sumsName } | Select-Object -First 1

if (-not $zipAsset) {
    throw "Release '$tagName' does not contain asset '$assetName'."
}
if (-not $sumsAsset) {
    throw "Release '$tagName' does not contain asset '$sumsName'."
}

$zipUrl = $zipAsset.browser_download_url
$sumsUrl = $sumsAsset.browser_download_url

Assert-TrustedGitHubUrl -Url $zipUrl
Assert-TrustedGitHubUrl -Url $sumsUrl

$tempDir = Join-Path $env:TEMP ("haspra-install-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tempDir | Out-Null

$wasDaemonRunning = $false

try {
    $zipPath = Join-Path $tempDir $assetName
    $sumsPath = Join-Path $tempDir $sumsName
    $stageDir = Join-Path $tempDir 'stage'

    Write-Host "Downloading $assetName ($tagName)..." -ForegroundColor Cyan
    Invoke-WebRequest -Uri $zipUrl -OutFile $zipPath -Headers $headers -UseBasicParsing
    Invoke-WebRequest -Uri $sumsUrl -OutFile $sumsPath -Headers $headers -UseBasicParsing

    $sumsContent = Get-Content -Path $sumsPath
    $expectedHash = $null
    foreach ($line in $sumsContent) {
        if ($line -match '^\s*([0-9a-fA-F]{64})\s+[\*\./]*haspra-win-x64\.zip\s*$') {
            $expectedHash = $Matches[1].ToLowerInvariant()
            break
        }
    }

    if ([string]::IsNullOrWhiteSpace($expectedHash)) {
        throw "SHA-256 checksum for '$assetName' was not found in '$sumsName'."
    }

    $actualHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $expectedHash) {
        throw "SHA-256 verification failed for '$assetName'! Expected '$expectedHash', got '$actualHash'."
    }
    Write-Host "SHA-256 verified: $actualHash" -ForegroundColor Green

    $targetExe = Join-Path $InstallDir 'haspra.exe'
    $isUpgrade = Test-Path $targetExe

    $queryRes = Invoke-SchtasksSafe -Arguments @('/Query', '/TN', 'HaspraDaemon', '/FO', 'CSV', '/NH')
    if ($queryRes.ExitCode -eq 0 -and $queryRes.Output -match '"Running"') {
        $wasDaemonRunning = $true
        Write-Host 'Stopping running HaspraDaemon scheduled task...' -ForegroundColor Yellow
        $null = Invoke-SchtasksSafe -Arguments @('/End', '/TN', 'HaspraDaemon')
        Start-Sleep -Seconds 2
    }

    New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
    Expand-Archive -Path $zipPath -DestinationPath $stageDir -Force

    $stagedExe = Join-Path $stageDir 'haspra.exe'
    if (-not (Test-Path $stagedExe)) {
        throw "Extracted archive did not contain 'haspra.exe'."
    }

    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

    if (Test-Path $targetExe) {
        $oldExe = "$targetExe.old"
        if (Test-Path $oldExe) {
            Remove-Item -Path $oldExe -Force -ErrorAction SilentlyContinue
        }
        try {
            Move-Item -Path $stagedExe -Destination $targetExe -Force
        }
        catch {
            Move-Item -Path $targetExe -Destination $oldExe -Force
            Move-Item -Path $stagedExe -Destination $targetExe -Force
        }
    }
    else {
        Move-Item -Path $stagedExe -Destination $targetExe -Force
    }

    $normalizedDir = $InstallDir.TrimEnd('\')
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    $userEntries = @()
    if (-not [string]::IsNullOrWhiteSpace($userPath)) {
        $userEntries = $userPath -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    }

    $inUserPath = $false
    foreach ($entry in $userEntries) {
        if ($entry.TrimEnd('\').Equals($normalizedDir, [StringComparison]::OrdinalIgnoreCase)) {
            $inUserPath = $true
            break
        }
    }

    if (-not $inUserPath) {
        $newUserPath = if ($userEntries.Count -gt 0) { ($userEntries + $InstallDir) -join ';' } else { $InstallDir }
        [Environment]::SetEnvironmentVariable('Path', $newUserPath, 'User')
        Write-Host "Added '$InstallDir' to User PATH." -ForegroundColor Green
    }

    $sessionEntries = ($env:Path -split ';') | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    $inSessionPath = $false
    foreach ($entry in $sessionEntries) {
        if ($entry.TrimEnd('\').Equals($normalizedDir, [StringComparison]::OrdinalIgnoreCase)) {
            $inSessionPath = $true
            break
        }
    }

    if (-not $inSessionPath) {
        $env:Path = "$InstallDir;$env:Path"
    }

    if ($wasDaemonRunning) {
        Write-Host 'Restarting HaspraDaemon scheduled task...' -ForegroundColor Cyan
        $runRes = Invoke-SchtasksSafe -Arguments @('/Run', '/TN', 'HaspraDaemon')
        if ($runRes.ExitCode -ne 0) {
            Write-Warning "Failed to restart HaspraDaemon automatically: $($runRes.Output.Trim())"
        }
    }

    Write-Host ''
    Write-Host "Installed Haspra $tagName to $targetExe" -ForegroundColor Green
    if ($isUpgrade) {
        Write-Host 'Next step: haspra --version' -ForegroundColor Cyan
    }
    else {
        Write-Host 'Next step: haspra setup' -ForegroundColor Cyan
    }
}
finally {
    if (Test-Path $tempDir) {
        Remove-Item -Path $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
