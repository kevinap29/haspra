param(
    [string]$Version = $(if ($env:HASPRA_VERSION) { $env:HASPRA_VERSION } else { 'latest' }),
    [string]$InstallDir = $(if ($env:HASPRA_INSTALL_DIR) { $env:HASPRA_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA 'Haspra\bin' }),
    [string]$Repo = $(if ($env:HASPRA_REPO) { $env:HASPRA_REPO } else { 'kevinap29/haspra' })
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Assert-TrustedHttpsUrl {
    param(
        [string]$Url,
        [string[]]$AllowedHosts
    )

    if ([string]::IsNullOrWhiteSpace($Url)) {
        throw 'Download URL is empty.'
    }

    $uri = $null
    if (-not [Uri]::TryCreate($Url, [UriKind]::Absolute, [ref]$uri)) {
        throw "Invalid download URL '$Url'."
    }

    if ($uri.Scheme -ne 'https') {
        throw "Untrusted URL scheme '$($uri.Scheme)' for '$Url'. HTTPS is required."
    }

    if (-not [string]::IsNullOrEmpty($uri.UserInfo)) {
        throw "Untrusted URL containing userinfo for '$Url'."
    }

    if (-not $uri.IsDefaultPort) {
        throw "Untrusted non-default port '$($uri.Port)' for '$Url'."
    }

    if ($AllowedHosts -notcontains $uri.Host.ToLowerInvariant()) {
        throw "Untrusted download host '$($uri.Host)' for '$Url'."
    }
}

function Assert-TrustedGitHubUrl {
    param([string]$Url)

    Assert-TrustedHttpsUrl -Url $Url -AllowedHosts @(
        'github.com',
        'api.github.com',
        'objects.githubusercontent.com',
        'release-assets.githubusercontent.com'
    )
}

function Assert-TrustedCdnDownloadUrl {
    param([string]$Url)

    Assert-TrustedHttpsUrl -Url $Url -AllowedHosts @(
        'objects.githubusercontent.com',
        'release-assets.githubusercontent.com',
        'github.com'
    )
}

function Resolve-GitHubToken {
    $candidates = @(
        $env:HASPRA_GITHUB_TOKEN,
        $env:GITHUB_TOKEN,
        $env:GH_TOKEN
    )

    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrEmpty($candidate)) {
            continue
        }

        if ($candidate -match '[\x00-\x1F\x7F]') {
            throw 'GitHub token contains invalid control characters.'
        }

        $trimmed = $candidate.Trim()
        if (-not [string]::IsNullOrEmpty($trimmed)) {
            return $trimmed
        }
    }

    return $null
}

function Get-HttpStatusCodeFromException {
    param([System.Exception]$Exception)

    $current = $Exception
    while ($current) {
        $respProp = $current.PSObject.Properties['Response']
        if ($respProp -and $respProp.Value) {
            $statusProp = $respProp.Value.PSObject.Properties['StatusCode']
            if ($statusProp -and $null -ne $statusProp.Value) {
                return [int]$statusProp.Value
            }
        }
        $current = $current.InnerException
    }

    return $null
}

function Invoke-GitHubReleaseAssetDownload {
    param(
        [pscustomobject]$Asset,
        [string]$OutFile,
        [string]$GitHubToken,
        [string]$Repo
    )

    if ([string]::IsNullOrEmpty($GitHubToken)) {
        $downloadUrl = $Asset.browser_download_url
        Assert-TrustedGitHubUrl -Url $downloadUrl
        Invoke-WebRequest -Uri $downloadUrl -OutFile $OutFile -Headers @{ 'User-Agent' = 'haspra-installer' } -UseBasicParsing
        return
    }

    if ([string]::IsNullOrWhiteSpace($Asset.url)) {
        throw "Release asset '$($Asset.name)' is missing an API 'url' required for authenticated download."
    }
    $assetApiUrl = $Asset.url
    Assert-TrustedHttpsUrl -Url $assetApiUrl -AllowedHosts @('api.github.com')

    $request = [System.Net.HttpWebRequest][System.Net.WebRequest]::Create($assetApiUrl)
    $request.Method = 'GET'
    $request.AllowAutoRedirect = $false
    $request.UserAgent = 'haspra-installer'
    $request.Accept = 'application/octet-stream'
    $request.Headers['Authorization'] = "Bearer $GitHubToken"
    $request.Headers['X-GitHub-Api-Version'] = '2022-11-28'

    $response = $null
    $redirectLocation = $null
    try {
        try {
            $response = [System.Net.HttpWebResponse]$request.GetResponse()
        }
        catch [System.Net.WebException] {
            if ($_.Exception.Response) {
                $response = [System.Net.HttpWebResponse]$_.Exception.Response
            }
            else {
                throw
            }
        }

        $statusCode = [int]$response.StatusCode
        if ($statusCode -in @(301, 302, 303, 307, 308)) {
            $redirectLocation = $response.Headers['Location']
            if ([string]::IsNullOrWhiteSpace($redirectLocation)) {
                throw "GitHub API returned HTTP $statusCode without a Location header for '$assetApiUrl'."
            }
            Assert-TrustedCdnDownloadUrl -Url $redirectLocation
        }
        elseif ($statusCode -eq 200) {
            $responseStream = $response.GetResponseStream()
            try {
                $fileStream = [System.IO.File]::Create($OutFile)
                try {
                    $responseStream.CopyTo($fileStream)
                }
                finally {
                    $fileStream.Dispose()
                }
            }
            finally {
                if ($responseStream) {
                    $responseStream.Dispose()
                }
            }
        }
        elseif ($statusCode -eq 404) {
            throw "Release asset not found (HTTP 404) at '$assetApiUrl'. Hint: Verify that your GitHub token has access to '$Repo' with 'Contents: Read-only' permission and that a release is published."
        }
        elseif ($statusCode -eq 401 -or $statusCode -eq 403) {
            throw "GitHub API rejected authentication while downloading release asset (HTTP $statusCode). Verify that your HASPRA_GITHUB_TOKEN / GITHUB_TOKEN / GH_TOKEN is valid and has 'Contents: Read-only' permission on '$Repo'."
        }
        else {
            throw "Failed to download release asset from '$assetApiUrl' (HTTP $statusCode)."
        }
    }
    finally {
        if ($response) {
            $response.Dispose()
        }
    }

    if ($redirectLocation) {
        Invoke-WebRequest -Uri $redirectLocation -OutFile $OutFile -Headers @{ 'User-Agent' = 'haspra-installer' } -UseBasicParsing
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

$githubToken = Resolve-GitHubToken

$apiHeaders = @{
    'User-Agent'           = 'haspra-installer'
    'Accept'               = 'application/vnd.github+json'
    'X-GitHub-Api-Version' = '2022-11-28'
}
if ($githubToken) {
    $apiHeaders['Authorization'] = "Bearer $githubToken"
}

$apiUrl = if ([string]::IsNullOrWhiteSpace($Version) -or $Version -eq 'latest') {
    "https://api.github.com/repos/$Repo/releases/latest"
}
else {
    "https://api.github.com/repos/$Repo/releases/tags/$Version"
}

Write-Host "Fetching release metadata from $apiUrl ..." -ForegroundColor Cyan
try {
    $release = Invoke-RestMethod -Uri $apiUrl -Headers $apiHeaders
}
catch {
    $statusCode = Get-HttpStatusCodeFromException -Exception $_.Exception
    if ($statusCode -eq 404 -and -not $githubToken) {
        throw "Release not found (HTTP 404) at '$apiUrl'. If '$Repo' is a private repository, set HASPRA_GITHUB_TOKEN, GITHUB_TOKEN, or GH_TOKEN (Fine-Grained PAT with Contents: Read-only)."
    }
    if ($statusCode -eq 404 -and $githubToken) {
        throw "Release not found (HTTP 404) at '$apiUrl'. Hint: Verify that your GitHub token has access to '$Repo' with 'Contents: Read-only' permission and that a release is published."
    }
    if (($statusCode -eq 401 -or $statusCode -eq 403) -and $githubToken) {
        throw "GitHub API rejected authentication (HTTP $statusCode). Verify that your HASPRA_GITHUB_TOKEN / GITHUB_TOKEN / GH_TOKEN is valid and has 'Contents: Read-only' permission on '$Repo'."
    }
    if ($statusCode) {
        throw "Failed to fetch release metadata from '$apiUrl' (HTTP $statusCode)."
    }
    throw
}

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

$tempDir = Join-Path $env:TEMP ("haspra-install-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tempDir | Out-Null

$wasDaemonRunning = $false

try {
    $zipPath = Join-Path $tempDir $assetName
    $sumsPath = Join-Path $tempDir $sumsName
    $stageDir = Join-Path $tempDir 'stage'

    Write-Host "Downloading $assetName ($tagName)..." -ForegroundColor Cyan
    Invoke-GitHubReleaseAssetDownload -Asset $zipAsset -OutFile $zipPath -GitHubToken $githubToken -Repo $Repo
    Invoke-GitHubReleaseAssetDownload -Asset $sumsAsset -OutFile $sumsPath -GitHubToken $githubToken -Repo $Repo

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
