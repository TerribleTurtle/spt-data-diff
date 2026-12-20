#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ReportJsonPath,

    [Parameter()]
    [string]$Repository = $env:GITHUB_REPOSITORY,

    [Parameter()]
    [string]$RunUrl,

    [Parameter()]
    [string]$NotifyUser,

    [Parameter()]
    [switch]$DryRun,

    [Parameter()]
    [ValidateRange(0, [int]::MaxValue)]
    [int]$DryRunExistingIssueNumber = 0,

    [Parameter()]
    [string]$DryRunExistingBodyPath,

    [Parameter()]
    [string]$DryRunOutputPath,

    [Parameter()]
    [ValidateRange(0, [int]::MaxValue)]
    [int]$DryRunExistingReleaseIssueNumber = 0,

    [Parameter()]
    [string]$DryRunExistingReleaseBodyPath,

    [Parameter()]
    [string]$DryRunReleaseOutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:DataIssueMarker = '<!-- spt-data-diff:upstream-watch -->'
$script:ReleaseIssueMarker = '<!-- spt-data-diff:upstream-release-watch -->'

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

function Format-IsoUtc {
    param([object]$DateValue)

    if ($null -eq $DateValue) {
        return ''
    }
    if ($DateValue -is [DateTime]) {
        return $DateValue.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    if ($DateValue -is [DateTimeOffset]) {
        return $DateValue.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    $text = [string]$DateValue
    $parsed = [DateTimeOffset]::MinValue
    if ([DateTimeOffset]::TryParse($text, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsed)) {
        return $parsed.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    return $text
}

function ConvertTo-MarkdownInline {
    param([string]$Text)

    if ([string]::IsNullOrEmpty($Text)) {
        return ''
    }

    $cleaned = ($Text -replace "`r?`n", ' ').Trim()
    $cleaned = $cleaned.Replace('<', '&lt;').Replace('>', '&gt;')
    return $cleaned
}

function ConvertTo-MarkdownCell {
    param([string]$Text)

    return (ConvertTo-MarkdownInline -Text $Text).Replace('|', '\|')
}

function Format-RowsMarkdownTable {
    param(
        [object[]]$Rows,
        [switch]$IncludeStatus
    )

    $lines = [System.Collections.Generic.List[string]]::new()
    if ($IncludeStatus) {
        $lines.Add('| Signal | Status | Expected | Observed | Action |')
        $lines.Add('| :--- | :--- | :--- | :--- | :--- |')
    }
    else {
        $lines.Add('| Signal | Expected | Observed | Action |')
        $lines.Add('| :--- | :--- | :--- | :--- |')
    }

    foreach ($r in @($Rows)) {
        if ($null -eq $r) { continue }
        $sig = ConvertTo-MarkdownCell -Text ([string]$r.signal)
        $status = ConvertTo-MarkdownCell -Text ([string]$r.status)
        $exp = ConvertTo-MarkdownCell -Text ([string]$r.expected)
        $obs = ConvertTo-MarkdownCell -Text ([string]$r.observed)
        $act = ConvertTo-MarkdownCell -Text ([string]$r.action)
        if ($IncludeStatus) {
            $lines.Add("| ``$sig`` | ``$status`` | $exp | $obs | $act |")
        }
        else {
            $lines.Add("| ``$sig`` | $exp | $obs | $act |")
        }
    }

    return ($lines -join "`n")
}

function Get-SafeHttpsUrl {
    param([string]$Url)

    if ([string]::IsNullOrWhiteSpace($Url)) {
        return $null
    }

    $parsed = $null
    if (-not [System.Uri]::TryCreate($Url.Trim(), [System.UriKind]::Absolute, [ref]$parsed)) {
        throw "Invalid RunUrl '$Url'."
    }
    if (-not $parsed.Scheme.Equals('https', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing non-HTTPS RunUrl '$Url'."
    }

    return $parsed.AbsoluteUri
}

function Resolve-NotifyUser {
    param(
        [string]$NotifyUser,
        [string]$Repository
    )

    $candidate = $null
    if (-not [string]::IsNullOrWhiteSpace($NotifyUser)) {
        $candidate = $NotifyUser.Trim()
        if ($candidate.StartsWith('@', [System.StringComparison]::Ordinal)) {
            $candidate = $candidate.Substring(1)
        }
    }
    elseif (-not [string]::IsNullOrWhiteSpace($Repository)) {
        $candidate = $Repository.Split('/')[0]
    }

    if ([string]::IsNullOrWhiteSpace($candidate)) {
        return $null
    }

    if ($candidate -notmatch '^[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?$') {
        throw "Invalid notify user '$candidate'."
    }

    return $candidate
}

function Test-IsReleaseSignalRow {
    param([object]$Row)

    if ($null -eq $Row) {
        return $false
    }

    $signal = [string](Get-OptionalPropertyValue -Object $Row -PropertyName 'signal')
    return $signal.StartsWith('GitHubRelease:', [System.StringComparison]::Ordinal)
}

function Get-DriftFingerprint {
    param([object[]]$LaneRows)

    $drifted = @(
        $LaneRows |
            Where-Object { $null -ne $_ -and [string]$_.status -eq 'DRIFT_DETECTED' }
    )

    $canonical = [System.Collections.Generic.List[string]]::new()
    foreach ($r in $drifted) {
        $entry = ([ordered]@{
            signal   = [string](Get-OptionalPropertyValue -Object $r -PropertyName 'signal')
            status   = [string](Get-OptionalPropertyValue -Object $r -PropertyName 'status')
            expected = [string](Get-OptionalPropertyValue -Object $r -PropertyName 'expected')
            observed = [string](Get-OptionalPropertyValue -Object $r -PropertyName 'observed')
        } | ConvertTo-Json -Compress)
        $canonical.Add($entry)
    }

    $sorted = [string[]]$canonical.ToArray()
    [System.Array]::Sort($sorted, [System.StringComparer]::Ordinal)

    $payload = $sorted -join "`n"
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($payload)
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha256.ComputeHash($bytes)
        return ([System.BitConverter]::ToString($hashBytes).Replace('-', '').ToLowerInvariant())
    }
    finally {
        $sha256.Dispose()
    }
}

function Get-DriftFingerprintFromBody {
    param([string]$BodyText)

    if ([string]::IsNullOrWhiteSpace($BodyText)) {
        return $null
    }

    if ($BodyText -match '<!--\s*drift-fingerprint:\s*([0-9a-fA-F]{64})\s*-->') {
        return $Matches[1].ToLowerInvariant()
    }

    return $null
}

function Build-ReleaseIssueTitle {
    param([object[]]$DriftedReleaseRows)

    $drifted = @($DriftedReleaseRows | Where-Object { $null -ne $_ })
    if ($drifted.Count -eq 1) {
        $sig = [string](Get-OptionalPropertyValue -Object $drifted[0] -PropertyName 'signal')
        $obs = ([string](Get-OptionalPropertyValue -Object $drifted[0] -PropertyName 'observed')).Trim()
        $repo = if ($sig.StartsWith('GitHubRelease:', [System.StringComparison]::Ordinal)) {
            $sig.Substring('GitHubRelease:'.Length)
        }
        else {
            $sig
        }
        $tag = ($obs -split '\s+', 2)[0]
        if (-not [string]::IsNullOrWhiteSpace($tag) -and -not [string]::IsNullOrWhiteSpace($repo)) {
            return "New official SPT release: $tag ($repo)"
        }
    }

    if ($drifted.Count -gt 0) {
        return "New official SPT release: $($drifted.Count) signal(s)"
    }

    return 'Official SPT release tracking'
}

function Build-DataIssueTitle {
    param([int]$DataDriftedCount)

    if ($DataDriftedCount -gt 0) {
        return "Upstream SPT data/NuGet drift: $DataDriftedCount signal(s)"
    }

    return 'Upstream SPT data/NuGet drift tracking'
}

function Build-ReleaseIssueBody {
    param(
        [Parameter(Mandatory)][string]$BaselineCapturedAtUtc,
        [Parameter(Mandatory)][string]$GeneratedAtUtc,
        [Parameter(Mandatory)][string]$DriftFingerprint,
        [object[]]$LaneRows,
        [string]$SafeRunUrl,
        [string]$NotifyUser
    )

    $drifted = @($LaneRows | Where-Object { [string]$_.status -eq 'DRIFT_DETECTED' })
    $upToDate = @($LaneRows | Where-Object { [string]$_.status -ne 'DRIFT_DETECTED' })

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add($script:ReleaseIssueMarker)
    $lines.Add("<!-- drift-fingerprint: $DriftFingerprint -->")
    $lines.Add('')
    $mentionSegment = if (-not [string]::IsNullOrWhiteSpace($NotifyUser)) { "@$NotifyUser - " } else { '' }
    $lines.Add("> **Official SPT release detected:** ${mentionSegment}$($drifted.Count) official release signal(s) drifted from ``tools/upstream-baseline.json``.")
    $lines.Add('')

    $metaLine = "- **Baseline captured:** ``$BaselineCapturedAtUtc`` | **Last checked:** ``$GeneratedAtUtc``"
    if (-not [string]::IsNullOrWhiteSpace($SafeRunUrl)) {
        $metaLine += " | [Workflow run]($SafeRunUrl)"
    }
    $lines.Add($metaLine)
    $lines.Add("- **Summary:** $($drifted.Count) / $($LaneRows.Count) release signal(s) drifted (tracked separately from SPT 5.0 NuGet and server-csharp branch churn)")
    $lines.Add('')
    $lines.Add('## Official Release Signals')
    $lines.Add('')
    $lines.Add((Format-RowsMarkdownTable -Rows $drifted))

    if ($upToDate.Count -gt 0) {
        $lines.Add('')
        $lines.Add('<details>')
        $lines.Add("<summary>Up-to-date release signals ($($upToDate.Count) / $($LaneRows.Count))</summary>")
        $lines.Add('')
        $lines.Add((Format-RowsMarkdownTable -Rows $upToDate -IncludeStatus))
        $lines.Add('')
        $lines.Add('</details>')
    }

    $lines.Add('')
    $lines.Add('## Release Review Checklist')
    $lines.Add('')
    $lines.Add('1. Inspect the release notes and `SP-Tushonka/server-csharp` tag diff (`configs/*.json`, `sptLogger.json`, database layout, and enums) against `ConfigReader`, `SptDataLoader`, `ConfigsDiffEngine`, and `SymbolicSnapshotResolver`.')
    $lines.Add('2. Smoke-test live data or diff the previous vs new release in `spt-data-diff` (and check `spt-il2cpp-doctor` if applicable).')
    $lines.Add('3. After reviewing, refresh the pinned release baseline with explicit opt-in: `pwsh -NoProfile -File tools/check-upstream.ps1 -WriteBaseline -AcceptReleaseBump` and verify `dotnet build .\SptDataDiff.slnx -c Release && dotnet test .\SptDataDiff.slnx -c Release`.')
    $lines.Add('')
    $lines.Add('_Managed by `.github/workflows/upstream-watch.yml`. This dedicated release issue updates in place and auto-closes once the tracked official release tag matches `tools/upstream-baseline.json`._')

    return ($lines -join "`n") + "`n"
}

function Build-DataIssueBody {
    param(
        [Parameter(Mandatory)][string]$BaselineCapturedAtUtc,
        [Parameter(Mandatory)][string]$GeneratedAtUtc,
        [Parameter(Mandatory)][string]$DriftFingerprint,
        [object[]]$LaneRows,
        [string]$SafeRunUrl,
        [string]$NotifyUser
    )

    $drifted = @($LaneRows | Where-Object { [string]$_.status -eq 'DRIFT_DETECTED' })
    $upToDate = @($LaneRows | Where-Object { [string]$_.status -ne 'DRIFT_DETECTED' })

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add($script:DataIssueMarker)
    $lines.Add("<!-- drift-fingerprint: $DriftFingerprint -->")
    $lines.Add('')
    $mentionSegment = if (-not [string]::IsNullOrWhiteSpace($NotifyUser)) { "@$NotifyUser - " } else { '' }
    $lines.Add("> **Action needed:** ${mentionSegment}$($drifted.Count) server-data or NuGet pre-release signal(s) drifted from ``tools/upstream-baseline.json``.")
    $lines.Add('')

    $metaLine = "- **Baseline captured:** ``$BaselineCapturedAtUtc`` | **Last checked:** ``$GeneratedAtUtc``"
    if (-not [string]::IsNullOrWhiteSpace($SafeRunUrl)) {
        $metaLine += " | [Workflow run]($SafeRunUrl)"
    }
    $lines.Add($metaLine)
    $lines.Add("- **Summary:** $($drifted.Count) / $($LaneRows.Count) server-data/NuGet signal(s) drifted (official ``SP-Tushonka/build`` releases are tracked in a separate dedicated issue)")
    $lines.Add('')
    $lines.Add('## Server-Data & NuGet Signals')
    $lines.Add('')
    $lines.Add((Format-RowsMarkdownTable -Rows $drifted))

    if ($upToDate.Count -gt 0) {
        $lines.Add('')
        $lines.Add('<details>')
        $lines.Add("<summary>Up-to-date signals ($($upToDate.Count) / $($LaneRows.Count))</summary>")
        $lines.Add('')
        $lines.Add((Format-RowsMarkdownTable -Rows $upToDate -IncludeStatus))
        $lines.Add('')
        $lines.Add('</details>')
    }

    $lines.Add('')
    $lines.Add('## Refresh Checklist')
    $lines.Add('')
    $lines.Add('1. Review any `SP-Tushonka/server-csharp` enum, `*Config.cs`, `configs/*.json`, or `SPT_Data/database` layout changes against `SymbolicSnapshotResolver` and `SptDataLoader`.')
    $lines.Add('2. If a new `SPTushonka.Server.Core` NuGet pre-release published, smoke-test live data in `spt-data-diff` and check `spt-il2cpp-doctor` if it is a new SPT 5.x preview.')
    $lines.Add('3. Refresh the pinned baseline: `pwsh -NoProfile -File tools/check-upstream.ps1 -WriteBaseline` (if an unreviewed official `SP-Tushonka/build` release also shipped, pass `-KeepReleaseBaseline` so it stays tracked in its dedicated release issue until reviewed) and verify `dotnet build .\SptDataDiff.slnx -c Release && dotnet test .\SptDataDiff.slnx -c Release`.')
    $lines.Add('')
    $lines.Add('_Managed by `.github/workflows/upstream-watch.yml`. This issue updates in place and auto-closes once all tracked server-data and NuGet signals match `tools/upstream-baseline.json`._')

    return ($lines -join "`n") + "`n"
}

function Build-UpdateComment {
    param(
        [Parameter(Mandatory)][string]$LaneKind,
        [Parameter(Mandatory)][string]$GeneratedAtUtc,
        [object[]]$LaneRows,
        [string]$SafeRunUrl,
        [string]$NotifyUser
    )

    $drifted = @(
        $LaneRows |
            Where-Object { $null -ne $_ -and [string]$_.status -eq 'DRIFT_DETECTED' } |
            Sort-Object -CaseSensitive -Property @{ Expression = { [string]$_.signal } }
    )

    $mentionPrefix = if (-not [string]::IsNullOrWhiteSpace($NotifyUser)) { "@$NotifyUser " } else { '' }
    $runSuffix = if (-not [string]::IsNullOrWhiteSpace($SafeRunUrl)) { " ([Workflow run]($SafeRunUrl))" } else { '' }
    $headline = if ($LaneKind -eq 'release') {
        "${mentionPrefix}Official SPT release signal changed ($($drifted.Count) drifted signal(s), checked ``$GeneratedAtUtc``).$runSuffix"
    }
    else {
        "${mentionPrefix}Upstream SPT data/NuGet drift changed ($($drifted.Count) drifted signal(s), checked ``$GeneratedAtUtc``).$runSuffix"
    }

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add($headline)
    $lines.Add('')
    foreach ($r in $drifted) {
        $sig = ConvertTo-MarkdownInline -Text ([string]$r.signal)
        $exp = ConvertTo-MarkdownInline -Text ([string]$r.expected)
        $obs = ConvertTo-MarkdownInline -Text ([string]$r.observed)
        $lines.Add("- ``$sig``: $exp -> $obs")
    }

    return ($lines -join "`n") + "`n"
}

function Write-Utf8NoBomFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Content
    )

    $fullPath = if ([System.IO.Path]::IsPathRooted($Path)) {
        [System.IO.Path]::GetFullPath($Path)
    }
    else {
        [System.IO.Path]::GetFullPath($Path, $PWD.ProviderPath)
    }

    $parent = [System.IO.Path]::GetDirectoryName($fullPath)
    if (-not [string]::IsNullOrWhiteSpace($parent) -and -not (Test-Path -LiteralPath $parent -PathType Container)) {
        [void][System.IO.Directory]::CreateDirectory($parent)
    }

    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($fullPath, $Content, $utf8NoBom)
}

function Find-MatchingOpenIssue {
    param(
        [object[]]$OpenIssues,
        [Parameter(Mandatory)][string]$Marker,
        [Parameter(Mandatory)][string]$LaneLabel
    )

    $matching = @(
        $OpenIssues |
            Where-Object {
                $bodyText = [string](Get-OptionalPropertyValue -Object $_ -PropertyName 'body')
                $bodyText.Contains($Marker, [System.StringComparison]::Ordinal)
            } |
            Sort-Object -Property number
    )

    if ($matching.Count -gt 1) {
        $nums = ($matching | ForEach-Object { "#$($_.number)" }) -join ', '
        Write-Output "::warning::Found $($matching.Count) open $LaneLabel issues ($nums); operating on oldest #$($matching[0].number)."
    }

    if ($matching.Count -gt 0) {
        return [pscustomobject]@{
            Number = [int]$matching[0].number
            Body   = [string](Get-OptionalPropertyValue -Object $matching[0] -PropertyName 'body')
        }
    }

    return [pscustomobject]@{
        Number = $null
        Body   = $null
    }
}

function Invoke-LaneSync {
    param(
        [Parameter(Mandatory)][ValidateSet('release', 'data')][string]$LaneKind,
        [AllowEmptyCollection()][object[]]$LaneRows,
        [Parameter(Mandatory)][string]$BaselineUtc,
        [Parameter(Mandatory)][string]$GeneratedUtc,
        [string]$SafeRunUrl,
        [string]$NotifyUser,
        [string]$Repository,
        [bool]$IsDryRun,
        [Nullable[int]]$ExistingIssueNumber,
        [string]$ExistingIssueBody,
        [string]$DryRunLaneOutputPath
    )

    $laneDriftedRows = @($LaneRows | Where-Object { $null -ne $_ -and [string]$_.status -eq 'DRIFT_DETECTED' })
    $laneDriftedCount = $laneDriftedRows.Count

    $action = 'noop'
    $title = $null
    $body = $null
    $updateComment = $null
    $closeComment = $null
    $driftFingerprint = $null
    $existingFingerprint = $null

    if ($laneDriftedCount -gt 0) {
        $driftFingerprint = Get-DriftFingerprint -LaneRows $LaneRows
        if ($null -eq $ExistingIssueNumber) {
            $action = 'create'
            $title = if ($LaneKind -eq 'release') {
                Build-ReleaseIssueTitle -DriftedReleaseRows $laneDriftedRows
            }
            else {
                Build-DataIssueTitle -DataDriftedCount $laneDriftedCount
            }
            $body = if ($LaneKind -eq 'release') {
                Build-ReleaseIssueBody `
                    -BaselineCapturedAtUtc $BaselineUtc `
                    -GeneratedAtUtc $GeneratedUtc `
                    -DriftFingerprint $driftFingerprint `
                    -LaneRows $LaneRows `
                    -SafeRunUrl $SafeRunUrl `
                    -NotifyUser $NotifyUser
            }
            else {
                Build-DataIssueBody `
                    -BaselineCapturedAtUtc $BaselineUtc `
                    -GeneratedAtUtc $GeneratedUtc `
                    -DriftFingerprint $driftFingerprint `
                    -LaneRows $LaneRows `
                    -SafeRunUrl $SafeRunUrl `
                    -NotifyUser $NotifyUser
            }
        }
        else {
            $existingFingerprint = Get-DriftFingerprintFromBody -BodyText $ExistingIssueBody
            if (-not [string]::IsNullOrWhiteSpace($existingFingerprint) -and
                $existingFingerprint.Equals($driftFingerprint, [System.StringComparison]::OrdinalIgnoreCase)) {
                $action = 'noop'
            }
            else {
                $action = 'update'
                $title = if ($LaneKind -eq 'release') {
                    Build-ReleaseIssueTitle -DriftedReleaseRows $laneDriftedRows
                }
                else {
                    Build-DataIssueTitle -DataDriftedCount $laneDriftedCount
                }
                $body = if ($LaneKind -eq 'release') {
                    Build-ReleaseIssueBody `
                        -BaselineCapturedAtUtc $BaselineUtc `
                        -GeneratedAtUtc $GeneratedUtc `
                        -DriftFingerprint $driftFingerprint `
                        -LaneRows $LaneRows `
                        -SafeRunUrl $SafeRunUrl `
                        -NotifyUser $NotifyUser
                }
                else {
                    Build-DataIssueBody `
                        -BaselineCapturedAtUtc $BaselineUtc `
                        -GeneratedAtUtc $GeneratedUtc `
                        -DriftFingerprint $driftFingerprint `
                        -LaneRows $LaneRows `
                        -SafeRunUrl $SafeRunUrl `
                        -NotifyUser $NotifyUser
                }
                $updateComment = Build-UpdateComment `
                    -LaneKind $LaneKind `
                    -GeneratedAtUtc $GeneratedUtc `
                    -LaneRows $LaneRows `
                    -SafeRunUrl $SafeRunUrl `
                    -NotifyUser $NotifyUser
            }
        }
    }
    elseif ($null -ne $ExistingIssueNumber) {
        $action = 'close'
        $runSuffix = if (-not [string]::IsNullOrWhiteSpace($SafeRunUrl)) { " ([Workflow run]($SafeRunUrl))" } else { '' }
        $closeComment = if ($LaneKind -eq 'release') {
            "Tracked official SPT release signal(s) now match ``tools/upstream-baseline.json`` (checked ``$GeneratedUtc``).$runSuffix Auto-closing."
        }
        else {
            "All tracked SPT server-data and NuGet signals now match ``tools/upstream-baseline.json`` (checked ``$GeneratedUtc``).$runSuffix Auto-closing."
        }
    }

    if ($IsDryRun) {
        $issueRef = if ($null -ne $ExistingIssueNumber) { "#$ExistingIssueNumber" } else { 'none' }
        Write-Host "DRY-RUN [$LaneKind]: action=$action, issue=$issueRef, drifted=$laneDriftedCount"
        if ($action -eq 'create') {
            $assigneeDisplay = if (-not [string]::IsNullOrWhiteSpace($NotifyUser)) { $NotifyUser } else { 'none' }
            Write-Host "DRY-RUN [$LaneKind] Assignee: $assigneeDisplay"
        }
        if (-not [string]::IsNullOrWhiteSpace($driftFingerprint)) {
            $existingFpDisplay = if (-not [string]::IsNullOrWhiteSpace($existingFingerprint)) { $existingFingerprint } else { 'none' }
            Write-Host "DRY-RUN [$LaneKind] Fingerprint: $driftFingerprint (existing=$existingFpDisplay)"
        }
        if (-not [string]::IsNullOrWhiteSpace($title)) {
            Write-Host "DRY-RUN [$LaneKind] Title: $title"
        }
        if (-not [string]::IsNullOrWhiteSpace($body)) {
            if (-not [string]::IsNullOrWhiteSpace($DryRunLaneOutputPath)) {
                Write-Utf8NoBomFile -Path $DryRunLaneOutputPath -Content $body
            }
            Write-Host "--- DRY-RUN [$LaneKind] BODY START ---"
            Write-Host $body.TrimEnd()
            Write-Host "--- DRY-RUN [$LaneKind] BODY END ---"
        }
        if (-not [string]::IsNullOrWhiteSpace($updateComment)) {
            Write-Host "--- DRY-RUN [$LaneKind] UPDATE COMMENT START ---"
            Write-Host $updateComment.TrimEnd()
            Write-Host "--- DRY-RUN [$LaneKind] UPDATE COMMENT END ---"
        }
        elseif (-not [string]::IsNullOrWhiteSpace($closeComment)) {
            if (-not [string]::IsNullOrWhiteSpace($DryRunLaneOutputPath)) {
                Write-Utf8NoBomFile -Path $DryRunLaneOutputPath -Content ($closeComment + "`n")
            }
            Write-Host "DRY-RUN [$LaneKind] Close Comment: $closeComment"
        }

        return [pscustomobject]@{
            Lane         = $LaneKind
            Action       = $action
            DriftedCount = $laneDriftedCount
            IssueRef     = $issueRef
        }
    }

    $targetIssueRef = if ($null -ne $ExistingIssueNumber) { "#$ExistingIssueNumber" } else { 'none' }

    switch ($action) {
        'create' {
            $tempPath = Join-Path ([System.IO.Path]::GetTempPath()) "sdd_upstream_${LaneKind}_issue_$([guid]::NewGuid().ToString('N')).md"
            try {
                Write-Utf8NoBomFile -Path $tempPath -Content $body
                $createArgs = @('issue', 'create', '--repo', $Repository, '--title', $title, '--body-file', $tempPath)
                if (-not [string]::IsNullOrWhiteSpace($NotifyUser)) {
                    $createArgs += @('--assignee', $NotifyUser)
                }
                $createdUrl = (& gh @createArgs | Out-String).Trim()
                if ($LASTEXITCODE -ne 0) {
                    throw "gh issue create ($LaneKind) failed for '$Repository' (exit $LASTEXITCODE)."
                }
                if ($createdUrl -match '/issues/(\d+)$') {
                    $targetIssueRef = "#$($Matches[1])"
                }
                Write-Host "Created upstream $LaneKind tracking issue: $createdUrl"
            }
            finally {
                if (Test-Path -LiteralPath $tempPath) {
                    Remove-Item -LiteralPath $tempPath -Force
                }
            }
        }
        'update' {
            $tempPath = Join-Path ([System.IO.Path]::GetTempPath()) "sdd_upstream_${LaneKind}_issue_$([guid]::NewGuid().ToString('N')).md"
            $commentTempPath = Join-Path ([System.IO.Path]::GetTempPath()) "sdd_upstream_${LaneKind}_comment_$([guid]::NewGuid().ToString('N')).md"
            try {
                Write-Utf8NoBomFile -Path $tempPath -Content $body
                Write-Utf8NoBomFile -Path $commentTempPath -Content $updateComment
                & gh issue edit $ExistingIssueNumber --repo $Repository --title $title --body-file $tempPath | Out-Host
                if ($LASTEXITCODE -ne 0) {
                    throw "gh issue edit #$ExistingIssueNumber ($LaneKind) failed for '$Repository' (exit $LASTEXITCODE)."
                }
                & gh issue comment $ExistingIssueNumber --repo $Repository --body-file $commentTempPath | Out-Host
                if ($LASTEXITCODE -ne 0) {
                    throw "gh issue comment #$ExistingIssueNumber ($LaneKind) failed for '$Repository' (exit $LASTEXITCODE)."
                }
                Write-Host "Updated upstream $LaneKind tracking issue #$ExistingIssueNumber and posted drift change comment."
            }
            finally {
                if (Test-Path -LiteralPath $tempPath) {
                    Remove-Item -LiteralPath $tempPath -Force
                }
                if (Test-Path -LiteralPath $commentTempPath) {
                    Remove-Item -LiteralPath $commentTempPath -Force
                }
            }
        }
        'close' {
            & gh issue close $ExistingIssueNumber --repo $Repository --reason completed --comment $closeComment | Out-Host
            if ($LASTEXITCODE -ne 0) {
                throw "gh issue close #$ExistingIssueNumber ($LaneKind) failed for '$Repository' (exit $LASTEXITCODE)."
            }
            Write-Host "Closed resolved upstream $LaneKind tracking issue #$ExistingIssueNumber."
        }
        'noop' {
            if ($laneDriftedCount -gt 0) {
                Write-Host "Upstream $LaneKind drift unchanged for issue #$ExistingIssueNumber (fingerprint=$driftFingerprint); skipping edit and comment."
            }
            else {
                Write-Host "No upstream $LaneKind drift detected and no open $LaneKind tracking issue to close."
            }
        }
    }

    return [pscustomobject]@{
        Lane         = $LaneKind
        Action       = $action
        DriftedCount = $laneDriftedCount
        IssueRef     = $targetIssueRef
    }
}

if (-not (Test-Path -LiteralPath $ReportJsonPath -PathType Leaf)) {
    throw "Drift report JSON file not found at '$ReportJsonPath'."
}

if (-not $DryRun) {
    if ([string]::IsNullOrWhiteSpace($Repository) -or $Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
        throw "Repository must be specified in 'owner/name' format (got '$Repository')."
    }
}
elseif (-not [string]::IsNullOrWhiteSpace($Repository) -and $Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
    throw "Repository must be in 'owner/name' format when provided (got '$Repository')."
}

$safeRunUrl = Get-SafeHttpsUrl -Url $RunUrl
$resolvedNotifyUser = Resolve-NotifyUser -NotifyUser $NotifyUser -Repository $Repository

if (-not [string]::IsNullOrWhiteSpace($DryRunExistingBodyPath)) {
    if (-not $DryRun) {
        throw '-DryRunExistingBodyPath can only be used with -DryRun.'
    }
    if ($DryRunExistingIssueNumber -le 0) {
        throw '-DryRunExistingBodyPath requires -DryRunExistingIssueNumber > 0.'
    }
    if (-not (Test-Path -LiteralPath $DryRunExistingBodyPath -PathType Leaf)) {
        throw "Dry-run existing issue body file not found at '$DryRunExistingBodyPath'."
    }
}

if (-not [string]::IsNullOrWhiteSpace($DryRunExistingReleaseBodyPath)) {
    if (-not $DryRun) {
        throw '-DryRunExistingReleaseBodyPath can only be used with -DryRun.'
    }
    if ($DryRunExistingReleaseIssueNumber -le 0) {
        throw '-DryRunExistingReleaseBodyPath requires -DryRunExistingReleaseIssueNumber > 0.'
    }
    if (-not (Test-Path -LiteralPath $DryRunExistingReleaseBodyPath -PathType Leaf)) {
        throw "Dry-run existing release issue body file not found at '$DryRunExistingReleaseBodyPath'."
    }
}

$report = Get-Content -LiteralPath $ReportJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($null -eq $report -or (Get-OptionalPropertyValue -Object $report -PropertyName 'schemaVersion') -ne 1) {
    throw "Unsupported or invalid drift report JSON in '$ReportJsonPath' (expected schemaVersion = 1)."
}

$ruleSurfaceRows = @(Get-OptionalPropertyValue -Object $report -PropertyName 'ruleSurfaceRows')
if ($ruleSurfaceRows.Count -eq 0) {
    $allRows = @(Get-OptionalPropertyValue -Object $report -PropertyName 'rows')
    $ruleSurfaceRows = @($allRows | Where-Object { [string]$_.category -eq 'RuleSurface' })
}

$ruleSurfaceDrifted = @($ruleSurfaceRows | Where-Object { [string]$_.status -eq 'DRIFT_DETECTED' }).Count
$reportedRuleDrifted = Get-OptionalPropertyValue -Object $report -PropertyName 'ruleSurfaceDrifted'
if ($null -ne $reportedRuleDrifted -and [int]$reportedRuleDrifted -ne $ruleSurfaceDrifted) {
    throw "Drift report mismatch: ruleSurfaceDrifted ($reportedRuleDrifted) does not match drifted ruleSurfaceRows count ($ruleSurfaceDrifted)."
}

$releaseRows = @($ruleSurfaceRows | Where-Object { Test-IsReleaseSignalRow -Row $_ })
$dataRows = @($ruleSurfaceRows | Where-Object { -not (Test-IsReleaseSignalRow -Row $_) })

$baselineUtc = Format-IsoUtc (Get-OptionalPropertyValue -Object $report -PropertyName 'baselineCapturedAtUtc')
$generatedUtc = Format-IsoUtc (Get-OptionalPropertyValue -Object $report -PropertyName 'generatedAtUtc')

$existingReleaseIssueNumber = $null
$existingReleaseIssueBody = $null
$existingDataIssueNumber = $null
$existingDataIssueBody = $null

if ($DryRun) {
    if ($DryRunExistingReleaseIssueNumber -gt 0) {
        $existingReleaseIssueNumber = $DryRunExistingReleaseIssueNumber
        if (-not [string]::IsNullOrWhiteSpace($DryRunExistingReleaseBodyPath)) {
            $existingReleaseIssueBody = Get-Content -LiteralPath $DryRunExistingReleaseBodyPath -Raw -Encoding UTF8
        }
    }
    if ($DryRunExistingIssueNumber -gt 0) {
        $existingDataIssueNumber = $DryRunExistingIssueNumber
        if (-not [string]::IsNullOrWhiteSpace($DryRunExistingBodyPath)) {
            $existingDataIssueBody = Get-Content -LiteralPath $DryRunExistingBodyPath -Raw -Encoding UTF8
        }
    }
}
else {
    $rawIssues = (& gh issue list --repo $Repository --state open --limit 100 --json number,title,body,url | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) {
        throw "gh issue list failed for '$Repository' (exit $LASTEXITCODE)."
    }

    $openIssues = if ([string]::IsNullOrWhiteSpace($rawIssues)) { @() } else { @($rawIssues | ConvertFrom-Json) }
    $releaseMatch = Find-MatchingOpenIssue -OpenIssues $openIssues -Marker $script:ReleaseIssueMarker -LaneLabel 'upstream-release-watch'
    $dataMatch = Find-MatchingOpenIssue -OpenIssues $openIssues -Marker $script:DataIssueMarker -LaneLabel 'upstream-watch'

    $existingReleaseIssueNumber = $releaseMatch.Number
    $existingReleaseIssueBody = $releaseMatch.Body
    $existingDataIssueNumber = $dataMatch.Number
    $existingDataIssueBody = $dataMatch.Body
}

$releaseResult = Invoke-LaneSync `
    -LaneKind 'release' `
    -LaneRows $releaseRows `
    -BaselineUtc $baselineUtc `
    -GeneratedUtc $generatedUtc `
    -SafeRunUrl $safeRunUrl `
    -NotifyUser $resolvedNotifyUser `
    -Repository $Repository `
    -IsDryRun ([bool]$DryRun) `
    -ExistingIssueNumber $existingReleaseIssueNumber `
    -ExistingIssueBody $existingReleaseIssueBody `
    -DryRunLaneOutputPath $DryRunReleaseOutputPath

$dataResult = Invoke-LaneSync `
    -LaneKind 'data' `
    -LaneRows $dataRows `
    -BaselineUtc $baselineUtc `
    -GeneratedUtc $generatedUtc `
    -SafeRunUrl $safeRunUrl `
    -NotifyUser $resolvedNotifyUser `
    -Repository $Repository `
    -IsDryRun ([bool]$DryRun) `
    -ExistingIssueNumber $existingDataIssueNumber `
    -ExistingIssueBody $existingDataIssueBody `
    -DryRunLaneOutputPath $DryRunOutputPath

Write-Host ("Upstream issue sync: releaseAction={0} (drifted={1}, issue={2}), dataAction={3} (drifted={4}, issue={5}), ruleSurfaceDrifted={6}, dryRun={7}" -f `
    $releaseResult.Action, $releaseResult.DriftedCount, $releaseResult.IssueRef, `
    $dataResult.Action, $dataResult.DriftedCount, $dataResult.IssueRef, `
    $ruleSurfaceDrifted, ([bool]$DryRun))
exit 0
