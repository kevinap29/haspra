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

function Get-JsonPropertyIgnoreCase {
    param(
        $Object,
        [string]$Name
    )

    if ($null -eq $Object -or $null -eq $Object.PSObject) {
        return $null
    }

    foreach ($prop in $Object.PSObject.Properties) {
        if ($prop.Name.Equals($Name, [StringComparison]::OrdinalIgnoreCase)) {
            return $prop.Value
        }
    }

    return $null
}

function Format-NormalizedHaspraVersion {
    param([string]$Raw)

    if ([string]::IsNullOrWhiteSpace($Raw)) {
        return $null
    }

    $text = $Raw.Trim()
    $plusIdx = $text.IndexOf('+')
    if ($plusIdx -ge 0) {
        $text = $text.Substring(0, $plusIdx)
    }
    if ($text.StartsWith('v', [StringComparison]::OrdinalIgnoreCase)) {
        $text = $text.Substring(1)
    }
    $text = $text.Trim()
    if ([string]::IsNullOrEmpty($text) -or $text -eq '0.0.0' -or $text -eq '0.0.0.0') {
        return $null
    }

    return $text
}

function Test-HaspraInstallDirBinaryPath {
    param(
        [string]$CandidatePath,
        [string]$ExpectedInstallDir
    )

    if ([string]::IsNullOrWhiteSpace($CandidatePath) -or [string]::IsNullOrWhiteSpace($ExpectedInstallDir)) {
        return $false
    }

    try {
        $trimmedCandidate = $CandidatePath.Trim()
        if ($trimmedCandidate.StartsWith('\\?\', [StringComparison]::Ordinal) -or
            $trimmedCandidate.StartsWith('\??\', [StringComparison]::Ordinal)) {
            $trimmedCandidate = $trimmedCandidate.Substring(4)
        }

        $normCandidate = [System.IO.Path]::GetFullPath($trimmedCandidate)
        $normExpectedDir = [System.IO.Path]::GetFullPath($ExpectedInstallDir.Trim())
        if ($normExpectedDir.Length -gt 3 -or ($normExpectedDir.Length -eq 3 -and $normExpectedDir[1] -ne ':')) {
            $normExpectedDir = $normExpectedDir.TrimEnd('\', '/')
        }

        $candidateDir = [System.IO.Path]::GetDirectoryName($normCandidate)
        if ([string]::IsNullOrWhiteSpace($candidateDir)) {
            return $false
        }
        if ($candidateDir.Length -gt 3 -or ($candidateDir.Length -eq 3 -and $candidateDir[1] -ne ':')) {
            $candidateDir = $candidateDir.TrimEnd('\', '/')
        }

        if (-not $candidateDir.Equals($normExpectedDir, [StringComparison]::OrdinalIgnoreCase)) {
            return $false
        }

        $fileName = [System.IO.Path]::GetFileName($normCandidate)
        if ($fileName.Equals('haspra.exe', [StringComparison]::OrdinalIgnoreCase) -or
            $fileName.Equals('haspra.exe.old', [StringComparison]::OrdinalIgnoreCase)) {
            return $true
        }

        if ($fileName.StartsWith('haspra.exe.', [StringComparison]::OrdinalIgnoreCase) -and
            $fileName.EndsWith('.old', [StringComparison]::OrdinalIgnoreCase) -and
            $fileName.Length -gt 15) {
            $middle = $fileName.Substring(11, $fileName.Length - 15)
            return (-not [string]::IsNullOrWhiteSpace($middle)) -and ($middle -ne '.')
        }

        return $false
    }
    catch {
        return $false
    }
}

function Get-RunningHaspraInstallDirProcesses {
    param([string]$TargetInstallDir)

    $matched = New-Object System.Collections.Generic.List[object]
    $hadAccessError = $false

    $allProcesses = Get-Process -ErrorAction SilentlyContinue
    foreach ($proc in $allProcesses) {
        try {
            if ($proc.Id -eq $PID) {
                continue
            }

            $procName = $proc.ProcessName
            if (-not ($procName.Equals('haspra', [StringComparison]::OrdinalIgnoreCase) -or
                      $procName.StartsWith('haspra.exe', [StringComparison]::OrdinalIgnoreCase))) {
                continue
            }

            $procPath = $null
            try {
                $mainModule = $proc.get_MainModule()
                if ($null -ne $mainModule) {
                    $procPath = $mainModule.FileName
                }
            }
            catch [System.InvalidOperationException] {
                continue
            }
            catch [System.ComponentModel.Win32Exception] {
                $hadAccessError = $true
                $errMsg = if ($_.Exception.InnerException) { $_.Exception.InnerException.Message } else { $_.Exception.Message }
                Write-Warning "Access denied inspecting running '$procName' process (PID $($proc.Id)): $errMsg. Re-run from an elevated PowerShell or stop the process manually."
                continue
            }
            catch {
                if ($_.Exception.InnerException -is [System.ComponentModel.Win32Exception]) {
                    $hadAccessError = $true
                    Write-Warning "Access denied inspecting running '$procName' process (PID $($proc.Id)): $($_.Exception.InnerException.Message). Re-run from an elevated PowerShell or stop the process manually."
                }
                continue
            }

            if (Test-HaspraInstallDirBinaryPath -CandidatePath $procPath -ExpectedInstallDir $TargetInstallDir) {
                $matched.Add([PSCustomObject]@{
                    Id   = $proc.Id
                    Path = $procPath
                }) | Out-Null
            }
        }
        finally {
            try { $proc.Dispose() } catch { }
        }
    }

    return [PSCustomObject]@{
        Processes      = $matched.ToArray()
        HadAccessError = $hadAccessError
    }
}

function Stop-HaspraInstallDirProcesses {
    param(
        [string]$TargetInstallDir,
        [int]$TimeoutSeconds = 5
    )

    $scan = Get-RunningHaspraInstallDirProcesses -TargetInstallDir $TargetInstallDir
    $hadFailure = $scan.HadAccessError
    $stoppedIds = New-Object System.Collections.Generic.List[int]

    foreach ($item in $scan.Processes) {
        try {
            Stop-Process -Id $item.Id -Force -ErrorAction Stop
            $stoppedIds.Add($item.Id) | Out-Null
        }
        catch {
            $stillExists = Get-Process -Id $item.Id -ErrorAction SilentlyContinue
            if ($null -ne $stillExists) {
                try { $stillExists.Dispose() } catch { }
                $hadFailure = $true
                Write-Warning "Failed to stop running Haspra process (PID $($item.Id), '$($item.Path)'): $($_.Exception.Message). Re-run from an elevated PowerShell or stop it manually."
            }
        }
    }

    if ($stoppedIds.Count -gt 0) {
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        while ([DateTime]::UtcNow -lt $deadline) {
            $stillAlive = $false
            foreach ($id in $stoppedIds) {
                $p = Get-Process -Id $id -ErrorAction SilentlyContinue
                if ($null -ne $p) {
                    $stillAlive = $true
                    try { $p.Dispose() } catch { }
                    break
                }
            }

            if (-not $stillAlive) {
                break
            }

            Start-Sleep -Milliseconds 150
        }

        foreach ($id in $stoppedIds) {
            $p = Get-Process -Id $id -ErrorAction SilentlyContinue
            if ($null -ne $p) {
                try { $p.Dispose() } catch { }
                $hadFailure = $true
                Write-Warning "Timed out waiting ${TimeoutSeconds}s for Haspra process (PID $id) to exit."
            }
        }
    }

    return [PSCustomObject]@{
        StoppedCount = $stoppedIds.Count
        HadFailure   = $hadFailure
    }
}

function Resolve-HaspraAdminProbeUrl {
    param([string]$DataDirOverride = $null)

    $defaultPort = 5101
    $dataDir = $null
    if (-not [string]::IsNullOrWhiteSpace($DataDirOverride)) {
        $dataDir = [System.IO.Path]::GetFullPath($DataDirOverride.Trim())
    }
    elseif (-not [string]::IsNullOrWhiteSpace($env:HASPRA_DATA_DIR)) {
        $dataDir = [System.IO.Path]::GetFullPath($env:HASPRA_DATA_DIR.Trim())
    }
    else {
        $localAppData = [Environment]::GetFolderPath('LocalApplicationData')
        if ([string]::IsNullOrWhiteSpace($localAppData)) {
            $localAppData = $env:LOCALAPPDATA
        }
        $dataDir = Join-Path $localAppData 'Haspra'
    }

    $configPath = Join-Path $dataDir 'config.json'
    $adminPort = $defaultPort
    $allowedHosts = $null

    if (Test-Path $configPath) {
        try {
            $rawJson = Get-Content -Path $configPath -Raw -Encoding UTF8
            $cfg = $rawJson | ConvertFrom-Json

            $rawPort = Get-JsonPropertyIgnoreCase -Object $cfg -Name 'AdminPort'
            $rawHosts = Get-JsonPropertyIgnoreCase -Object $cfg -Name 'AllowedAdminHosts'

            $nested = Get-JsonPropertyIgnoreCase -Object $cfg -Name 'Haspra'
            if ($null -ne $nested) {
                $nestedPort = Get-JsonPropertyIgnoreCase -Object $nested -Name 'AdminPort'
                if ($null -ne $nestedPort) {
                    $rawPort = $nestedPort
                }
                $nestedHosts = Get-JsonPropertyIgnoreCase -Object $nested -Name 'AllowedAdminHosts'
                if ($null -ne $nestedHosts) {
                    $rawHosts = $nestedHosts
                }
            }

            $parsedPort = 0
            if ($null -ne $rawPort -and
                [int]::TryParse($rawPort.ToString().Trim(), [ref]$parsedPort) -and
                $parsedPort -ge 1 -and $parsedPort -le 65535) {
                $adminPort = $parsedPort
            }

            if ($null -ne $rawHosts) {
                $allowedHosts = @($rawHosts)
            }
        }
        catch {
            $adminPort = $defaultPort
            $allowedHosts = $null
        }
    }

    $selectedHost = $null
    if ($null -ne $allowedHosts) {
        foreach ($entry in $allowedHosts) {
            if ($null -eq $entry) { continue }
            $text = $entry.ToString().Trim()
            if ([string]::IsNullOrWhiteSpace($text)) { continue }
            if ($text -match '[/\?#@\s\x00-\x1F]') { continue }

            $uri = $null
            if (-not [Uri]::TryCreate("http://$text", [UriKind]::Absolute, [ref]$uri)) { continue }
            if ($uri.AbsolutePath -ne '/' -or
                -not [string]::IsNullOrEmpty($uri.Query) -or
                -not [string]::IsNullOrEmpty($uri.Fragment) -or
                -not [string]::IsNullOrEmpty($uri.UserInfo)) {
                continue
            }

            $hostLower = $uri.Host.ToLowerInvariant()
            if ($hostLower -eq '127.0.0.1' -or $hostLower -eq 'localhost' -or $hostLower -eq '[::1]') {
                $hasExplicitPort = if ($text.StartsWith('[')) { $text -match '\]:\d+$' } else { $text -match ':\d+$' }
                if ($hasExplicitPort -and $uri.Port -eq $adminPort) {
                    $selectedHost = $hostLower
                    break
                }
                if ($null -eq $selectedHost) {
                    $selectedHost = $hostLower
                }
            }
        }
    }

    if ([string]::IsNullOrWhiteSpace($selectedHost)) {
        $selectedHost = '127.0.0.1'
    }

    return "http://${selectedHost}:${adminPort}"
}

function Invoke-LoopbackJsonGet {
    param(
        [string]$Url,
        [int]$TimeoutMs = 2000
    )

    $request = [System.Net.HttpWebRequest][System.Net.WebRequest]::Create($Url)
    $request.Method = 'GET'
    $request.AllowAutoRedirect = $false
    $request.Timeout = $TimeoutMs
    $request.ReadWriteTimeout = $TimeoutMs
    $request.UserAgent = 'haspra-installer'

    $response = $null
    try {
        try {
            $response = [System.Net.HttpWebResponse]$request.GetResponse()
        }
        catch [System.Net.WebException] {
            if ($_.Exception.Response) {
                $response = [System.Net.HttpWebResponse]$_.Exception.Response
            }
            else {
                return [PSCustomObject]@{
                    StatusCode = 0
                    Body       = $null
                    Error      = $_.Exception.Message
                }
            }
        }

        $statusCode = [int]$response.StatusCode
        $body = $null
        if ($statusCode -eq 200) {
            $maxProbeBytes = 1048576
            $stream = $response.GetResponseStream()
            try {
                $ms = New-Object System.IO.MemoryStream
                try {
                    $buffer = New-Object byte[] 8192
                    $totalRead = 0
                    while ($true) {
                        $bytesRead = $stream.Read($buffer, 0, $buffer.Length)
                        if ($bytesRead -le 0) {
                            break
                        }
                        $totalRead += $bytesRead
                        if ($totalRead -gt $maxProbeBytes) {
                            return [PSCustomObject]@{
                                StatusCode = $statusCode
                                Body       = $null
                                Error      = "Response from '$Url' exceeded maximum allowed size of $maxProbeBytes bytes."
                            }
                        }
                        $ms.Write($buffer, 0, $bytesRead)
                    }
                    $body = [System.Text.Encoding]::UTF8.GetString($ms.ToArray())
                }
                finally {
                    $ms.Dispose()
                }
            }
            finally {
                if ($stream) { $stream.Dispose() }
            }
        }

        return [PSCustomObject]@{
            StatusCode = $statusCode
            Body       = $body
            Error      = $null
        }
    }
    finally {
        if ($response) {
            $response.Dispose()
        }
    }
}

function Wait-HaspraDaemonVersion {
    param(
        [string]$ProbeBaseUrl,
        [string]$ExpectedVersion,
        [int]$TimeoutSeconds = 8,
        [int]$PollIntervalMs = 350
    )

    $normalizedExpected = Format-NormalizedHaspraVersion -Raw $ExpectedVersion
    $healthUrl = "$ProbeBaseUrl/admin/api/health"
    $stateUrl = "$ProbeBaseUrl/admin/api/state"
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $lastObserved = $null
    $lastError = $null

    while ($true) {
        $healthResp = Invoke-LoopbackJsonGet -Url $healthUrl -TimeoutMs 2000
        if ($healthResp.StatusCode -eq 200 -and -not [string]::IsNullOrWhiteSpace($healthResp.Body)) {
            $rawObserved = $null
            try {
                $healthObj = $healthResp.Body | ConvertFrom-Json
                $v = Get-JsonPropertyIgnoreCase -Object $healthObj -Name 'version'
                if ($null -ne $v) {
                    $rawObserved = $v.ToString()
                }
            }
            catch {
                $lastError = "Invalid JSON from ${healthUrl}: $($_.Exception.Message)"
            }

            if ([string]::IsNullOrWhiteSpace($rawObserved)) {
                $stateResp = Invoke-LoopbackJsonGet -Url $stateUrl -TimeoutMs 2000
                if ($stateResp.StatusCode -eq 200 -and -not [string]::IsNullOrWhiteSpace($stateResp.Body)) {
                    try {
                        $stateObj = $stateResp.Body | ConvertFrom-Json
                        $hostObj = Get-JsonPropertyIgnoreCase -Object $stateObj -Name 'host'
                        $hv = Get-JsonPropertyIgnoreCase -Object $hostObj -Name 'version'
                        if ($null -ne $hv) {
                            $rawObserved = $hv.ToString()
                        }
                    }
                    catch {
                        $lastError = "Invalid JSON from ${stateUrl}: $($_.Exception.Message)"
                    }
                }
            }

            $normalizedObserved = Format-NormalizedHaspraVersion -Raw $rawObserved
            if (-not [string]::IsNullOrWhiteSpace($normalizedObserved)) {
                $lastObserved = $normalizedObserved
                if ([string]::IsNullOrWhiteSpace($normalizedExpected) -or
                    $normalizedObserved.Equals($normalizedExpected, [StringComparison]::OrdinalIgnoreCase)) {
                    return [PSCustomObject]@{
                        Verified        = $true
                        ObservedVersion = "v$normalizedObserved"
                        ErrorMessage    = $null
                    }
                }

                $lastError = "Daemon on $ProbeBaseUrl is running v$normalizedObserved, expected v$normalizedExpected."
            }
            elseif ([string]::IsNullOrWhiteSpace($normalizedExpected)) {
                return [PSCustomObject]@{
                    Verified        = $true
                    ObservedVersion = $null
                    ErrorMessage    = $null
                }
            }
            else {
                $lastError = "Daemon on $ProbeBaseUrl responded HTTP 200 but did not report a version in /admin/api/health or /admin/api/state."
            }
        }
        elseif ($healthResp.StatusCode -gt 0) {
            $lastError = "GET $healthUrl returned HTTP $($healthResp.StatusCode)."
        }
        elseif (-not [string]::IsNullOrWhiteSpace($healthResp.Error)) {
            $lastError = "Could not reach ${healthUrl}: $($healthResp.Error)"
        }

        if ([DateTime]::UtcNow -ge $deadline) {
            break
        }

        Start-Sleep -Milliseconds $PollIntervalMs
    }

    if (-not [string]::IsNullOrWhiteSpace($lastObserved) -and -not [string]::IsNullOrWhiteSpace($normalizedExpected)) {
        return [PSCustomObject]@{
            Verified        = $false
            ObservedVersion = "v$lastObserved"
            ErrorMessage    = "Daemon version mismatch on ${ProbeBaseUrl}: running v$lastObserved, expected v$normalizedExpected. An older Haspra process may still be holding the Admin port; run 'haspra service restart'."
        }
    }

    return [PSCustomObject]@{
        Verified        = $false
        ObservedVersion = $null
        ErrorMessage    = "Timed out after ${TimeoutSeconds}s verifying Haspra daemon at $ProbeBaseUrl. $lastError"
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
    $hasDaemonTask = ($queryRes.ExitCode -eq 0)
    $taskReportsRunning = $hasDaemonTask -and ($queryRes.Output -match '"Running"')
    $runningBeforeSwap = Get-RunningHaspraInstallDirProcesses -TargetInstallDir $InstallDir
    $hasOrphanInInstallDir = ($runningBeforeSwap.Processes.Count -gt 0)

    if ($hasDaemonTask -and ($taskReportsRunning -or $hasOrphanInInstallDir -or $runningBeforeSwap.HadAccessError)) {
        $wasDaemonRunning = $true
        Write-Host 'Stopping running HaspraDaemon scheduled task and daemon process...' -ForegroundColor Yellow
        $null = Invoke-SchtasksSafe -Arguments @('/End', '/TN', 'HaspraDaemon')
        Start-Sleep -Milliseconds 500
        $stopRes = Stop-HaspraInstallDirProcesses -TargetInstallDir $InstallDir -TimeoutSeconds 5
        if ($stopRes.HadFailure) {
            Write-Warning 'Some existing Haspra processes could not be stopped cleanly before upgrade. The upgraded daemon may fail to bind its ports.'
        }
    }
    elseif ($hasOrphanInInstallDir) {
        Write-Host "Stopping running Haspra process(es) in '$InstallDir' before upgrade..." -ForegroundColor Yellow
        $stopRes = Stop-HaspraInstallDirProcesses -TargetInstallDir $InstallDir -TimeoutSeconds 5
        if ($stopRes.HadFailure) {
            Write-Warning 'Some existing Haspra processes could not be stopped cleanly before upgrade.'
        }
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
            if (Test-Path $oldExe) {
                $oldExe = "$targetExe.$([Guid]::NewGuid().ToString('N')).old"
            }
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
        else {
            $probeUrl = Resolve-HaspraAdminProbeUrl
            $verifyRes = Wait-HaspraDaemonVersion -ProbeBaseUrl $probeUrl -ExpectedVersion $tagName -TimeoutSeconds 8
            if ($verifyRes.Verified) {
                if (-not [string]::IsNullOrWhiteSpace($verifyRes.ObservedVersion)) {
                    Write-Host "Restarted HaspraDaemon (verified running $($verifyRes.ObservedVersion))." -ForegroundColor Green
                }
                else {
                    Write-Host 'Restarted HaspraDaemon (verified healthy).' -ForegroundColor Green
                }
            }
            else {
                Write-Warning "HaspraDaemon restart verification failed: $($verifyRes.ErrorMessage)"
            }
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
