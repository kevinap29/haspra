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

function Resolve-HaspraDataDirectory {
    param([string]$DataDirOverride = $null)

    if (-not [string]::IsNullOrWhiteSpace($DataDirOverride)) {
        return [System.IO.Path]::GetFullPath($DataDirOverride.Trim())
    }
    if (-not [string]::IsNullOrWhiteSpace($env:HASPRA_DATA_DIR)) {
        return [System.IO.Path]::GetFullPath($env:HASPRA_DATA_DIR.Trim())
    }

    $localAppData = [Environment]::GetFolderPath('LocalApplicationData')
    if ([string]::IsNullOrWhiteSpace($localAppData)) {
        $localAppData = $env:LOCALAPPDATA
    }
    return [System.IO.Path]::GetFullPath((Join-Path $localAppData 'Haspra'))
}

function Get-HaspraShutdownEventName {
    param([string]$DataDir = $null)

    $resolvedDir = Resolve-HaspraDataDirectory -DataDirOverride $DataDir
    $normalized = [System.IO.Path]::GetFullPath($resolvedDir).TrimEnd([char[]]@('\', '/')).ToUpperInvariant()
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($normalized)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha.ComputeHash($bytes)
    }
    finally {
        $sha.Dispose()
    }

    $hex16 = ([System.BitConverter]::ToString($hashBytes).Replace('-', '').ToLowerInvariant()).Substring(0, 16)
    return "Local\Haspra.Daemon.Shutdown.$hex16"
}

function Test-HaspraShutdownEventOpen {
    param([string]$EventName)

    $evt = $null
    try {
        if ([System.Threading.EventWaitHandle]::TryOpenExisting($EventName, [ref]$evt)) {
            return $true
        }
        return $false
    }
    catch {
        return $false
    }
    finally {
        if ($null -ne $evt) {
            try { $evt.Dispose() } catch { }
        }
    }
}

function Resolve-HaspraAdminProbeUrl {
    param([string]$DataDirOverride = $null)

    $defaultPort = 5101
    $dataDir = Resolve-HaspraDataDirectory -DataDirOverride $DataDirOverride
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

function Stop-HaspraDaemonGracefully {
    param(
        [bool]$HasDaemonTask = $false,
        [int]$TimeoutSeconds = 6,
        [int]$PollIntervalMs = 200
    )

    $eventName = Get-HaspraShutdownEventName
    $probeUrl = Resolve-HaspraAdminProbeUrl
    $healthUrl = "$probeUrl/admin/api/health"
    $signaled = $false

    $evt = $null
    try {
        if ([System.Threading.EventWaitHandle]::TryOpenExisting($eventName, [ref]$evt)) {
            $null = $evt.Set()
            $signaled = $true
        }
    }
    catch {
        $signaled = $false
    }
    finally {
        if ($null -ne $evt) {
            try { $evt.Dispose() } catch { }
        }
    }

    if ($signaled) {
        Write-Host 'Signaled running Haspra daemon for cooperative shutdown...' -ForegroundColor Yellow
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        while ($true) {
            $handleOpen = Test-HaspraShutdownEventOpen -EventName $eventName
            $probeResp = Invoke-LoopbackJsonGet -Url $healthUrl -TimeoutMs 750
            $endpointDown = ($probeResp.StatusCode -eq 0)

            if ((-not $handleOpen) -and $endpointDown) {
                break
            }

            if ([DateTime]::UtcNow -ge $deadline) {
                break
            }

            Start-Sleep -Milliseconds $PollIntervalMs
        }
    }

    if ($HasDaemonTask) {
        $endRes = Invoke-SchtasksSafe -Arguments @('/End', '/TN', 'HaspraDaemon')
        if ($endRes.ExitCode -eq 0) {
            Start-Sleep -Milliseconds 500
        }
    }

    return $signaled
}

function Test-NeedsLegacyDaemonTaskMigration {
    param(
        [string]$TaskXml,
        [string]$ExpectedDaemonExe
    )

    if ([string]::IsNullOrWhiteSpace($TaskXml) -or [string]::IsNullOrWhiteSpace($ExpectedDaemonExe)) {
        return $false
    }

    # Windows schtasks.exe /Query /XML often prepends leading blank lines (\r\n) and/or BOM (\uFEFF).
    $trimmedXml = $TaskXml.Trim().TrimStart([char]0xFEFF).TrimStart()
    if ([string]::IsNullOrWhiteSpace($trimmedXml)) {
        return $false
    }

    try {
        $settings = New-Object System.Xml.XmlReaderSettings
        $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
        $settings.XmlResolver = $null

        $sr = New-Object System.IO.StringReader($trimmedXml)
        try {
            $xr = [System.Xml.XmlReader]::Create($sr, $settings)
            try {
                $doc = New-Object System.Xml.XmlDocument
                $doc.XmlResolver = $null
                $doc.Load($xr)
            }
            finally {
                $xr.Dispose()
            }
        }
        finally {
            $sr.Dispose()
        }

        $commandNode = $doc.SelectSingleNode('//*[local-name()="Exec"]/*[local-name()="Command"]')
        if ($null -eq $commandNode -or [string]::IsNullOrWhiteSpace($commandNode.InnerText)) {
            return $true
        }

        $commandText = $commandNode.InnerText.Trim().Trim('"')
        $expectedFull = [System.IO.Path]::GetFullPath($ExpectedDaemonExe.Trim().Trim('"'))
        $commandFull = $commandText
        try {
            $commandFull = [System.IO.Path]::GetFullPath($commandText)
        }
        catch {
            return $true
        }

        if (-not $commandFull.Equals($expectedFull, [StringComparison]::OrdinalIgnoreCase)) {
            return $true
        }

        $hiddenNode = $doc.SelectSingleNode('//*[local-name()="Settings"]/*[local-name()="Hidden"]')
        if ($null -ne $hiddenNode -and $hiddenNode.InnerText.Trim().Equals('true', [StringComparison]::OrdinalIgnoreCase)) {
            return $true
        }

        return $false
    }
    catch {
        return $false
    }
}

function Test-UnsafeArchiveEntryName {
    param([string]$EntryName)

    if ([string]::IsNullOrWhiteSpace($EntryName)) {
        return $true
    }
    if ($EntryName -match '[\x00-\x1F\x7F]') {
        return $true
    }
    if ($EntryName.StartsWith('/') -or $EntryName.StartsWith('\') -or [System.IO.Path]::IsPathRooted($EntryName)) {
        return $true
    }
    if ($EntryName.Contains(':')) {
        return $true
    }

    $segments = $EntryName -split '[/\\]'
    foreach ($seg in $segments) {
        if ($seg -eq '..') {
            return $true
        }
    }

    return $false
}

function Assert-SafeBundleInstallDir {
    param([string]$TargetDir)

    if ([string]::IsNullOrWhiteSpace($TargetDir)) {
        throw 'InstallDir cannot be empty.'
    }

    $fullDir = [System.IO.Path]::GetFullPath($TargetDir.Trim()).TrimEnd([char[]]@('\', '/'))
    $root = [System.IO.Path]::GetPathRoot($fullDir).TrimEnd([char[]]@('\', '/'))
    if ([string]::IsNullOrWhiteSpace($fullDir) -or $fullDir.Equals($root, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to install Haspra bundle into root directory '$TargetDir'."
    }

    $windowsDir = [Environment]::GetFolderPath('Windows')
    if (-not [string]::IsNullOrWhiteSpace($windowsDir)) {
        $normWin = [System.IO.Path]::GetFullPath($windowsDir).TrimEnd([char[]]@('\', '/'))
        if ($fullDir.Equals($normWin, [StringComparison]::OrdinalIgnoreCase) -or
            $fullDir.StartsWith("$normWin\", [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to install Haspra bundle into Windows system directory '$TargetDir'."
        }
    }

    $protectedExact = @(
        [Environment]::GetFolderPath('System'),
        [Environment]::GetFolderPath('SystemX86'),
        [Environment]::GetFolderPath('ProgramFiles'),
        [Environment]::GetFolderPath('ProgramFilesX86'),
        [Environment]::GetFolderPath('CommonApplicationData'),
        [Environment]::GetFolderPath('UserProfile'),
        [Environment]::GetFolderPath('LocalApplicationData'),
        [Environment]::GetFolderPath('ApplicationData'),
        [Environment]::GetFolderPath('Desktop'),
        [Environment]::GetFolderPath('MyDocuments')
    )
    foreach ($protected in $protectedExact) {
        if ([string]::IsNullOrWhiteSpace($protected)) { continue }
        $normProtected = [System.IO.Path]::GetFullPath($protected).TrimEnd([char[]]@('\', '/'))
        if ($fullDir.Equals($normProtected, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to install Haspra bundle into protected directory '$TargetDir'. Use a dedicated subdirectory such as '$env:LOCALAPPDATA\Haspra\bin'."
        }
    }
}

function Expand-HaspraBundleZipSafe {
    param(
        [string]$ZipPath,
        [string]$DestinationDir
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $maxEntries = 1000
    $maxExtractedBytes = [int64](500L * 1024L * 1024L)
    $manifestFileName = '.haspra-bundle-manifest.json'

    New-Item -ItemType Directory -Force -Path $DestinationDir | Out-Null
    $fullDestRoot = [System.IO.Path]::GetFullPath($DestinationDir)
    $fullDestRootWithSep = if ($fullDestRoot.EndsWith('\')) { $fullDestRoot } else { "$fullDestRoot\" }

    $archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        if ($archive.Entries.Count -eq 0) {
            throw 'Bundle archive is empty.'
        }
        if ($archive.Entries.Count -gt $maxEntries) {
            throw "Bundle archive rejected: entry count ($($archive.Entries.Count)) exceeds limit ($maxEntries)."
        }

        $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        $fileEntries = New-Object System.Collections.Generic.List[object]
        $hasCliExe = $false
        $hasDaemonExe = $false
        $declaredBytes = [int64]0

        foreach ($entry in $archive.Entries) {
            if (Test-UnsafeArchiveEntryName -EntryName $entry.FullName) {
                throw "Bundle archive rejected by Zip-Slip guard: unsafe entry '$($entry.FullName)'."
            }

            $unixMode = (([int64]$entry.ExternalAttributes) -shr 16) -band 0xF000
            if ($unixMode -eq 0xA000) {
                throw "Bundle archive rejected: symbolic link entry '$($entry.FullName)' is not permitted."
            }

            $isDir = $entry.FullName.EndsWith('/') -or $entry.FullName.EndsWith('\')
            $normalized = $entry.FullName.Replace('\', '/')
            while ($normalized.StartsWith('./', [StringComparison]::Ordinal)) {
                $normalized = $normalized.Substring(2)
            }
            $normalized = $normalized.TrimEnd('/')

            if ([string]::IsNullOrWhiteSpace($normalized)) {
                if ($isDir) { continue }
                throw "Bundle archive rejected: empty entry '$($entry.FullName)'."
            }

            $firstSeg = ($normalized -split '/')[0]
            if ($normalized.Equals($manifestFileName, [StringComparison]::OrdinalIgnoreCase) -or
                $firstSeg.StartsWith('.old-', [StringComparison]::OrdinalIgnoreCase) -or
                $firstSeg.StartsWith('.staging-', [StringComparison]::OrdinalIgnoreCase)) {
                throw "Bundle archive rejected: reserved entry '$($entry.FullName)'."
            }

            foreach ($seg in ($normalized -split '/')) {
                if ([string]::IsNullOrEmpty($seg) -or $seg -eq '.' -or $seg -eq '..') {
                    throw "Bundle archive rejected: invalid path segment in '$($entry.FullName)'."
                }
            }

            if ($isDir) {
                if ($normalized.Equals('haspra.exe', [StringComparison]::OrdinalIgnoreCase) -or
                    $normalized.Equals('haspraw.exe', [StringComparison]::OrdinalIgnoreCase)) {
                    throw "Bundle archive entry '$($entry.FullName)' is a directory, expected executable."
                }
                continue
            }

            if (-not $seen.Add($normalized)) {
                throw "Bundle archive contains duplicate entry '$normalized'."
            }

            if ($entry.Length -lt 0 -or ($declaredBytes + $entry.Length) -gt $maxExtractedBytes) {
                throw "Bundle archive rejected: uncompressed size exceeds limit ($maxExtractedBytes bytes)."
            }
            $declaredBytes += $entry.Length

            if ($normalized.Equals('haspra.exe', [StringComparison]::OrdinalIgnoreCase)) {
                $hasCliExe = $true
            }
            elseif ($normalized.Equals('haspraw.exe', [StringComparison]::OrdinalIgnoreCase)) {
                $hasDaemonExe = $true
            }

            $fileEntries.Add([PSCustomObject]@{
                Entry      = $entry
                Normalized = $normalized
            }) | Out-Null
        }

        if (-not $hasCliExe) {
            throw "Extracted bundle archive did not contain required 'haspra.exe'."
        }
        if (-not $hasDaemonExe) {
            throw "Extracted bundle archive did not contain required 'haspraw.exe'."
        }

        $totalWritten = [int64]0
        $manifestFiles = New-Object System.Collections.Generic.List[string]
        $buffer = New-Object byte[] 81920

        foreach ($item in $fileEntries) {
            $relOs = $item.Normalized.Replace('/', '\')
            $destPath = [System.IO.Path]::GetFullPath((Join-Path $fullDestRoot $relOs))
            if (-not $destPath.StartsWith($fullDestRootWithSep, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Bundle archive rejected by Zip-Slip guard: '$($item.Normalized)' escapes staging directory."
            }

            $parentDir = [System.IO.Path]::GetDirectoryName($destPath)
            if (-not [string]::IsNullOrWhiteSpace($parentDir)) {
                New-Item -ItemType Directory -Force -Path $parentDir | Out-Null
            }

            $inStream = $item.Entry.Open()
            try {
                $outStream = [System.IO.File]::Create($destPath)
                try {
                    while ($true) {
                        $read = $inStream.Read($buffer, 0, $buffer.Length)
                        if ($read -le 0) { break }
                        $totalWritten += $read
                        if ($totalWritten -gt $maxExtractedBytes) {
                            throw "Bundle archive rejected: extracted bytes exceeded limit ($maxExtractedBytes bytes)."
                        }
                        $outStream.Write($buffer, 0, $read)
                    }
                }
                finally {
                    $outStream.Dispose()
                }
            }
            finally {
                $inStream.Dispose()
            }

            $manifestFiles.Add($item.Normalized) | Out-Null
        }

        $sortedFiles = @($manifestFiles | Sort-Object)
        $manifestObj = [ordered]@{
            schemaVersion = 1
            files         = $sortedFiles
        }
        $manifestJson = $manifestObj | ConvertTo-Json -Depth 4
        $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
        [System.IO.File]::WriteAllText((Join-Path $fullDestRoot $manifestFileName), $manifestJson, $utf8NoBom)

        return $sortedFiles
    }
    finally {
        $archive.Dispose()
    }
}

function Read-HaspraBundleManifestFiles {
    param([string]$ManifestPath)

    if (-not (Test-Path $ManifestPath)) {
        return @()
    }

    try {
        $raw = Get-Content -Path $ManifestPath -Raw -Encoding UTF8
        $obj = $raw | ConvertFrom-Json
        $filesProp = Get-JsonPropertyIgnoreCase -Object $obj -Name 'files'
        if ($null -eq $filesProp) {
            return @()
        }

        $manifestFileName = '.haspra-bundle-manifest.json'
        $valid = New-Object System.Collections.Generic.List[string]
        foreach ($entry in @($filesProp)) {
            if ($null -eq $entry) { continue }
            $str = $entry.ToString().Trim()
            if (Test-UnsafeArchiveEntryName -EntryName $str) { continue }
            $norm = $str.Replace('\', '/')
            while ($norm.StartsWith('./', [StringComparison]::Ordinal)) {
                $norm = $norm.Substring(2)
            }
            $norm = $norm.TrimEnd('/')
            if ([string]::IsNullOrWhiteSpace($norm)) { continue }

            $segments = $norm -split '/'
            $badSegment = $false
            foreach ($seg in $segments) {
                if ([string]::IsNullOrEmpty($seg) -or $seg -eq '.' -or $seg -eq '..') {
                    $badSegment = $true
                    break
                }
            }
            if ($badSegment) { continue }

            $firstSeg = $segments[0]
            if ($norm.Equals($manifestFileName, [StringComparison]::OrdinalIgnoreCase) -or
                $firstSeg.StartsWith('.old-', [StringComparison]::OrdinalIgnoreCase) -or
                $firstSeg.StartsWith('.staging-', [StringComparison]::OrdinalIgnoreCase)) {
                continue
            }

            $valid.Add($norm) | Out-Null
        }
        return $valid.ToArray()
    }
    catch {
        return @()
    }
}

function Remove-DirectoryNoFollow {
    param([string]$Path)

    if ([string]::IsNullOrWhiteSpace($Path) -or (-not [System.IO.Directory]::Exists($Path))) {
        return
    }

    try {
        $rootAttrs = [System.IO.File]::GetAttributes($Path)
        if (($rootAttrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            # Never recurse into NTFS junctions or directory symlinks; unlink the reparse point itself.
            [System.IO.Directory]::Delete($Path, $false)
            return
        }

        $stack = New-Object System.Collections.Generic.Stack[string]
        $dirsToRemove = New-Object System.Collections.Generic.List[string]
        $stack.Push($Path)

        while ($stack.Count -gt 0) {
            $current = $stack.Pop()
            $dirsToRemove.Add($current) | Out-Null

            $entries = $null
            try {
                $entries = [System.IO.Directory]::GetFileSystemEntries($current)
            }
            catch {
                continue
            }

            foreach ($entry in $entries) {
                try {
                    $attrs = [System.IO.File]::GetAttributes($entry)
                    $isDir = (($attrs -band [System.IO.FileAttributes]::Directory) -ne 0)
                    $isReparse = (($attrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)

                    if ($isDir) {
                        if ($isReparse) {
                            [System.IO.Directory]::Delete($entry, $false)
                        }
                        else {
                            $stack.Push($entry)
                        }
                    }
                    else {
                        if ((-not $isReparse) -and (($attrs -band [System.IO.FileAttributes]::ReadOnly) -ne 0)) {
                            [System.IO.File]::SetAttributes($entry, ($attrs -band (-bnot [System.IO.FileAttributes]::ReadOnly)))
                        }
                        [System.IO.File]::Delete($entry)
                    }
                }
                catch { }
            }
        }

        for ($i = $dirsToRemove.Count - 1; $i -ge 0; $i--) {
            try {
                if ([System.IO.Directory]::Exists($dirsToRemove[$i])) {
                    [System.IO.Directory]::Delete($dirsToRemove[$i], $false)
                }
            }
            catch { }
        }
    }
    catch { }
}

function Remove-EmptyParentDirectories {
    param(
        [string]$RootDir,
        [string[]]$RelativePaths
    )

    if ([string]::IsNullOrWhiteSpace($RootDir) -or $null -eq $RelativePaths -or $RelativePaths.Count -eq 0) {
        return
    }

    $fullRoot = [System.IO.Path]::GetFullPath($RootDir).TrimEnd([char[]]@('\', '/'))
    $fullRootWithSep = "$fullRoot\"
    $candidateDirs = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)

    foreach ($rel in $RelativePaths) {
        if ([string]::IsNullOrWhiteSpace($rel)) { continue }
        $fullFile = [System.IO.Path]::GetFullPath((Join-Path $fullRoot ($rel.Replace('/', '\'))))
        $dir = [System.IO.Path]::GetDirectoryName($fullFile)
        while (-not [string]::IsNullOrWhiteSpace($dir) -and
               $dir.StartsWith($fullRootWithSep, [StringComparison]::OrdinalIgnoreCase)) {
            $null = $candidateDirs.Add($dir)
            $dir = [System.IO.Path]::GetDirectoryName($dir)
        }
    }

    $orderedDirs = @($candidateDirs | Sort-Object -Property Length -Descending)
    foreach ($dir in $orderedDirs) {
        try {
            if ([System.IO.Directory]::Exists($dir)) {
                $attrs = [System.IO.File]::GetAttributes($dir)
                if (($attrs -band [System.IO.FileAttributes]::ReparsePoint) -eq 0 -and
                    [System.IO.Directory]::GetFileSystemEntries($dir).Length -eq 0) {
                    [System.IO.Directory]::Delete($dir, $false)
                }
            }
        }
        catch { }
    }
}

function Invoke-AtomicBundleSwap {
    param(
        [string]$StagedDir,
        [string]$TargetDir,
        [string[]]$NewManifestFiles
    )

    Assert-SafeBundleInstallDir -TargetDir $TargetDir
    New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null

    $manifestFileName = '.haspra-bundle-manifest.json'
    $fullTarget = [System.IO.Path]::GetFullPath($TargetDir)
    $fullTargetWithSep = if ($fullTarget.EndsWith('\')) { $fullTarget } else { "$fullTarget\" }

    # Best-effort cleanup of stale backup files and directories from previous installs/updates
    foreach ($stalePattern in @('haspra.exe.old', 'haspra.exe.*.old')) {
        Get-ChildItem -Path $fullTarget -Filter $stalePattern -File -ErrorAction SilentlyContinue | ForEach-Object {
            try { Remove-Item -Path $_.FullName -Force -ErrorAction SilentlyContinue } catch { }
        }
    }
    foreach ($dirPattern in @('.old-*', '.staging-*')) {
        Get-ChildItem -Path $fullTarget -Filter $dirPattern -Directory -Force -ErrorAction SilentlyContinue | ForEach-Object {
            Remove-DirectoryNoFollow -Path $_.FullName
        }
    }

    $swapId = [Guid]::NewGuid().ToString('N').Substring(0, 12)
    $localStagingDir = Join-Path $fullTarget ".staging-$swapId"
    $backupDir = Join-Path $fullTarget ".old-$swapId"
    New-Item -ItemType Directory -Force -Path $localStagingDir | Out-Null
    New-Item -ItemType Directory -Force -Path $backupDir | Out-Null

    $movedToBackup = New-Object System.Collections.Generic.List[string]
    $movedToTarget = New-Object System.Collections.Generic.List[string]
    $swapped = $false

    try {
        $stagedEntries = @($NewManifestFiles) + @($manifestFileName)
        foreach ($rel in $stagedEntries) {
            $relOs = $rel.Replace('/', '\')
            $src = Join-Path $StagedDir $relOs
            $dst = Join-Path $localStagingDir $relOs
            $dstParent = [System.IO.Path]::GetDirectoryName($dst)
            if (-not [string]::IsNullOrWhiteSpace($dstParent)) {
                New-Item -ItemType Directory -Force -Path $dstParent | Out-Null
            }
            [System.IO.File]::Copy($src, $dst, $true)
        }

        $owned = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        $null = $owned.Add('haspra.exe')
        $null = $owned.Add('haspraw.exe')
        $null = $owned.Add($manifestFileName)

        $prevManifestFiles = Read-HaspraBundleManifestFiles -ManifestPath (Join-Path $fullTarget $manifestFileName)
        foreach ($rel in $prevManifestFiles) { $null = $owned.Add($rel) }
        foreach ($rel in $NewManifestFiles) { $null = $owned.Add($rel) }

        foreach ($rel in $owned) {
            $relOs = $rel.Replace('/', '\')
            $targetFile = [System.IO.Path]::GetFullPath((Join-Path $fullTarget $relOs))
            if (-not $targetFile.StartsWith($fullTargetWithSep, [StringComparison]::OrdinalIgnoreCase)) { continue }
            if (-not [System.IO.File]::Exists($targetFile)) { continue }

            $backupFile = [System.IO.Path]::GetFullPath((Join-Path $backupDir $relOs))
            $backupParent = [System.IO.Path]::GetDirectoryName($backupFile)
            if (-not [string]::IsNullOrWhiteSpace($backupParent)) {
                New-Item -ItemType Directory -Force -Path $backupParent | Out-Null
            }

            [System.IO.File]::Move($targetFile, $backupFile)
            $movedToBackup.Add($rel) | Out-Null
        }

        foreach ($rel in $stagedEntries) {
            $relOs = $rel.Replace('/', '\')
            $stagedFile = [System.IO.Path]::GetFullPath((Join-Path $localStagingDir $relOs))
            $targetFile = [System.IO.Path]::GetFullPath((Join-Path $fullTarget $relOs))
            $targetParent = [System.IO.Path]::GetDirectoryName($targetFile)
            if (-not [string]::IsNullOrWhiteSpace($targetParent)) {
                New-Item -ItemType Directory -Force -Path $targetParent | Out-Null
            }

            [System.IO.File]::Move($stagedFile, $targetFile)
            $movedToTarget.Add($rel) | Out-Null
        }

        Remove-EmptyParentDirectories -RootDir $fullTarget -RelativePaths $movedToBackup.ToArray()
        $swapped = $true
    }
    catch {
        for ($i = $movedToTarget.Count - 1; $i -ge 0; $i--) {
            $relOs = $movedToTarget[$i].Replace('/', '\')
            $targetFile = Join-Path $fullTarget $relOs
            $stagedFile = Join-Path $localStagingDir $relOs
            try {
                if ([System.IO.File]::Exists($targetFile)) {
                    $sp = [System.IO.Path]::GetDirectoryName($stagedFile)
                    if (-not [string]::IsNullOrWhiteSpace($sp)) { New-Item -ItemType Directory -Force -Path $sp | Out-Null }
                    [System.IO.File]::Move($targetFile, $stagedFile)
                }
            }
            catch {
                try { if ([System.IO.File]::Exists($targetFile)) { [System.IO.File]::Delete($targetFile) } } catch { }
            }
        }

        for ($i = $movedToBackup.Count - 1; $i -ge 0; $i--) {
            $relOs = $movedToBackup[$i].Replace('/', '\')
            $backupFile = Join-Path $backupDir $relOs
            $targetFile = Join-Path $fullTarget $relOs
            try {
                if ([System.IO.File]::Exists($backupFile)) {
                    $tp = [System.IO.Path]::GetDirectoryName($targetFile)
                    if (-not [string]::IsNullOrWhiteSpace($tp)) { New-Item -ItemType Directory -Force -Path $tp | Out-Null }
                    [System.IO.File]::Move($backupFile, $targetFile)
                }
            }
            catch { }
        }

        Remove-EmptyParentDirectories -RootDir $fullTarget -RelativePaths $movedToTarget.ToArray()
        throw "Atomic bundle swap into '$fullTarget' failed and was rolled back: $($_.Exception.Message)"
    }
    finally {
        Remove-DirectoryNoFollow -Path $localStagingDir
        if ($swapped) {
            Remove-DirectoryNoFollow -Path $backupDir
        }
        else {
            try {
                if ([System.IO.Directory]::Exists($backupDir) -and
                    [System.IO.Directory]::GetFileSystemEntries($backupDir).Length -eq 0) {
                    [System.IO.Directory]::Delete($backupDir, $false)
                }
            }
            catch { }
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
            ErrorMessage    = "Daemon version mismatch on ${ProbeBaseUrl}: running v$lastObserved, expected v$normalizedExpected. If an older Haspra version is still running, stop it once and re-run 'haspra service install'."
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

$assetName = 'haspra-win-x64-bundle.zip'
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
        if ($line -match '^\s*([0-9a-fA-F]{64})\s+[\*\./]*haspra-win-x64-bundle\.zip\s*$') {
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
    $expectedDaemonExe = Join-Path $InstallDir 'haspraw.exe'
    $isUpgrade = Test-Path $targetExe

    $queryRes = Invoke-SchtasksSafe -Arguments @('/Query', '/TN', 'HaspraDaemon', '/FO', 'CSV', '/NH')
    $hasDaemonTask = ($queryRes.ExitCode -eq 0)
    $taskReportsRunning = $hasDaemonTask -and ($queryRes.Output -match '"Running"')

    $taskXmlText = $null
    if ($hasDaemonTask) {
        $xmlRes = Invoke-SchtasksSafe -Arguments @('/Query', '/TN', 'HaspraDaemon', '/XML')
        if ($xmlRes.ExitCode -eq 0) {
            $taskXmlText = $xmlRes.Output
        }
    }

    $shutdownEventName = Get-HaspraShutdownEventName
    $probeUrl = Resolve-HaspraAdminProbeUrl
    $eventOpenBeforeSwap = Test-HaspraShutdownEventOpen -EventName $shutdownEventName
    $adminHealthyBeforeSwap = $false
    if ($hasDaemonTask -and (-not $taskReportsRunning) -and (-not $eventOpenBeforeSwap)) {
        $preProbe = Invoke-LoopbackJsonGet -Url "$probeUrl/admin/api/health" -TimeoutMs 750
        $adminHealthyBeforeSwap = ($preProbe.StatusCode -eq 200)
    }

    if ($hasDaemonTask -and ($taskReportsRunning -or $eventOpenBeforeSwap -or $adminHealthyBeforeSwap)) {
        $wasDaemonRunning = $true
        Write-Host 'Stopping running HaspraDaemon gracefully before upgrade...' -ForegroundColor Yellow
        $null = Stop-HaspraDaemonGracefully -HasDaemonTask $true
    }
    elseif ($eventOpenBeforeSwap) {
        Write-Host 'Stopping running Haspra daemon gracefully before upgrade...' -ForegroundColor Yellow
        $null = Stop-HaspraDaemonGracefully -HasDaemonTask $false
    }

    $manifestFiles = Expand-HaspraBundleZipSafe -ZipPath $zipPath -DestinationDir $stageDir
    Invoke-AtomicBundleSwap -StagedDir $stageDir -TargetDir $InstallDir -NewManifestFiles $manifestFiles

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

    $needsTaskMigration = $hasDaemonTask -and (Test-NeedsLegacyDaemonTaskMigration -TaskXml $taskXmlText -ExpectedDaemonExe $expectedDaemonExe)

    if ($needsTaskMigration) {
        Write-Host 'Migrating HaspraDaemon scheduled task to native haspraw.exe...' -ForegroundColor Cyan
        $prevEap = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            & $targetExe service install
            $migrateExit = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $prevEap
        }

        if ($migrateExit -ne 0) {
            Write-Warning "Failed to migrate HaspraDaemon scheduled task automatically (exit $migrateExit). Run 'haspra service install' manually."
        }
        else {
            $verifyRes = Wait-HaspraDaemonVersion -ProbeBaseUrl $probeUrl -ExpectedVersion $tagName -TimeoutSeconds 8
            if ($verifyRes.Verified) {
                if (-not [string]::IsNullOrWhiteSpace($verifyRes.ObservedVersion)) {
                    Write-Host "Migrated and started HaspraDaemon (verified running $($verifyRes.ObservedVersion))." -ForegroundColor Green
                }
                else {
                    Write-Host 'Migrated and started HaspraDaemon (verified healthy).' -ForegroundColor Green
                }
            }
            else {
                Write-Warning "HaspraDaemon verification after migration failed: $($verifyRes.ErrorMessage)"
            }
        }
    }
    elseif ($wasDaemonRunning) {
        Write-Host 'Restarting HaspraDaemon scheduled task...' -ForegroundColor Cyan
        $runRes = Invoke-SchtasksSafe -Arguments @('/Run', '/TN', 'HaspraDaemon')
        if ($runRes.ExitCode -ne 0) {
            Write-Warning "Failed to restart HaspraDaemon automatically: $($runRes.Output.Trim())"
        }
        else {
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
    Remove-DirectoryNoFollow -Path $tempDir
}
