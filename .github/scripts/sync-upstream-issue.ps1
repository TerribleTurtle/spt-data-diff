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
    [string]$DryRunOutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:IssueMarker = '<!-- spt-data-diff:upstream-watch -->'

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

function Get-DriftFingerprint {
    param([object[]]$RuleSurfaceRows)

    $drifted = @(
        $RuleSurfaceRows |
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

function Build-IssueTitle {
    param([int]$RuleSurfaceDrifted)

    if ($RuleSurfaceDrifted -gt 0) {
        return "Upstream SPT data/release drift: $RuleSurfaceDrifted signal(s)"
    }

    return 'Upstream SPT data/release drift tracking'
}

function Build-IssueBody {
    param(
        [Parameter(Mandatory)][string]$BaselineCapturedAtUtc,
        [Parameter(Mandatory)][string]$GeneratedAtUtc,
        [Parameter(Mandatory)][string]$DriftFingerprint,
        [object[]]$RuleSurfaceRows,
        [string]$SafeRunUrl,
        [string]$NotifyUser
    )

    $ruleDrifted = @($RuleSurfaceRows | Where-Object { [string]$_.status -eq 'DRIFT_DETECTED' })
    $ruleUpToDate = @($RuleSurfaceRows | Where-Object { [string]$_.status -ne 'DRIFT_DETECTED' })

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add($script:IssueMarker)
    $lines.Add("<!-- drift-fingerprint: $DriftFingerprint -->")
    $lines.Add('')
    $mentionSegment = if (-not [string]::IsNullOrWhiteSpace($NotifyUser)) { "@$NotifyUser - " } else { '' }
    $lines.Add("> **Action needed:** ${mentionSegment}$($ruleDrifted.Count) server-data or SPT release signal(s) drifted from ``tools/upstream-baseline.json``.")
    $lines.Add('')

    $metaLine = "- **Baseline captured:** ``$BaselineCapturedAtUtc`` | **Last checked:** ``$GeneratedAtUtc``"
    if (-not [string]::IsNullOrWhiteSpace($SafeRunUrl)) {
        $metaLine += " | [Workflow run]($SafeRunUrl)"
    }
    $lines.Add($metaLine)
    $lines.Add("- **Summary:** $($ruleDrifted.Count) / $($RuleSurfaceRows.Count) rule-surface drifted")
    $lines.Add('')
    $lines.Add('## Rule-Surface Signals')
    $lines.Add('')
    $lines.Add((Format-RowsMarkdownTable -Rows $ruleDrifted))

    if ($ruleUpToDate.Count -gt 0) {
        $lines.Add('')
        $lines.Add('<details>')
        $lines.Add("<summary>Up-to-date signals ($($ruleUpToDate.Count) / $($RuleSurfaceRows.Count))</summary>")
        $lines.Add('')
        $lines.Add((Format-RowsMarkdownTable -Rows $ruleUpToDate -IncludeStatus))
        $lines.Add('')
        $lines.Add('</details>')
    }

    $lines.Add('')
    $lines.Add('## Refresh Checklist')
    $lines.Add('')
    $lines.Add('1. Review any `SP-Tushonka/server-csharp` enum, `*Config.cs`, `configs/*.json`, or `SPT_Data/database` layout changes against `SymbolicSnapshotResolver` and `SptDataLoader`.')
    $lines.Add('2. If `SP-Tushonka/build` cut a new SPT release or a new `SPTushonka.Server.Core` NuGet pre-release published, smoke-test live data in `spt-data-diff` and check `spt-il2cpp-doctor` if it is a new SPT 5.x release.')
    $lines.Add('3. Refresh the pinned baseline: `pwsh -NoProfile -File tools/check-upstream.ps1 -WriteBaseline` and verify `dotnet build .\SptDataDiff.slnx -c Release && dotnet test .\SptDataDiff.slnx -c Release`.')
    $lines.Add('')
    $lines.Add('_Managed by `.github/workflows/upstream-watch.yml`. This issue updates in place and auto-closes once all tracked signals match `tools/upstream-baseline.json`._')

    return ($lines -join "`n") + "`n"
}

function Build-UpdateComment {
    param(
        [Parameter(Mandatory)][string]$GeneratedAtUtc,
        [object[]]$RuleSurfaceRows,
        [string]$SafeRunUrl,
        [string]$NotifyUser
    )

    $ruleDrifted = @(
        $RuleSurfaceRows |
            Where-Object { $null -ne $_ -and [string]$_.status -eq 'DRIFT_DETECTED' } |
            Sort-Object -CaseSensitive -Property @{ Expression = { [string]$_.signal } }
    )

    $mentionPrefix = if (-not [string]::IsNullOrWhiteSpace($NotifyUser)) { "@$NotifyUser " } else { '' }
    $runSuffix = if (-not [string]::IsNullOrWhiteSpace($SafeRunUrl)) { " ([Workflow run]($SafeRunUrl))" } else { '' }

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("${mentionPrefix}Upstream SPT data/release drift changed ($($ruleDrifted.Count) drifted signal(s), checked ``$GeneratedAtUtc``).$runSuffix")
    $lines.Add('')
    foreach ($r in $ruleDrifted) {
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

$baselineUtc = Format-IsoUtc (Get-OptionalPropertyValue -Object $report -PropertyName 'baselineCapturedAtUtc')
$generatedUtc = Format-IsoUtc (Get-OptionalPropertyValue -Object $report -PropertyName 'generatedAtUtc')

$existingIssueNumber = $null
$existingIssueBody = $null
if ($DryRun) {
    if ($DryRunExistingIssueNumber -gt 0) {
        $existingIssueNumber = $DryRunExistingIssueNumber
        if (-not [string]::IsNullOrWhiteSpace($DryRunExistingBodyPath)) {
            $existingIssueBody = Get-Content -LiteralPath $DryRunExistingBodyPath -Raw -Encoding UTF8
        }
    }
}
else {
    $rawIssues = (& gh issue list --repo $Repository --state open --limit 100 --json number,title,body,url | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) {
        throw "gh issue list failed for '$Repository' (exit $LASTEXITCODE)."
    }

    $openIssues = if ([string]::IsNullOrWhiteSpace($rawIssues)) { @() } else { @($rawIssues | ConvertFrom-Json) }
    $matchingIssues = @(
        $openIssues |
            Where-Object {
                $bodyText = [string](Get-OptionalPropertyValue -Object $_ -PropertyName 'body')
                $bodyText.Contains($script:IssueMarker, [System.StringComparison]::Ordinal)
            } |
            Sort-Object -Property number
    )

    if ($matchingIssues.Count -gt 1) {
        $nums = ($matchingIssues | ForEach-Object { "#$($_.number)" }) -join ', '
        Write-Output "::warning::Found $($matchingIssues.Count) open upstream-watch issues ($nums); operating on oldest #$($matchingIssues[0].number)."
    }
    if ($matchingIssues.Count -gt 0) {
        $existingIssueNumber = [int]$matchingIssues[0].number
        $existingIssueBody = [string](Get-OptionalPropertyValue -Object $matchingIssues[0] -PropertyName 'body')
    }
}

$action = 'noop'
$title = $null
$body = $null
$updateComment = $null
$closeComment = $null
$driftFingerprint = $null
$existingFingerprint = $null

if ($ruleSurfaceDrifted -gt 0) {
    $driftFingerprint = Get-DriftFingerprint -RuleSurfaceRows $ruleSurfaceRows
    if ($null -eq $existingIssueNumber) {
        $action = 'create'
        $title = Build-IssueTitle -RuleSurfaceDrifted $ruleSurfaceDrifted
        $body = Build-IssueBody `
            -BaselineCapturedAtUtc $baselineUtc `
            -GeneratedAtUtc $generatedUtc `
            -DriftFingerprint $driftFingerprint `
            -RuleSurfaceRows $ruleSurfaceRows `
            -SafeRunUrl $safeRunUrl `
            -NotifyUser $resolvedNotifyUser
    }
    else {
        $existingFingerprint = Get-DriftFingerprintFromBody -BodyText $existingIssueBody
        if (-not [string]::IsNullOrWhiteSpace($existingFingerprint) -and
            $existingFingerprint.Equals($driftFingerprint, [System.StringComparison]::OrdinalIgnoreCase)) {
            $action = 'noop'
        }
        else {
            $action = 'update'
            $title = Build-IssueTitle -RuleSurfaceDrifted $ruleSurfaceDrifted
            $body = Build-IssueBody `
                -BaselineCapturedAtUtc $baselineUtc `
                -GeneratedAtUtc $generatedUtc `
                -DriftFingerprint $driftFingerprint `
                -RuleSurfaceRows $ruleSurfaceRows `
                -SafeRunUrl $safeRunUrl `
                -NotifyUser $resolvedNotifyUser
            $updateComment = Build-UpdateComment `
                -GeneratedAtUtc $generatedUtc `
                -RuleSurfaceRows $ruleSurfaceRows `
                -SafeRunUrl $safeRunUrl `
                -NotifyUser $resolvedNotifyUser
        }
    }
}
elseif ($null -ne $existingIssueNumber) {
    $action = 'close'
    $runSuffix = if (-not [string]::IsNullOrWhiteSpace($safeRunUrl)) { " ([Workflow run]($safeRunUrl))" } else { '' }
    $closeComment = "All tracked SPT server-data and release signals now match ``tools/upstream-baseline.json`` (checked ``$generatedUtc``).$runSuffix Auto-closing."
}

if ($DryRun) {
    $issueRef = if ($null -ne $existingIssueNumber) { "#$existingIssueNumber" } else { 'none' }
    Write-Host "DRY-RUN: action=$action, issue=$issueRef, ruleSurfaceDrifted=$ruleSurfaceDrifted"
    if ($action -eq 'create') {
        $assigneeDisplay = if (-not [string]::IsNullOrWhiteSpace($resolvedNotifyUser)) { $resolvedNotifyUser } else { 'none' }
        Write-Host "DRY-RUN Assignee: $assigneeDisplay"
    }
    if (-not [string]::IsNullOrWhiteSpace($driftFingerprint)) {
        $existingFpDisplay = if (-not [string]::IsNullOrWhiteSpace($existingFingerprint)) { $existingFingerprint } else { 'none' }
        Write-Host "DRY-RUN Fingerprint: $driftFingerprint (existing=$existingFpDisplay)"
    }
    if (-not [string]::IsNullOrWhiteSpace($title)) {
        Write-Host "DRY-RUN Title: $title"
    }
    if (-not [string]::IsNullOrWhiteSpace($body)) {
        if (-not [string]::IsNullOrWhiteSpace($DryRunOutputPath)) {
            Write-Utf8NoBomFile -Path $DryRunOutputPath -Content $body
        }
        Write-Host '--- DRY-RUN BODY START ---'
        Write-Host $body.TrimEnd()
        Write-Host '--- DRY-RUN BODY END ---'
    }
    if (-not [string]::IsNullOrWhiteSpace($updateComment)) {
        Write-Host '--- DRY-RUN UPDATE COMMENT START ---'
        Write-Host $updateComment.TrimEnd()
        Write-Host '--- DRY-RUN UPDATE COMMENT END ---'
    }
    elseif (-not [string]::IsNullOrWhiteSpace($closeComment)) {
        if (-not [string]::IsNullOrWhiteSpace($DryRunOutputPath)) {
            Write-Utf8NoBomFile -Path $DryRunOutputPath -Content ($closeComment + "`n")
        }
        Write-Host "DRY-RUN Close Comment: $closeComment"
    }

    Write-Host "Upstream issue sync: action=$action, ruleSurfaceDrifted=$ruleSurfaceDrifted, issue=$issueRef, dryRun=True"
    exit 0
}

$targetIssueRef = if ($null -ne $existingIssueNumber) { "#$existingIssueNumber" } else { 'none' }

switch ($action) {
    'create' {
        $tempPath = Join-Path ([System.IO.Path]::GetTempPath()) "sdd_upstream_watch_issue_$([guid]::NewGuid().ToString('N')).md"
        try {
            Write-Utf8NoBomFile -Path $tempPath -Content $body
            $createArgs = @('issue', 'create', '--repo', $Repository, '--title', $title, '--body-file', $tempPath)
            if (-not [string]::IsNullOrWhiteSpace($resolvedNotifyUser)) {
                $createArgs += @('--assignee', $resolvedNotifyUser)
            }
            $createdUrl = (& gh @createArgs | Out-String).Trim()
            if ($LASTEXITCODE -ne 0) {
                throw "gh issue create failed for '$Repository' (exit $LASTEXITCODE)."
            }
            if ($createdUrl -match '/issues/(\d+)$') {
                $targetIssueRef = "#$($Matches[1])"
            }
            Write-Host "Created upstream tracking issue: $createdUrl"
        }
        finally {
            if (Test-Path -LiteralPath $tempPath) {
                Remove-Item -LiteralPath $tempPath -Force
            }
        }
    }
    'update' {
        $tempPath = Join-Path ([System.IO.Path]::GetTempPath()) "sdd_upstream_watch_issue_$([guid]::NewGuid().ToString('N')).md"
        $commentTempPath = Join-Path ([System.IO.Path]::GetTempPath()) "sdd_upstream_watch_comment_$([guid]::NewGuid().ToString('N')).md"
        try {
            Write-Utf8NoBomFile -Path $tempPath -Content $body
            Write-Utf8NoBomFile -Path $commentTempPath -Content $updateComment
            & gh issue edit $existingIssueNumber --repo $Repository --title $title --body-file $tempPath | Out-Host
            if ($LASTEXITCODE -ne 0) {
                throw "gh issue edit #$existingIssueNumber failed for '$Repository' (exit $LASTEXITCODE)."
            }
            & gh issue comment $existingIssueNumber --repo $Repository --body-file $commentTempPath | Out-Host
            if ($LASTEXITCODE -ne 0) {
                throw "gh issue comment #$existingIssueNumber failed for '$Repository' (exit $LASTEXITCODE)."
            }
            Write-Host "Updated upstream tracking issue #$existingIssueNumber and posted drift change comment."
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
        & gh issue close $existingIssueNumber --repo $Repository --reason completed --comment $closeComment | Out-Host
        if ($LASTEXITCODE -ne 0) {
            throw "gh issue close #$existingIssueNumber failed for '$Repository' (exit $LASTEXITCODE)."
        }
        Write-Host "Closed resolved upstream tracking issue #$existingIssueNumber."
    }
    'noop' {
        if ($ruleSurfaceDrifted -gt 0) {
            Write-Host "Upstream drift unchanged for issue #$existingIssueNumber (fingerprint=$driftFingerprint); skipping edit and comment."
        }
        else {
            Write-Host 'No upstream drift detected and no open tracking issue to close.'
        }
    }
}

Write-Host "Upstream issue sync: action=$action, ruleSurfaceDrifted=$ruleSurfaceDrifted, issue=$targetIssueRef, dryRun=False"
exit 0
