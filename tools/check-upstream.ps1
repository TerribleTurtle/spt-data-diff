#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter()]
    [switch]$CheckOnly,

    [Parameter()]
    [switch]$WriteBaseline,

    [Parameter()]
    [switch]$AcceptReleaseBump,

    [Parameter()]
    [switch]$KeepReleaseBaseline,

    [Parameter()]
    [switch]$SkipSnapshotArchive,

    [Parameter()]
    [string]$BaselinePath = (Join-Path $PSScriptRoot "upstream-baseline.json"),

    [Parameter()]
    [string]$OutputJsonPath,

    [Parameter()]
    [string]$OutputMarkdownPath,

    [Parameter()]
    [int]$TimeoutSec = 20
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-OptionalPropertyValue {
    param(
        [object]$Object,
        [Parameter(Mandatory)]
        [string]$PropertyName
    )

    if ($null -eq $Object) {
        return $null
    }

    $prop = $Object.PSObject.Properties[$PropertyName]
    if ($null -eq $prop) {
        return $null
    }

    return $prop.Value
}

function Format-ShortSha {
    param([string]$Sha)

    if ([string]::IsNullOrWhiteSpace($Sha)) {
        return "<none>"
    }

    $trimmed = $Sha.Trim()
    if ($trimmed.Length -gt 10) {
        return $trimmed.Substring(0, 10)
    }

    return $trimmed
}

function Format-IsoUtc {
    param([object]$DateValue)

    if ($null -eq $DateValue) {
        return ""
    }

    if ($DateValue -is [DateTime]) {
        return $DateValue.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    }

    if ($DateValue -is [DateTimeOffset]) {
        return $DateValue.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    }

    $text = [string]$DateValue
    $parsed = [DateTimeOffset]::MinValue
    if ([DateTimeOffset]::TryParse($text, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsed)) {
        return $parsed.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    }

    return $text
}

function Invoke-GitHubJsonApi {
    param(
        [Parameter(Mandatory)]
        [string]$Uri,

        [Parameter()]
        [int]$RequestTimeoutSec = 20
    )

    $parsedUri = $null
    if (-not [System.Uri]::TryCreate($Uri, [System.UriKind]::Absolute, [ref]$parsedUri)) {
        throw "Invalid GitHub API URL '$Uri'."
    }
    if (-not $parsedUri.Scheme.Equals("https", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing non-HTTPS GitHub API URL '$Uri'."
    }

    $headers = @{
        "User-Agent"           = "spt-data-diff-upstream-check/1.0"
        "Accept"               = "application/vnd.github+json"
        "X-GitHub-Api-Version" = "2022-11-28"
    }

    if ($parsedUri.Host.Equals("api.github.com", [System.StringComparison]::OrdinalIgnoreCase)) {
        $token = if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) {
            $env:GITHUB_TOKEN
        }
        elseif (-not [string]::IsNullOrWhiteSpace($env:GH_TOKEN)) {
            $env:GH_TOKEN
        }
        else {
            $null
        }
        if (-not [string]::IsNullOrWhiteSpace($token)) {
            $headers["Authorization"] = "Bearer $token"
        }
    }

    try {
        return Invoke-RestMethod -Uri $Uri -Headers $headers -TimeoutSec $RequestTimeoutSec -Method Get
    }
    catch {
        $statusCode = $null
        $rateLimitHint = ""
        $resp = Get-OptionalPropertyValue -Object $_.Exception -PropertyName "Response"
        if ($null -ne $resp) {
            $codeProp = Get-OptionalPropertyValue -Object $resp -PropertyName "StatusCode"
            if ($null -ne $codeProp) {
                $statusCode = [int]$codeProp
            }

            $respHeaders = Get-OptionalPropertyValue -Object $resp -PropertyName "Headers"
            if ($null -ne $respHeaders -and ($statusCode -eq 403 -or $statusCode -eq 429)) {
                $remaining = $null
                $reset = $null
                if ($respHeaders.Contains("X-RateLimit-Remaining")) {
                    $remaining = ($respHeaders.GetValues("X-RateLimit-Remaining") | Select-Object -First 1)
                }
                if ($respHeaders.Contains("X-RateLimit-Reset")) {
                    $reset = ($respHeaders.GetValues("X-RateLimit-Reset") | Select-Object -First 1)
                }
                if ($remaining -eq "0") {
                    $resetText = ""
                    $unixSec = [long]0
                    if ($null -ne $reset -and [long]::TryParse([string]$reset, [ref]$unixSec)) {
                        $resetText = " (resets at $([DateTimeOffset]::FromUnixTimeSeconds($unixSec).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')))"
                    }
                    $rateLimitHint = " GitHub API rate limit exhausted$resetText; set `$env:GITHUB_TOKEN to increase limits."
                }
            }
        }

        $statusLabel = if ($null -ne $statusCode) { "HTTP $statusCode" } else { "network/request error" }
        throw "GitHub API request failed ($statusLabel) for '$Uri': $($_.Exception.Message)$rateLimitHint"
    }
}

function Invoke-NuGetJsonApi {
    param(
        [Parameter(Mandatory)]
        [string]$Uri,

        [Parameter()]
        [int]$RequestTimeoutSec = 20
    )

    $parsedUri = $null
    if (-not [System.Uri]::TryCreate($Uri, [System.UriKind]::Absolute, [ref]$parsedUri)) {
        throw "Invalid NuGet API URL '$Uri'."
    }
    if (-not $parsedUri.Scheme.Equals("https", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing non-HTTPS NuGet API URL '$Uri'."
    }

    $headers = @{
        "User-Agent" = "spt-data-diff-upstream-check/1.0"
        "Accept"     = "application/json"
    }

    try {
        return Invoke-RestMethod -Uri $Uri -Headers $headers -TimeoutSec $RequestTimeoutSec -Method Get
    }
    catch {
        $statusCode = $null
        $resp = Get-OptionalPropertyValue -Object $_.Exception -PropertyName "Response"
        if ($null -ne $resp) {
            $codeProp = Get-OptionalPropertyValue -Object $resp -PropertyName "StatusCode"
            if ($null -ne $codeProp) {
                $statusCode = [int]$codeProp
            }
        }

        $statusLabel = if ($null -ne $statusCode) { "HTTP $statusCode" } else { "network/request error" }
        throw "NuGet API request failed ($statusLabel) for '$Uri': $($_.Exception.Message)"
    }
}

function Parse-NuGetVersion {
    param([Parameter(Mandatory)][string]$VersionString)

    $trimmed = $VersionString.Trim()
    $plusIdx = $trimmed.IndexOf('+')
    if ($plusIdx -ge 0) {
        $buildPart = $trimmed.Substring($plusIdx + 1)
        if ([string]::IsNullOrEmpty($buildPart) -or $buildPart -notmatch '^[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*$') {
            throw "Invalid build metadata in NuGet version '$VersionString'."
        }
        $cleaned = $trimmed.Substring(0, $plusIdx)
    }
    else {
        $cleaned = $trimmed
    }

    $dashIdx = $cleaned.IndexOf('-')
    $mainPart = if ($dashIdx -ge 0) { $cleaned.Substring(0, $dashIdx) } else { $cleaned }
    $prePart = if ($dashIdx -ge 0) { $cleaned.Substring($dashIdx + 1) } else { $null }

    $rawNums = @($mainPart -split '\.')
    if ($rawNums.Count -lt 2 -or $rawNums.Count -gt 4) {
        throw "NuGet version '$VersionString' must have 2 to 4 numeric components."
    }

    $nums = [System.Collections.Generic.List[System.Numerics.BigInteger]]::new()
    foreach ($token in $rawNums) {
        $val = [System.Numerics.BigInteger]::Zero
        if ($token -notmatch '^[0-9]+$' -or -not [System.Numerics.BigInteger]::TryParse($token, [ref]$val)) {
            throw "Invalid numeric component '$token' in NuGet version '$VersionString'."
        }
        $nums.Add($val)
    }
    while ($nums.Count -lt 4) {
        $nums.Add([System.Numerics.BigInteger]::Zero)
    }

    [string[]]$preTokens = @()
    if ($dashIdx -ge 0) {
        if ([string]::IsNullOrEmpty($prePart)) {
            throw "Empty prerelease label in NuGet version '$VersionString'."
        }
        $preTokens = [string[]]($prePart -split '\.')
        foreach ($pt in $preTokens) {
            if ($pt -notmatch '^[0-9A-Za-z-]+$') {
                throw "Invalid prerelease identifier '$pt' in NuGet version '$VersionString'."
            }
        }
    }

    return [pscustomobject]@{
        Raw       = $VersionString
        MainNums  = $nums.ToArray()
        PreTokens = $preTokens
    }
}

function Compare-NuGetVersion {
    param(
        [Parameter(Mandatory)][string]$Left,
        [Parameter(Mandatory)][string]$Right
    )

    $a = Parse-NuGetVersion -VersionString $Left
    $b = Parse-NuGetVersion -VersionString $Right

    $maxMain = [Math]::Max($a.MainNums.Length, $b.MainNums.Length)
    for ($i = 0; $i -lt $maxMain; $i++) {
        $va = if ($i -lt $a.MainNums.Length) { $a.MainNums[$i] } else { [System.Numerics.BigInteger]::Zero }
        $vb = if ($i -lt $b.MainNums.Length) { $b.MainNums[$i] } else { [System.Numerics.BigInteger]::Zero }
        $cmp = $va.CompareTo($vb)
        if ($cmp -ne 0) {
            return $cmp
        }
    }

    $aHasPre = $a.PreTokens.Length -gt 0
    $bHasPre = $b.PreTokens.Length -gt 0
    if (-not $aHasPre -and -not $bHasPre) { return 0 }
    if (-not $aHasPre -and $bHasPre) { return 1 }
    if ($aHasPre -and -not $bHasPre) { return -1 }

    $minPre = [Math]::Min($a.PreTokens.Length, $b.PreTokens.Length)
    for ($i = 0; $i -lt $minPre; $i++) {
        $ta = $a.PreTokens[$i]
        $tb = $b.PreTokens[$i]
        $na = [System.Numerics.BigInteger]::Zero
        $nb = [System.Numerics.BigInteger]::Zero
        $aIsNum = $ta -match '^[0-9]+$' -and [System.Numerics.BigInteger]::TryParse($ta, [ref]$na)
        $bIsNum = $tb -match '^[0-9]+$' -and [System.Numerics.BigInteger]::TryParse($tb, [ref]$nb)

        if ($aIsNum -and $bIsNum) {
            $cmp = $na.CompareTo($nb)
            if ($cmp -ne 0) { return $cmp }
        }
        elseif ($aIsNum -and -not $bIsNum) {
            return -1
        }
        elseif (-not $aIsNum -and $bIsNum) {
            return 1
        }
        else {
            $cmp = [string]::Compare($ta, $tb, [System.StringComparison]::OrdinalIgnoreCase)
            if ($cmp -ne 0) { return $cmp }
        }
    }

    return $a.PreTokens.Length.CompareTo($b.PreTokens.Length)
}

function Select-LatestNuGetVersion {
    param(
        [Parameter(Mandatory)]
        [AllowEmptyCollection()]
        [string[]]$Versions,
        [string]$FilterRegex,
        [Parameter(Mandatory)][string]$PackageId
    )

    $candidates = @($Versions | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if (-not [string]::IsNullOrWhiteSpace($FilterRegex)) {
        $candidates = @($candidates | Where-Object { $_ -match $FilterRegex })
    }

    if ($candidates.Count -eq 0) {
        throw "No NuGet versions found for '$PackageId' matching filter '$FilterRegex'."
    }

    $best = $candidates[0]
    [void](Parse-NuGetVersion -VersionString $best)
    for ($i = 1; $i -lt $candidates.Count; $i++) {
        if ((Compare-NuGetVersion -Left $candidates[$i] -Right $best) -gt 0) {
            $best = $candidates[$i]
        }
    }

    return $best
}

function Get-NuGetPackageBaseUrl {
    param(
        [Parameter(Mandatory)][string]$ServiceIndexUrl,
        [int]$RequestTimeoutSec = 20
    )

    $index = Invoke-NuGetJsonApi -Uri $ServiceIndexUrl -RequestTimeoutSec $RequestTimeoutSec
    $resources = @(Get-OptionalPropertyValue -Object $index -PropertyName "resources")
    if ($resources.Count -eq 0) {
        throw "NuGet service index '$ServiceIndexUrl' returned zero resources."
    }

    foreach ($res in $resources) {
        $typeVal = Get-OptionalPropertyValue -Object $res -PropertyName "@type"
        $types = @($typeVal | ForEach-Object { [string]$_ })
        $isPackageBase = @($types | Where-Object { $_ -like "PackageBaseAddress*" }).Count -gt 0
        if ($isPackageBase) {
            $idUrl = [string](Get-OptionalPropertyValue -Object $res -PropertyName "@id")
            if (-not [string]::IsNullOrWhiteSpace($idUrl)) {
                $parsed = $null
                if (-not [System.Uri]::TryCreate($idUrl.Trim(), [System.UriKind]::Absolute, [ref]$parsed) -or
                    -not $parsed.Scheme.Equals("https", [System.StringComparison]::OrdinalIgnoreCase)) {
                    throw "NuGet service index '$ServiceIndexUrl' advertised invalid PackageBaseAddress URL '$idUrl'."
                }
                $normalized = $parsed.AbsoluteUri
                if (-not $normalized.EndsWith("/")) {
                    $normalized += "/"
                }
                return $normalized
            }
        }
    }

    throw "NuGet service index '$ServiceIndexUrl' does not advertise a PackageBaseAddress resource."
}

function Compute-LinesSha256 {
    param([string[]]$Lines)

    $payload = (@($Lines) -join "`n")
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($payload)
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha256.ComputeHash($bytes)
        return ([System.BitConverter]::ToString($hashBytes).Replace("-", "").ToLowerInvariant())
    }
    finally {
        $sha256.Dispose()
    }
}

function Compute-BlobMapSha256 {
    param([System.Collections.IDictionary]$BlobMap)

    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($key in @($BlobMap.Keys | Sort-Object)) {
        $lines.Add("${key}:$($BlobMap[$key])")
    }
    return (Compute-LinesSha256 -Lines $lines.ToArray())
}

function Resolve-PathFromPwd {
    param([Parameter(Mandatory)][string]$RawPath)

    if ([System.IO.Path]::IsPathRooted($RawPath)) {
        return [System.IO.Path]::GetFullPath($RawPath)
    }
    return [System.IO.Path]::GetFullPath($RawPath, $PWD.ProviderPath)
}

function Write-Utf8NoBomFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Content
    )

    $resolved = Resolve-PathFromPwd -RawPath $Path
    $parent = [System.IO.Path]::GetDirectoryName($resolved)
    if (-not [string]::IsNullOrWhiteSpace($parent) -and -not (Test-Path -LiteralPath $parent -PathType Container)) {
        [void][System.IO.Directory]::CreateDirectory($parent)
    }

    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    $normalized = $Content -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText($resolved, $normalized, $utf8NoBom)
}

function Read-DotEnvSettings {
    param([Parameter(Mandatory)][string]$RepoRoot)

    $settings = @{}
    $dotEnvPath = Join-Path $RepoRoot ".env"
    if (-not (Test-Path -LiteralPath $dotEnvPath -PathType Leaf)) {
        return $settings
    }

    foreach ($line in (Get-Content -LiteralPath $dotEnvPath -Encoding UTF8)) {
        if ($line -match '^\s*#' -or [string]::IsNullOrWhiteSpace($line)) {
            continue
        }
        if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)\s*$') {
            $key = $Matches[1].Trim()
            $val = $Matches[2].Trim()
            if (($val.StartsWith('"') -and $val.EndsWith('"') -and $val.Length -ge 2) -or
                ($val.StartsWith("'") -and $val.EndsWith("'") -and $val.Length -ge 2)) {
                $val = $val.Substring(1, $val.Length - 2)
            }
            $settings[$key] = $val
        }
    }

    return $settings
}

function Get-ConfiguredEnvValue {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][hashtable]$DotEnvSettings
    )

    $processVal = [System.Environment]::GetEnvironmentVariable($Name)
    if (-not [string]::IsNullOrWhiteSpace($processVal)) {
        return $processVal.Trim()
    }
    if ($DotEnvSettings.ContainsKey($Name) -and -not [string]::IsNullOrWhiteSpace([string]$DotEnvSettings[$Name])) {
        return ([string]$DotEnvSettings[$Name]).Trim()
    }
    return $null
}

function Test-PathInsideDirectory {
    param(
        [Parameter(Mandatory)][string]$CandidatePath,
        [Parameter(Mandatory)][string]$ParentDirectory
    )

    $candFull = [System.IO.Path]::GetFullPath($CandidatePath).TrimEnd('\', '/')
    $parentFull = [System.IO.Path]::GetFullPath($ParentDirectory).TrimEnd('\', '/')
    $comparison = if ($IsWindows) { [System.StringComparison]::OrdinalIgnoreCase } else { [System.StringComparison]::Ordinal }

    if ($candFull.Equals($parentFull, $comparison)) {
        return $true
    }
    return $candFull.StartsWith($parentFull + [System.IO.Path]::DirectorySeparatorChar, $comparison)
}

function Resolve-SptSnapshotArchiveFileName {
    param([Parameter(Mandatory)][string]$SptDataDir)

    $current = [System.IO.Path]::GetFullPath($SptDataDir)
    $productVersion = $null
    for ($depth = 0; $depth -lt 3 -and -not [string]::IsNullOrWhiteSpace($current); $depth++) {
        foreach ($binaryName in @("SPT.Server.dll", "SPT.Server.exe")) {
            $candidate = Join-Path $current $binaryName
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                $pv = (Get-Item -LiteralPath $candidate).VersionInfo.ProductVersion
                if (-not [string]::IsNullOrWhiteSpace($pv)) {
                    $productVersion = $pv.Trim()
                    break
                }
            }
        }
        if (-not [string]::IsNullOrWhiteSpace($productVersion)) {
            break
        }
        $parent = [System.IO.Path]::GetDirectoryName($current)
        if ($parent -eq $current) { break }
        $current = $parent
    }

    if (-not [string]::IsNullOrWhiteSpace($productVersion) -and
        $productVersion -match '^([0-9]+(?:\.[0-9]+){1,3})(?:-([A-Za-z0-9.-]+))?(?:\+([0-9a-fA-F]{7,})\.(\d{8})\b)?') {
        $ver = $Matches[1]
        $label = $Matches[2]
        $channel = if ([string]::IsNullOrWhiteSpace($label) -or $label.Equals("RELEASE", [System.StringComparison]::OrdinalIgnoreCase)) {
            "release"
        }
        else {
            "pre"
        }

        if (-not [string]::IsNullOrWhiteSpace($Matches[3]) -and -not [string]::IsNullOrWhiteSpace($Matches[4])) {
            $shortSha = $Matches[3].Substring(0, [Math]::Min(7, $Matches[3].Length)).ToLowerInvariant()
            $dateTag = $Matches[4]
            return "spt-${ver}-${channel}-${dateTag}-${shortSha}.v2.json.gz"
        }

        $utcDate = [DateTimeOffset]::UtcNow.ToString("yyyyMMdd")
        return "spt-${ver}-${channel}-${utcDate}.v2.json.gz"
    }

    $fallbackTag = $null
    $corePath = Join-Path $SptDataDir "configs" "core.json"
    if (Test-Path -LiteralPath $corePath -PathType Leaf) {
        try {
            $core = Get-Content -LiteralPath $corePath -Raw -Encoding UTF8 | ConvertFrom-Json
            $sptVer = [string](Get-OptionalPropertyValue -Object $core -PropertyName "sptVersion")
            if (-not [string]::IsNullOrWhiteSpace($sptVer)) {
                $fallbackTag = ($sptVer.Trim() -replace '[^A-Za-z0-9._-]+', '-').Trim('-')
            }
        }
        catch {
            # Ignore unreadable core.json and fall back to directory leaf name.
        }
    }

    if ([string]::IsNullOrWhiteSpace($fallbackTag)) {
        $leaf = [System.IO.Path]::GetFileName([System.IO.Path]::GetFullPath($SptDataDir).TrimEnd('\', '/'))
        $fallbackTag = ($leaf -replace '[^A-Za-z0-9._-]+', '-').Trim('-')
        if ([string]::IsNullOrWhiteSpace($fallbackTag)) { $fallbackTag = "local" }
    }

    $todayUtc = [DateTimeOffset]::UtcNow.ToString("yyyyMMdd")
    return "spt-${fallbackTag}-${todayUtc}.v2.json.gz"
}

function Invoke-LocalSnapshotArchive {
    param([Parameter(Mandatory)][string]$RepoRoot)

    $dotEnv = Read-DotEnvSettings -RepoRoot $RepoRoot
    $snapshotsDir = Get-ConfiguredEnvValue -Name "SPT_SNAPSHOTS_DIR" -DotEnvSettings $dotEnv
    if ([string]::IsNullOrWhiteSpace($snapshotsDir)) {
        return
    }

    $resolvedSnapshotsDir = if ([System.IO.Path]::IsPathRooted($snapshotsDir)) {
        [System.IO.Path]::GetFullPath($snapshotsDir)
    }
    else {
        [System.IO.Path]::GetFullPath($snapshotsDir, $RepoRoot)
    }
    if (Test-PathInsideDirectory -CandidatePath $resolvedSnapshotsDir -ParentDirectory $RepoRoot) {
        throw "Refusing to archive snapshots inside repository root ('$resolvedSnapshotsDir'). Point SPT_SNAPSHOTS_DIR outside the repo."
    }

    $seenSources = [System.Collections.Generic.HashSet[string]]::new(
        $(if ($IsWindows) { [System.StringComparer]::OrdinalIgnoreCase } else { [System.StringComparer]::Ordinal })
    )
    $pending = [System.Collections.Generic.List[object]]::new()
    $skipped = 0
    $processed = 0

    foreach ($envName in @("SPT_DATA_DIR", "SPT_50_DATA_DIR")) {
        $rawDir = Get-ConfiguredEnvValue -Name $envName -DotEnvSettings $dotEnv
        if ([string]::IsNullOrWhiteSpace($rawDir)) {
            continue
        }

        $fullDir = if ([System.IO.Path]::IsPathRooted($rawDir)) {
            [System.IO.Path]::GetFullPath($rawDir)
        }
        else {
            [System.IO.Path]::GetFullPath($rawDir, $RepoRoot)
        }
        if (-not (Test-Path -LiteralPath $fullDir -PathType Container)) {
            continue
        }
        if (-not $seenSources.Add($fullDir)) {
            continue
        }

        $processed++
        $fileName = Resolve-SptSnapshotArchiveFileName -SptDataDir $fullDir
        $targetPath = Join-Path $resolvedSnapshotsDir $fileName
        if (Test-Path -LiteralPath $targetPath -PathType Leaf) {
            Write-Host "Snapshot already archived ($envName): '$targetPath'"
            $skipped++
        }
        else {
            $pending.Add([pscustomobject]@{
                EnvName    = $envName
                SourceDir  = $fullDir
                TargetPath = $targetPath
            })
        }
    }

    if ($processed -eq 0) {
        return
    }

    $archived = 0
    if ($pending.Count -gt 0) {
        if (-not (Test-Path -LiteralPath $resolvedSnapshotsDir -PathType Container)) {
            [void][System.IO.Directory]::CreateDirectory($resolvedSnapshotsDir)
        }

        $cliProj = Join-Path $RepoRoot "src" "SptDataDiff.Cli" "SptDataDiff.Cli.csproj"
        if (-not (Test-Path -LiteralPath $cliProj -PathType Leaf)) {
            throw "Cannot archive snapshots: CLI project not found at '$cliProj'."
        }

        & dotnet build $cliProj -c Release --nologo -v q | Out-Host
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet build failed while preparing local snapshot archive (exit $LASTEXITCODE)."
        }

        foreach ($item in $pending) {
            & dotnet run --project $cliProj -c Release --no-build -- snapshot $item.SourceDir $item.TargetPath | Out-Host
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to archive snapshot for $($item.EnvName) ('$($item.SourceDir)') to '$($item.TargetPath)' (exit $LASTEXITCODE)."
            }
            $archived++
        }
    }

    Write-Host "Local snapshot archive summary: processed=$processed, archived=$archived, skipped=$skipped, failed=0"
}

function Add-CheckRow {
    param(
        [System.Collections.Generic.List[object]]$Rows,
        [ValidateSet("RuleSurface", "EcosystemChatter")]
        [string]$Category,
        [string]$Signal,
        [string]$Expected,
        [string]$Observed,
        [string]$Status,
        [string]$Action
    )

    $Rows.Add([pscustomobject]@{
        Scope    = "Upstream"
        Category = $Category
        Signal   = $Signal
        Expected = $Expected
        Observed = $Observed
        Status   = $Status
        Action   = $Action
    })
}

function Add-StringSetDriftRow {
    param(
        [Parameter(Mandatory)][System.Collections.Generic.List[object]]$Rows,
        [Parameter(Mandatory)][string]$Signal,
        [Parameter(Mandatory)][string]$UnitLabel,
        [Parameter(Mandatory)][string]$ActionOnDrift,
        [string[]]$ExpectedItems,
        [string]$ExpectedAggSha,
        [string[]]$ObservedItems,
        [string]$ObservedAggSha
    )

    $expSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($x in @($ExpectedItems)) {
        if (-not [string]::IsNullOrWhiteSpace($x)) { [void]$expSet.Add($x) }
    }
    $obsSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($x in @($ObservedItems)) {
        if (-not [string]::IsNullOrWhiteSpace($x)) { [void]$obsSet.Add($x) }
    }

    $added = @($ObservedItems | Where-Object { -not $expSet.Contains($_) })
    $removed = @($ExpectedItems | Where-Object { -not $obsSet.Contains($_) })
    $expAgg = if ([string]::IsNullOrWhiteSpace($ExpectedAggSha)) { "" } else { $ExpectedAggSha.ToLowerInvariant() }
    $isMatch = ($added.Count -eq 0 -and $removed.Count -eq 0 -and $expAgg -eq $ObservedAggSha)

    $diffParts = [System.Collections.Generic.List[string]]::new()
    if ($added.Count -gt 0) { $diffParts.Add("+$($added.Count) ($($added -join ', '))") }
    if ($removed.Count -gt 0) { $diffParts.Add("-$($removed.Count) ($($removed -join ', '))") }

    $obsLabel = if ($isMatch) {
        "$($ObservedItems.Count) $UnitLabel ($(Format-ShortSha $ObservedAggSha))"
    }
    elseif ($diffParts.Count -gt 0) {
        "$($ObservedItems.Count) ${UnitLabel}: $($diffParts -join '; ')"
    }
    else {
        "$($ObservedItems.Count) $UnitLabel ($(Format-ShortSha $ObservedAggSha))"
    }

    Add-CheckRow -Rows $Rows `
        -Category "RuleSurface" `
        -Signal $Signal `
        -Expected "$($ExpectedItems.Count) $UnitLabel ($(Format-ShortSha $expAgg))" `
        -Observed $obsLabel `
        -Status $(if ($isMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
        -Action $(if ($isMatch) { "None" } else { $ActionOnDrift })
}

function Add-BlobMapDriftRow {
    param(
        [Parameter(Mandatory)][System.Collections.Generic.List[object]]$Rows,
        [Parameter(Mandatory)][string]$Signal,
        [Parameter(Mandatory)][string]$ActionOnDrift,
        [object]$BaselineBlobsObj,
        [string]$BaselineAggSha,
        [System.Collections.IDictionary]$LiveBlobs,
        [string]$LiveAggSha
    )

    $baseMap = @{}
    if ($null -ne $BaselineBlobsObj) {
        foreach ($p in $BaselineBlobsObj.PSObject.Properties) {
            $baseMap[$p.Name] = ([string]$p.Value).ToLowerInvariant()
        }
    }

    $added = @($LiveBlobs.Keys | Where-Object { -not $baseMap.ContainsKey($_) })
    $removed = @($baseMap.Keys | Where-Object { -not $LiveBlobs.Contains($_) })
    $modified = @($LiveBlobs.Keys | Where-Object { $baseMap.ContainsKey($_) -and $baseMap[$_] -ne $LiveBlobs[$_] })
    $baseAgg = if ([string]::IsNullOrWhiteSpace($BaselineAggSha)) { "" } else { $BaselineAggSha.ToLowerInvariant() }
    $isMatch = ($added.Count -eq 0 -and $removed.Count -eq 0 -and $modified.Count -eq 0 -and $baseAgg -eq $LiveAggSha)

    $diffParts = [System.Collections.Generic.List[string]]::new()
    if ($added.Count -gt 0) { $diffParts.Add("+$($added.Count) ($($added -join ', '))") }
    if ($removed.Count -gt 0) { $diffParts.Add("-$($removed.Count) ($($removed -join ', '))") }
    if ($modified.Count -gt 0) { $diffParts.Add("~$($modified.Count) ($($modified -join ', '))") }

    $obsLabel = if ($isMatch) {
        "$($LiveBlobs.Count) files ($(Format-ShortSha $LiveAggSha))"
    }
    elseif ($diffParts.Count -gt 0) {
        "$($LiveBlobs.Count) files: $($diffParts -join '; ')"
    }
    else {
        "$($LiveBlobs.Count) files ($(Format-ShortSha $LiveAggSha))"
    }

    Add-CheckRow -Rows $Rows `
        -Category "RuleSurface" `
        -Signal $Signal `
        -Expected "$($baseMap.Count) files ($(Format-ShortSha $baseAgg))" `
        -Observed $obsLabel `
        -Status $(if ($isMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
        -Action $(if ($isMatch) { "None" } else { $ActionOnDrift })
}

function Format-DriftTable {
    param([System.Collections.Generic.List[object]]$Rows)

    $cols = @("Signal", "Status", "Expected", "Observed", "Action")
    $widths = @{}
    foreach ($c in $cols) {
        $maxW = $c.Length
        foreach ($r in $Rows) {
            $val = [string](Get-OptionalPropertyValue -Object $r -PropertyName $c)
            if ($val.Length -gt $maxW) { $maxW = $val.Length }
        }
        $widths[$c] = $maxW
    }

    $sb = [System.Text.StringBuilder]::new()
    $headerParts = foreach ($c in $cols) { $c.PadRight($widths[$c]) }
    $sepParts = foreach ($c in $cols) { ('-' * $widths[$c]) }
    [void]$sb.AppendLine(($headerParts -join "  ").TrimEnd())
    [void]$sb.AppendLine(($sepParts -join "  ").TrimEnd())
    foreach ($r in $Rows) {
        $rowParts = foreach ($c in $cols) {
            ([string](Get-OptionalPropertyValue -Object $r -PropertyName $c)).PadRight($widths[$c])
        }
        [void]$sb.AppendLine(($rowParts -join "  ").TrimEnd())
    }
    return $sb.ToString().TrimEnd()
}

function ConvertTo-MarkdownTableCell {
    param([string]$Text)

    if ([string]::IsNullOrEmpty($Text)) {
        return ""
    }

    $cleaned = ($Text -replace "`r?`n", " ").Trim()
    $cleaned = $cleaned.Replace("|", "\|")
    $cleaned = $cleaned.Replace("<", "&lt;").Replace(">", "&gt;")
    return $cleaned
}

function Sort-RowsDriftedFirst {
    param([object[]]$Rows)

    $drifted = [System.Collections.Generic.List[object]]::new()
    $other = [System.Collections.Generic.List[object]]::new()
    foreach ($r in @($Rows)) {
        if ($null -eq $r) { continue }
        if ($r.Status -eq "DRIFT_DETECTED") { $drifted.Add($r) } else { $other.Add($r) }
    }
    $combined = [System.Collections.Generic.List[object]]::new()
    foreach ($r in $drifted) { $combined.Add($r) }
    foreach ($r in $other) { $combined.Add($r) }
    return ,$combined.ToArray()
}

function Format-MarkdownRowsTable {
    param([object[]]$Rows)

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("| Signal | Status | Expected | Observed | Action |")
    $lines.Add("| :--- | :--- | :--- | :--- | :--- |")
    foreach ($r in @($Rows)) {
        if ($null -eq $r) { continue }
        $sig = ConvertTo-MarkdownTableCell -Text ([string]$r.Signal)
        $status = ConvertTo-MarkdownTableCell -Text ([string]$r.Status)
        $exp = ConvertTo-MarkdownTableCell -Text ([string]$r.Expected)
        $obs = ConvertTo-MarkdownTableCell -Text ([string]$r.Observed)
        $act = ConvertTo-MarkdownTableCell -Text ([string]$r.Action)
        $lines.Add("| ``$sig`` | ``$status`` | $exp | $obs | $act |")
    }
    return ($lines -join "`n")
}

function Convert-RowToJsonObject {
    param([Parameter(Mandatory)][object]$Row)

    return [ordered]@{
        scope    = [string]$Row.Scope
        category = [string]$Row.Category
        signal   = [string]$Row.Signal
        status   = [string]$Row.Status
        expected = [string]$Row.Expected
        observed = [string]$Row.Observed
        action   = [string]$Row.Action
    }
}

function Format-DriftMarkdown {
    param(
        [Parameter(Mandatory)][string]$OverallStatus,
        [Parameter(Mandatory)][string]$BaselineCapturedAtUtc,
        [Parameter(Mandatory)][string]$GeneratedAtUtc,
        [object[]]$RuleSurfaceRows,
        [int]$RuleSurfaceDrifted
    )

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("## SPT Server Data & Release Upstream Drift Report")
    $lines.Add("")
    $lines.Add("- **Status:** ``$OverallStatus``")
    $lines.Add("- **Baseline captured:** ``$BaselineCapturedAtUtc`` | **Checked:** ``$GeneratedAtUtc``")
    $lines.Add("- **Rule surface:** $RuleSurfaceDrifted drifted / $($RuleSurfaceRows.Count) checked")
    $lines.Add("")
    $lines.Add("### Rule-Surface Signals")
    $lines.Add("")
    $lines.Add((Format-MarkdownRowsTable -Rows (Sort-RowsDriftedFirst -Rows $RuleSurfaceRows)))
    return ($lines -join "`n") + "`n"
}

try {
    if ($CheckOnly -and $WriteBaseline) {
        throw "-CheckOnly cannot be combined with -WriteBaseline."
    }

    if (($AcceptReleaseBump -or $KeepReleaseBaseline) -and -not $WriteBaseline) {
        throw "-AcceptReleaseBump and -KeepReleaseBaseline can only be used with -WriteBaseline."
    }

    if ($AcceptReleaseBump -and $KeepReleaseBaseline) {
        throw "-AcceptReleaseBump cannot be combined with -KeepReleaseBaseline."
    }

    if ($TimeoutSec -lt 1 -or $TimeoutSec -gt 300) {
        throw "-TimeoutSec must be between 1 and 300 seconds."
    }

    if (-not (Test-Path -LiteralPath $BaselinePath -PathType Leaf)) {
        throw "Upstream baseline file not found at '$BaselinePath'."
    }

    $baseline = Get-Content -LiteralPath $BaselinePath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($null -eq $baseline -or (Get-OptionalPropertyValue -Object $baseline -PropertyName "schemaVersion") -ne 1) {
        throw "Unsupported or invalid baseline schema in '$BaselinePath' (expected schemaVersion = 1)."
    }

    $releaseCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "githubRelease"
    $nugetCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "nuget"
    $nugetServiceIndexUrl = [string](Get-OptionalPropertyValue -Object $nugetCfg -PropertyName "serviceIndexUrl")
    $nugetPackagesCfg = @(Get-OptionalPropertyValue -Object $nugetCfg -PropertyName "packages" | Where-Object { $null -ne $_ })
    $surfacesCfg = @(Get-OptionalPropertyValue -Object $baseline -PropertyName "serverCsharpSurfaces")
    if ($null -eq $releaseCfg -or $null -eq $nugetCfg -or [string]::IsNullOrWhiteSpace($nugetServiceIndexUrl) -or $nugetPackagesCfg.Count -eq 0 -or $surfacesCfg.Count -eq 0) {
        throw "Baseline '$BaselinePath' is missing required sections (githubRelease, nuget.serviceIndexUrl, nuget.packages, serverCsharpSurfaces)."
    }

    # 1. Fetch latest official SPT release tag from SP-Tushonka/build
    $releaseRepo = [string]$releaseCfg.repo
    $releasesUrl = "https://api.github.com/repos/$releaseRepo/releases?per_page=10"
    $releasesRaw = Invoke-GitHubJsonApi -Uri $releasesUrl -RequestTimeoutSec $TimeoutSec
    $releasesResp = @($releasesRaw | ForEach-Object { $_ })
    $latestRelease = $releasesResp | Where-Object { -not [bool](Get-OptionalPropertyValue -Object $_ -PropertyName "draft") } | Select-Object -First 1
    if ($null -eq $latestRelease) {
        throw "No published GitHub releases found for '$releaseRepo'."
    }
    $liveReleaseTag = [string](Get-OptionalPropertyValue -Object $latestRelease -PropertyName "tag_name")
    if ([string]::IsNullOrWhiteSpace($liveReleaseTag)) {
        throw "Latest GitHub release for '$releaseRepo' returned an empty tag_name."
    }
    $liveReleaseDateUtc = Format-IsoUtc (Get-OptionalPropertyValue -Object $latestRelease -PropertyName "published_at")

    # 1b. Fetch tracked NuGet package versions from v3 flat-container index
    $packageBaseUrl = Get-NuGetPackageBaseUrl -ServiceIndexUrl $nugetServiceIndexUrl -RequestTimeoutSec $TimeoutSec
    $liveNuGet = [ordered]@{}
    foreach ($pkg in $nugetPackagesCfg) {
        $pkgId = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "id")
        if ([string]::IsNullOrWhiteSpace($pkgId)) {
            throw "Baseline '$BaselinePath' contains a nuget.packages entry with an empty id."
        }
        $lowerId = $pkgId.Trim().ToLowerInvariant()
        $escapedId = [System.Uri]::EscapeDataString($lowerId)
        $pkgIndexUrl = "${packageBaseUrl}${escapedId}/index.json"
        $pkgIndex = Invoke-NuGetJsonApi -Uri $pkgIndexUrl -RequestTimeoutSec $TimeoutSec
        $versions = @((Get-OptionalPropertyValue -Object $pkgIndex -PropertyName "versions") | ForEach-Object { [string]$_ })
        $filterRegex = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "versionFilterRegex")
        $liveNuGet[$pkgId] = Select-LatestNuGetVersion -Versions $versions -FilterRegex $filterRegex -PackageId $pkgId
    }

    # 2. Fetch SP-Tushonka/server-csharp recursive trees per tracked branch
    $liveSurfaces = [ordered]@{}
    foreach ($spec in $surfacesCfg) {
        $specId = [string]$spec.id
        $repoName = [string]$spec.repo
        $branch = [string]$spec.branch
        $escapedBranch = [System.Uri]::EscapeDataString($branch)

        $commitUrl = "https://api.github.com/repos/$repoName/commits/$escapedBranch"
        $commitResp = Invoke-GitHubJsonApi -Uri $commitUrl -RequestTimeoutSec $TimeoutSec
        $headSha = ([string](Get-OptionalPropertyValue -Object $commitResp -PropertyName "sha")).ToLowerInvariant()
        if ($headSha -notmatch '^[0-9a-f]{40}$') {
            throw "GitHub commit response for '$repoName@$branch' returned invalid SHA '$headSha'."
        }

        $treeUrl = "https://api.github.com/repos/$repoName/git/trees/${headSha}?recursive=1"
        $treeResp = Invoke-GitHubJsonApi -Uri $treeUrl -RequestTimeoutSec $TimeoutSec
        if ([bool](Get-OptionalPropertyValue -Object $treeResp -PropertyName "truncated")) {
            throw "GitHub git tree response for '$repoName@$headSha' was truncated; cannot safely verify server-csharp surfaces."
        }

        $treeEntries = @(Get-OptionalPropertyValue -Object $treeResp -PropertyName "tree")
        if ($treeEntries.Count -eq 0) {
            throw "GitHub git tree response for '$repoName@$headSha' returned zero entries."
        }

        # 2a. Enum blobs
        $enumBlobs = [ordered]@{}
        foreach ($enumPath in @($spec.enumPaths | Sort-Object)) {
            $match = $treeEntries | Where-Object { $_.type -eq "blob" -and $_.path -eq $enumPath } | Select-Object -First 1
            if ($null -eq $match -or [string]$match.sha -notmatch '^[0-9a-fA-F]{40}$') {
                throw "Could not locate enum blob '$enumPath' in '$repoName@$branch' ($headSha)."
            }
            $shortKey = [System.IO.Path]::GetFileName($enumPath)
            $enumBlobs[$shortKey] = ([string]$match.sha).ToLowerInvariant()
        }
        $enumAggSha = Compute-BlobMapSha256 -BlobMap $enumBlobs

        # 2b. *Config.cs class filename set
        $cfgClassPrefix = [string]$spec.configClassPrefix
        $excludeSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($ex in @(Get-OptionalPropertyValue -Object $spec -PropertyName "configClassExcludeNames")) {
            if (-not [string]::IsNullOrWhiteSpace([string]$ex)) { [void]$excludeSet.Add([string]$ex) }
        }
        $configClasses = @(
            $treeEntries | Where-Object {
                if ($_.type -ne "blob" -or -not $_.path.StartsWith($cfgClassPrefix, [System.StringComparison]::Ordinal)) {
                    return $false
                }
                $rel = $_.path.Substring($cfgClassPrefix.Length)
                if ($rel.Contains("/") -or -not $rel.EndsWith("Config.cs", [System.StringComparison]::Ordinal)) {
                    return $false
                }
                return -not $excludeSet.Contains($rel)
            } | ForEach-Object { $_.path.Substring($cfgClassPrefix.Length) } | Sort-Object -Unique
        )
        if ($configClasses.Count -eq 0) {
            throw "Found zero *Config.cs files under '$cfgClassPrefix' in '$repoName@$branch'."
        }
        $configClassesAggSha = Compute-LinesSha256 -Lines $configClasses

        # 2c. SPT_Data/configs/*.json filename set
        $cfgJsonPrefix = [string]$spec.configJsonPrefix
        $configJsons = @(
            $treeEntries | Where-Object {
                if ($_.type -ne "blob" -or -not $_.path.StartsWith($cfgJsonPrefix, [System.StringComparison]::Ordinal)) {
                    return $false
                }
                $rel = $_.path.Substring($cfgJsonPrefix.Length)
                return (-not $rel.Contains("/")) -and $rel.EndsWith(".json", [System.StringComparison]::OrdinalIgnoreCase)
            } | ForEach-Object { $_.path.Substring($cfgJsonPrefix.Length) } | Sort-Object -Unique
        )
        if ($configJsons.Count -eq 0) {
            throw "Found zero *.json files under '$cfgJsonPrefix' in '$repoName@$branch'."
        }
        $configJsonAggSha = Compute-LinesSha256 -Lines $configJsons

        # 2d. Optional SPT_Data/ + database/{*,templates/*,hideout/*} structural layout set
        $trackLayout = [bool](Get-OptionalPropertyValue -Object $spec -PropertyName "trackDatabaseLayout")
        $layoutPaths = @()
        $layoutAggSha = ""
        if ($trackLayout) {
            $sptDataPrefix = [string]$spec.sptDataPrefix
            $layoutSet = [System.Collections.Generic.List[string]]::new()
            foreach ($entry in $treeEntries) {
                $p = [string]$entry.path
                if (-not $p.StartsWith($sptDataPrefix, [System.StringComparison]::Ordinal)) {
                    continue
                }
                $rel = $p.Substring($sptDataPrefix.Length)
                $segments = $rel -split '/'
                if ($segments.Count -eq 1) {
                    $layoutSet.Add("$($entry.type):$rel")
                }
                elseif ($segments.Count -eq 2 -and $segments[0] -eq "database") {
                    $layoutSet.Add("$($entry.type):$rel")
                }
                elseif ($segments.Count -eq 3 -and $segments[0] -eq "database" -and ($segments[1] -eq "templates" -or $segments[1] -eq "hideout") -and $entry.type -eq "blob" -and $rel.EndsWith(".json", [System.StringComparison]::OrdinalIgnoreCase)) {
                    $layoutSet.Add("blob:$rel")
                }
            }
            $layoutPaths = @($layoutSet | Sort-Object -Unique)
            if ($layoutPaths.Count -eq 0) {
                throw "Found zero SPT_Data layout entries under '$sptDataPrefix' in '$repoName@$branch'."
            }
            $layoutAggSha = Compute-LinesSha256 -Lines $layoutPaths
        }

        $liveSurfaces[$specId] = [pscustomobject]@{
            Id                  = $specId
            Repo                = $repoName
            Branch              = $branch
            HeadSha             = $headSha
            EnumBlobs           = $enumBlobs
            EnumAggSha          = $enumAggSha
            ConfigClasses       = $configClasses
            ConfigClassesAggSha = $configClassesAggSha
            ConfigJsons         = $configJsons
            ConfigJsonAggSha    = $configJsonAggSha
            TrackLayout         = $trackLayout
            LayoutPaths         = $layoutPaths
            LayoutAggSha        = $layoutAggSha
        }
    }

    # 3. Optional -WriteBaseline updates tools/upstream-baseline.json
    if ($WriteBaseline) {
        $baselineReleaseTag = [string](Get-OptionalPropertyValue -Object $releaseCfg -PropertyName "latestTag")
        $baselineReleaseDateUtc = Format-IsoUtc (Get-OptionalPropertyValue -Object $releaseCfg -PropertyName "publishedAtUtc")
        $releaseTagChanged = (-not [string]::IsNullOrWhiteSpace($baselineReleaseTag)) -and ($baselineReleaseTag -ne $liveReleaseTag)

        if ($releaseTagChanged -and -not $AcceptReleaseBump -and -not $KeepReleaseBaseline) {
            throw ("Refusing to absorb unreviewed GitHub release bump for '{0}' ({1} -> {2}, published {3}) into '{4}'. " +
                "Review the release first, then re-run with -WriteBaseline -AcceptReleaseBump " +
                "(or pass -WriteBaseline -KeepReleaseBaseline to refresh only NuGet/server-csharp baselines while keeping '{1}' pinned).") -f `
                $releaseRepo, $baselineReleaseTag, $liveReleaseTag, $liveReleaseDateUtc, $BaselinePath
        }

        $writtenReleaseTag = $liveReleaseTag
        $writtenReleaseDateUtc = $liveReleaseDateUtc
        if ($KeepReleaseBaseline -and -not [string]::IsNullOrWhiteSpace($baselineReleaseTag)) {
            $writtenReleaseTag = $baselineReleaseTag
            $writtenReleaseDateUtc = $baselineReleaseDateUtc
            if ($releaseTagChanged) {
                Write-Host "Preserving pinned GitHub release '$baselineReleaseTag' for '$releaseRepo' (-KeepReleaseBaseline); live release is '$liveReleaseTag' ($liveReleaseDateUtc)."
            }
        }
        elseif ($releaseTagChanged -and $AcceptReleaseBump) {
            Write-Host "Absorbing reviewed GitHub release bump for '$releaseRepo': $baselineReleaseTag -> $liveReleaseTag (-AcceptReleaseBump)."
        }

        $newSurfaces = @()
        foreach ($spec in $surfacesCfg) {
            $live = $liveSurfaces[[string]$spec.id]
            $entry = [ordered]@{
                id                           = $live.Id
                repo                         = $live.Repo
                branch                       = $live.Branch
                enumPaths                    = @($spec.enumPaths | Sort-Object)
                enumBlobs                    = $live.EnumBlobs
                enumAggregateSha256          = $live.EnumAggSha
                configClassPrefix            = [string]$spec.configClassPrefix
                configClassExcludeNames      = @(Get-OptionalPropertyValue -Object $spec -PropertyName "configClassExcludeNames")
                configClasses                = $live.ConfigClasses
                configClassesAggregateSha256 = $live.ConfigClassesAggSha
                configJsonPrefix             = [string]$spec.configJsonPrefix
                configJsonFiles              = $live.ConfigJsons
                configJsonAggregateSha256    = $live.ConfigJsonAggSha
                trackDatabaseLayout          = $live.TrackLayout
            }
            if ($live.TrackLayout) {
                $entry["sptDataPrefix"] = [string]$spec.sptDataPrefix
                $entry["databaseLayoutPaths"] = $live.LayoutPaths
                $entry["databaseLayoutAggregateSha256"] = $live.LayoutAggSha
            }
            $newSurfaces += $entry
        }

        $newNuGetPackages = @()
        foreach ($pkg in $nugetPackagesCfg) {
            $pkgId = [string]$pkg.id
            $newNuGetPackages += [ordered]@{
                id                 = $pkgId
                versionFilterRegex = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "versionFilterRegex")
                latestVersion      = $liveNuGet[$pkgId]
                impact             = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "impact")
            }
        }

        $updatedBaseline = [ordered]@{
            schemaVersion        = 1
            capturedAtUtc        = [DateTimeOffset]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
            description          = [string]$baseline.description
            githubRelease        = [ordered]@{
                repo           = $releaseRepo
                latestTag      = $writtenReleaseTag
                publishedAtUtc = $writtenReleaseDateUtc
                impact         = [string]$releaseCfg.impact
            }
            nuget                = [ordered]@{
                serviceIndexUrl = $nugetServiceIndexUrl
                packages        = $newNuGetPackages
            }
            serverCsharpSurfaces = $newSurfaces
        }

        Write-Utf8NoBomFile -Path $BaselinePath -Content (($updatedBaseline | ConvertTo-Json -Depth 6) + "`n")
        Write-Host "Updated upstream baseline at '$BaselinePath'."
        if (-not $SkipSnapshotArchive) {
            Invoke-LocalSnapshotArchive -RepoRoot (Split-Path -Parent $PSScriptRoot)
        }
        $baseline = Get-Content -LiteralPath $BaselinePath -Raw -Encoding UTF8 | ConvertFrom-Json
        $releaseCfg = $baseline.githubRelease
        $nugetCfg = $baseline.nuget
        $nugetPackagesCfg = @($nugetCfg.packages)
        $surfacesCfg = @($baseline.serverCsharpSurfaces)
    }

    # 4. Compare live upstream vs baseline
    $rows = [System.Collections.Generic.List[object]]::new()

    $expectedTag = [string]$releaseCfg.latestTag
    $tagMatch = ($expectedTag -eq $liveReleaseTag)
    Add-CheckRow -Rows $rows `
        -Category "RuleSurface" `
        -Signal "GitHubRelease:$releaseRepo" `
        -Expected $(if ([string]::IsNullOrWhiteSpace($expectedTag)) { "<unset>" } else { $expectedTag }) `
        -Observed "$liveReleaseTag ($liveReleaseDateUtc)" `
        -Status $(if ($tagMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
        -Action $(if ($tagMatch) { "None" } else { "Review $($releaseCfg.impact); refresh with -WriteBaseline -AcceptReleaseBump" })

    foreach ($pkg in $nugetPackagesCfg) {
        $pkgId = [string]$pkg.id
        $expectedVer = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "latestVersion")
        $observedVer = [string]$liveNuGet[$pkgId]
        $isMatch = ($expectedVer -eq $observedVer)
        $pkgImpact = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "impact")
        $driftAction = if ([string]::IsNullOrWhiteSpace($pkgImpact)) {
            "Refresh baseline"
        }
        else {
            "Review $pkgImpact; refresh baseline"
        }

        Add-CheckRow -Rows $rows `
            -Category "RuleSurface" `
            -Signal "NuGet:$pkgId" `
            -Expected $(if ([string]::IsNullOrWhiteSpace($expectedVer)) { "<unset>" } else { $expectedVer }) `
            -Observed $observedVer `
            -Status $(if ($isMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
            -Action $(if ($isMatch) { "None" } else { $driftAction })
    }

    foreach ($spec in $surfacesCfg) {
        $specId = [string]$spec.id
        $live = $liveSurfaces[$specId]

        Add-BlobMapDriftRow `
            -Rows $rows `
            -Signal "server-csharp@${specId}:SymbolicEnums" `
            -ActionOnDrift "Review SymbolicSnapshotResolver (Traders/HideoutAreas/ConfigTypes/BaseClasses changed)" `
            -BaselineBlobsObj (Get-OptionalPropertyValue -Object $spec -PropertyName "enumBlobs") `
            -BaselineAggSha ([string](Get-OptionalPropertyValue -Object $spec -PropertyName "enumAggregateSha256")) `
            -LiveBlobs $live.EnumBlobs `
            -LiveAggSha $live.EnumAggSha

        Add-StringSetDriftRow `
            -Rows $rows `
            -Signal "server-csharp@${specId}:ConfigClasses" `
            -UnitLabel "classes" `
            -ActionOnDrift "Review SymbolicSnapshotResolver.CSharpConfigTypeToFileName (*Config.cs set changed)" `
            -ExpectedItems @((Get-OptionalPropertyValue -Object $spec -PropertyName "configClasses") | ForEach-Object { [string]$_ }) `
            -ExpectedAggSha ([string](Get-OptionalPropertyValue -Object $spec -PropertyName "configClassesAggregateSha256")) `
            -ObservedItems $live.ConfigClasses `
            -ObservedAggSha $live.ConfigClassesAggSha

        Add-StringSetDriftRow `
            -Rows $rows `
            -Signal "server-csharp@${specId}:ConfigFiles" `
            -UnitLabel "files" `
            -ActionOnDrift "Review ConfigReader & CSharpConfigTypeToFileName (SPT_Data/configs/*.json set changed)" `
            -ExpectedItems @((Get-OptionalPropertyValue -Object $spec -PropertyName "configJsonFiles") | ForEach-Object { [string]$_ }) `
            -ExpectedAggSha ([string](Get-OptionalPropertyValue -Object $spec -PropertyName "configJsonAggregateSha256")) `
            -ObservedItems $live.ConfigJsons `
            -ObservedAggSha $live.ConfigJsonAggSha

        if ($live.TrackLayout) {
            Add-StringSetDriftRow `
                -Rows $rows `
                -Signal "server-csharp@${specId}:DatabaseLayout" `
                -UnitLabel "paths" `
                -ActionOnDrift "Review SptDataLoader & database readers (SPT_Data/database layout changed)" `
                -ExpectedItems @((Get-OptionalPropertyValue -Object $spec -PropertyName "databaseLayoutPaths") | ForEach-Object { [string]$_ }) `
                -ExpectedAggSha ([string](Get-OptionalPropertyValue -Object $spec -PropertyName "databaseLayoutAggregateSha256")) `
                -ObservedItems $live.LayoutPaths `
                -ObservedAggSha $live.LayoutAggSha
        }
    }

    # 5. Print table and optional JSON/Markdown reports
    $baselineCapturedUtc = Format-IsoUtc $baseline.capturedAtUtc
    Write-Host ""
    Write-Host "=== SPT Server Data & Release Upstream Drift Report (baseline captured $baselineCapturedUtc) ==="
    Write-Host (Format-DriftTable -Rows $rows)
    Write-Host ""

    $driftedRows = @($rows | Where-Object { $_.Status -eq "DRIFT_DETECTED" })
    $overallStatus = if ($driftedRows.Count -gt 0) { "DRIFT_DETECTED" } else { "UP_TO_DATE" }
    $ruleSurfaceRows = @($rows | Where-Object { $_.Category -eq "RuleSurface" })
    $ecosystemRows = @($rows | Where-Object { $_.Category -eq "EcosystemChatter" })
    $ruleSurfaceDriftedCount = @($ruleSurfaceRows | Where-Object { $_.Status -eq "DRIFT_DETECTED" }).Count
    $ecosystemDriftedCount = @($ecosystemRows | Where-Object { $_.Status -eq "DRIFT_DETECTED" }).Count

    if (-not [string]::IsNullOrWhiteSpace($OutputJsonPath) -or -not [string]::IsNullOrWhiteSpace($OutputMarkdownPath)) {
        $generatedAtUtc = [DateTimeOffset]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")

        if (-not [string]::IsNullOrWhiteSpace($OutputJsonPath)) {
            $allJsonRows = [System.Collections.Generic.List[object]]::new()
            foreach ($r in $rows) { $allJsonRows.Add((Convert-RowToJsonObject -Row $r)) }
            $ruleJsonRows = [System.Collections.Generic.List[object]]::new()
            foreach ($r in $ruleSurfaceRows) { $ruleJsonRows.Add((Convert-RowToJsonObject -Row $r)) }
            $ecoJsonRows = [System.Collections.Generic.List[object]]::new()
            foreach ($r in $ecosystemRows) { $ecoJsonRows.Add((Convert-RowToJsonObject -Row $r)) }

            $jsonPayload = [ordered]@{
                schemaVersion         = 1
                generatedAtUtc        = $generatedAtUtc
                baselineCapturedAtUtc = $baselineCapturedUtc
                status                = $overallStatus
                hasDrift              = ($driftedRows.Count -gt 0)
                hasRuleSurfaceDrift   = ($ruleSurfaceDriftedCount -gt 0)
                hasEcosystemDrift     = ($ecosystemDriftedCount -gt 0)
                ruleSurfaceDrifted    = $ruleSurfaceDriftedCount
                ecosystemDrifted      = $ecosystemDriftedCount
                counts                = [ordered]@{
                    processed          = $rows.Count
                    drifted            = $driftedRows.Count
                    skipped            = 0
                    failed             = 0
                    ruleSurfaceChecked = $ruleSurfaceRows.Count
                    ruleSurfaceDrifted = $ruleSurfaceDriftedCount
                    ecosystemChecked   = $ecosystemRows.Count
                    ecosystemDrifted   = $ecosystemDriftedCount
                }
                rows                  = $allJsonRows
                ruleSurfaceRows       = $ruleJsonRows
                ecosystemChatterRows  = $ecoJsonRows
            }

            Write-Utf8NoBomFile -Path $OutputJsonPath -Content (($jsonPayload | ConvertTo-Json -Depth 6) + "`n")
        }

        if (-not [string]::IsNullOrWhiteSpace($OutputMarkdownPath)) {
            $mdText = Format-DriftMarkdown `
                -OverallStatus $overallStatus `
                -BaselineCapturedAtUtc $baselineCapturedUtc `
                -GeneratedAtUtc $generatedAtUtc `
                -RuleSurfaceRows $ruleSurfaceRows `
                -RuleSurfaceDrifted $ruleSurfaceDriftedCount
            Write-Utf8NoBomFile -Path $OutputMarkdownPath -Content $mdText
        }
    }

    Write-Host ("Upstream drift summary: status={0}, processed={1}, drifted={2}, skipped=0, failed=0" -f `
        $overallStatus, $rows.Count, $driftedRows.Count)

    if ($driftedRows.Count -gt 0) {
        exit 1
    }

    exit 0
}
catch {
    [Console]::Error.WriteLine("ERROR: $($_.Exception.Message)")
    exit 2
}
