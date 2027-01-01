# Requires PowerShell 7 and an independently reviewed, exact generated plan
# hash from the disposable package. Starts one isolated actual app instance,
# never installs, discovers media, or launches Manager/Companion directly.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Parent,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ApprovedPlanSha256,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [ValidateRange(1024,65535)][int]$Port = 5097,
    [ValidateSet('complete','cancel','cancel-reproof')][string]$Disposition = 'complete',
    [switch]$FullTitleSynthetic
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Require([bool]$Condition,[string]$Message) { if (-not $Condition) { throw $Message } }
function Canonical([string]$Path) {
    Require ([IO.Path]::IsPathFullyQualified($Path) -and [IO.Path]::GetFullPath($Path) -ceq $Path) 'Canonical absolute path required.'
    return $Path
}
function HashFile([string]$Path) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function SourceInventory([string]$Root) {
    $entries = @(Get-ChildItem -LiteralPath $Root -Force | Sort-Object Name)
    Require ($entries.Count -gt 0 -and $entries.Count -le 64) 'Bounded generated source inventory required.'
    $result = [ordered]@{}
    foreach ($entry in $entries) {
        Require (-not $entry.PSIsContainer -and ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 -and $entry.Length -le 64MB) 'Unexpected generated source inventory entry.'
        $result[$entry.Name] = [ordered]@{ bytes=$entry.Length;sha256=(HashFile $entry.FullName) }
    }
    return ConvertTo-Json -InputObject $result -Depth 4 -Compress
}
function ChildPath([string]$Root,[string]$Relative) {
    Require ($Relative -notmatch '(^[\\/]|:|(^|[\\/])\.\.?([\\/]|$))') 'Unsafe relative package path.'
    $result = [IO.Path]::GetFullPath((Join-Path $Root $Relative))
    Require ($result.StartsWith($Root + '\',[StringComparison]::OrdinalIgnoreCase)) 'Package path escapes root.'
    return $result
}
Require ($IsWindows -and [Environment]::Is64BitProcess) 'Windows x64 qualification only.'
$Package = Canonical $Package; $Parent = Canonical $Parent; $EvidenceDirectory = Canonical $EvidenceDirectory
$parentPattern = if ($FullTitleSynthetic) { '^library-candidate-full-title-[a-f0-9]{32}$' } else { '^library-candidate-managed-qualification-[a-f0-9]{32}$' }
Require ((Split-Path $Parent -Leaf) -cmatch $parentPattern) 'Exact isolated generated test parent required.'
Require (-not (Test-Path -LiteralPath $EvidenceDirectory)) 'Fresh evidence directory required.'
Require (-not $EvidenceDirectory.StartsWith($Parent + '\',[StringComparison]::OrdinalIgnoreCase) -and $EvidenceDirectory -cne $Parent) 'Evidence must stay outside the exact prepared scratch parent.'
Require (-not $EvidenceDirectory.StartsWith($Package + '\',[StringComparison]::OrdinalIgnoreCase) -and $EvidenceDirectory -cne $Package) 'Evidence must stay outside the verified package.'
$planPath = Join-Path $Parent 'managed-candidate-plan.json'
Require ((HashFile $planPath) -ceq $ApprovedPlanSha256) 'Approved exact plan bytes differ.'
$plan = Get-Content -LiteralPath $planPath -Raw | ConvertFrom-Json -Depth 64
if ($FullTitleSynthetic) {
    Require ($null -ne $plan.PSObject.Properties['scope'] -and $plan.scope -ceq 'admin-reviewed-strict-full-title-v1' -and
        $null -ne $plan.PSObject.Properties['approvedUntilUtc'] -and [DateTimeOffset]$plan.approvedUntilUtc -gt [DateTimeOffset]::UtcNow) 'Exact unexpired full-title scope required.'
} else { Require ($null -eq $plan.PSObject.Properties['scope']) 'Generated fixture scope must stay distinct.' }
$manifest = Get-Content -LiteralPath (Join-Path $Package 'manifest.json') -Raw | ConvertFrom-Json -Depth 64
Require ($plan.installationCommit -ceq $manifest.source_commit -and $plan.installationTree -ceq $manifest.git_tree) 'Plan/package provenance differs.'
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($record in $manifest.files) {
    Require ($seen.Add($record.path)) 'Duplicate package manifest path.'
    $file = Get-Item -LiteralPath (ChildPath $Package $record.path)
    Require (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 -and -not $file.PSIsContainer -and $file.Length -eq $record.bytes -and (HashFile $file.FullName) -ceq $record.sha256) 'Manifest file mismatch.'
}
$all = @(Get-ChildItem -LiteralPath $Package -Recurse -Force)
Require (@($all | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 }).Count -eq 0) 'Reparse package entry refused.'
Require (@($all | Where-Object { -not $_.PSIsContainer }).Count -eq $seen.Count + 1) 'Unexpected package file count.'
Require ($plan.managerExecutable -ceq (Join-Path $Package 'manager\Library.Manager.exe') -and $plan.companionExecutable -ceq (Join-Path $Package 'companion\Library.Companion.exe')) 'Plan apphosts must use the exact verified package.'
Require ((HashFile $plan.managerExecutable) -ceq $plan.managerSha256 -and (HashFile $plan.companionExecutable) -ceq $plan.companionSha256) 'Plan executable pin differs.'
$fixture = Split-Path $plan.invocationPath -Parent
$fixturePattern = if ($FullTitleSynthetic) { '^invocation$' } else { '^avc-reviewed-pps-synthetic-[a-f0-9]{32}$' }
Require ((Split-Path $fixture -Parent) -ceq $Parent -and (Split-Path $fixture -Leaf) -cmatch $fixturePattern) 'Exact generated invocation fixture required.'
Require ((HashFile $plan.invocationPath) -ceq $plan.invocationBytesSha256) 'Approved invocation bytes differ.'
if ($FullTitleSynthetic) {
    $invocation = Get-Content -LiteralPath $plan.invocationPath -Raw | ConvertFrom-Json -Depth 64
    $sourceRoot = @($invocation.configuration.roots | Where-Object { $_.id -ceq 'source' -and $_.role -ceq 'source' })
    Require ($sourceRoot.Count -eq 1 -and (Split-Path $sourceRoot[0].path -Leaf) -ceq 'source' -and
        (Split-Path (Split-Path $sourceRoot[0].path -Parent) -Leaf) -cmatch '^avc-reviewed-pps-synthetic-[a-f0-9]{32}$' -and
        (Split-Path (Split-Path (Split-Path $sourceRoot[0].path -Parent) -Parent) -Leaf) -cmatch '^library-candidate-full-title-synthetic-source-[a-f0-9]{32}$') 'Only separately generated external source roots may be qualified by this runner.'
    $sourceParent = Split-Path (Split-Path $sourceRoot[0].path -Parent) -Parent
    Require (-not $EvidenceDirectory.StartsWith($sourceParent + '\',[StringComparison]::OrdinalIgnoreCase) -and
        $EvidenceDirectory -ine $sourceParent) 'Evidence must stay outside separately generated source scratch.'
    $source = Join-Path $sourceRoot[0].path 'invented.mkv'
    $proof = Get-Content -LiteralPath (Join-Path $fixture 'source-proof.json') -Raw | ConvertFrom-Json -Depth 64
    Require ($plan.command.sourceReview.review.source.relativePath -ceq 'invented.mkv' -and $proof.core.frames.count -eq 48 -and
        $proof.containerPps.variantCount -eq 2 -and (HashFile (Join-Path $fixture 'source-proof.json')) -ceq $plan.generatedEvidenceSha256) 'Expected exact generated proof inside full-title scope.'
} else { $source = Join-Path $fixture 'source\invented.mkv' }
$stage = Join-Path $fixture 'receipt-worker-stage'
$sourceSha = HashFile $source
$sourceInventory = SourceInventory (Split-Path $source -Parent)
Require ($sourceSha -ceq $plan.command.sourceReview.review.source.sha256) 'Generated source differs before launch.'
Require (@(Get-ChildItem -LiteralPath $stage -Force).Count -eq 0) 'Fresh empty staged output required.'
Require (@(Get-ChildItem -LiteralPath $Parent -Force).Count -eq 2) 'Prepared parent must contain only plan and fixture.'
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$Port)
try { $listener.Start() } finally { $listener.Stop() }
New-Item -ItemType Directory -Path $EvidenceDirectory -ErrorAction Stop | Out-Null
$base = "http://127.0.0.1:$Port"
$startInfo = [Diagnostics.ProcessStartInfo]::new((Join-Path $Package 'api\Library.Api.exe'))
$startInfo.UseShellExecute = $false; $startInfo.CreateNoWindow = $true
$startInfo.WorkingDirectory = Join-Path $Package 'api'
$startInfo.RedirectStandardOutput = $true; $startInfo.RedirectStandardError = $true
foreach ($key in @($startInfo.Environment.Keys)) {
    if ($key -match '^(Library__|LIBRARY_|ASPNETCORE_|DOTNET_ENVIRONMENT$|Kestrel__)') { [void]$startInfo.Environment.Remove($key) }
}
$startInfo.Environment['ASPNETCORE_ENVIRONMENT'] = if ($FullTitleSynthetic) { 'CandidateFullTitle' } else { 'CandidateQualification' }
if ($FullTitleSynthetic) { $startInfo.Environment['Library__CandidateFullTitleScope'] = 'true' }
$startInfo.Environment['Library__CandidateQueueFixture'] = 'true'
$startInfo.Environment['Library__ExecutionBackend'] = 'windows-worker'
$startInfo.Environment['Library__DataPath'] = Join-Path $Parent 'catalog'
$startInfo.Environment['Library__CandidateManagedPlanPath'] = $planPath
$startInfo.Environment['Library__CandidateManagedPlanSha256'] = $ApprovedPlanSha256
$startInfo.Environment['DOTNET_GENERATE_ASPNET_CERTIFICATE'] = 'false'
$startInfo.Environment['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = Join-Path $EvidenceDirectory 'private-bundle-cache'
$startInfo.ArgumentList.Add('--urls'); $startInfo.ArgumentList.Add($base)
$proc = $null; $stdout = $null; $stderr = $null
$script:qualificationPhase = 'startup-launch'
$script:lastHttp = $null; $script:lastObservation = $null; $script:failure = $null
$script:httpSequence = 0
$httpTrace = [Collections.Generic.Queue[object]]::new()
$hostResult = [ordered]@{ started=$false; exitedBeforeStop=$false; stopRequested=$false; stopped=$false; exitCode=$null; startupCategory=$null }
$knownCategories = @('local-request-refused','terminal-operation-timeout','terminal-witness-integrity-refused','terminal-witness-io-refused','terminal-state-database-refused','candidate-state-refused')
function ErrorClass([Exception]$FailureException) {
    if ($FailureException -is [TimeoutException] -or $FailureException -is [OperationCanceledException]) { return 'timeout-or-cancelled' }
    if ($FailureException -is [Net.Http.HttpRequestException]) { return 'http-transport-refused' }
    if ($FailureException -is [IO.InvalidDataException]) { return 'invalid-data' }
    if ($FailureException -is [IO.IOException]) { return 'io-refused' }
    return 'assertion-or-runtime-refused'
}
function MarkFailure([Exception]$FailureException) {
    if ($null -eq $script:failure) {
        $script:failure = [ordered]@{ phase=$script:qualificationPhase; category=(ErrorClass $FailureException); lastHttp=$script:lastHttp; lastObservation=$script:lastObservation }
    }
}
function RecordHttp([string]$Method,[string]$RouteClass,[object]$Status,[string]$Category) {
    $script:httpSequence++
    $entry = [ordered]@{ sequence=$script:httpSequence; utc=[DateTimeOffset]::UtcNow.ToString('o'); phase=$script:qualificationPhase; method=$Method; routeClass=$RouteClass; status=$Status; category=$Category }
    if ($httpTrace.Count -ge 128) { [void]$httpTrace.Dequeue() }
    $httpTrace.Enqueue($entry); $script:lastHttp = $entry
}
function HttpCategory($Response) {
    $status = [int]$Response.StatusCode
    if ($status -ge 200 -and $status -lt 300) { return 'accepted' }
    # Never log response body, headers, arbitrary server strings, URLs, tokens,
    # exception messages or paths. Interpret only fixed protocol codes from a
    # small JSON error; other responses are classified by HTTP status family.
    if ($Response.Content -is [string] -and $Response.Content.Length -le 4096) {
        try {
            $body = $Response.Content | ConvertFrom-Json -AsHashtable -Depth 8
            if ($body -is [Collections.IDictionary] -and $body.Contains('category') -and $body['category'] -is [string] -and $body['category'] -cin $knownCategories) { return $body['category'] }
        } catch { }
    }
    if ($status -eq 403) { return 'forbidden' }
    if ($status -eq 404) { return 'not-found' }
    if ($status -eq 409) { return 'conflict' }
    if ($status -eq 415) { return 'unsupported-content-type' }
    if ($status -ge 400 -and $status -lt 500) { return 'http-client-refusal' }
    if ($status -ge 500 -and $status -lt 600) { return 'http-server-refusal' }
    return 'unexpected-http-status'
}
function StartupCategory([string]$Text) {
    # Inspect a bounded prefix solely for known startup refusals. Never write
    # the raw console streams or even a fragment of their content to evidence.
    $prefix = $Text.Substring(0,[Math]::Min(16384,$Text.Length))
    if ($prefix.Contains('Candidate fixture requires explicit isolated qualification mode')) { return 'fixture-environment-refused' }
    if ($prefix.Contains('Managed qualification scratch must contain only')) { return 'managed-scratch-refused' }
    if ($prefix.Contains('Managed candidate plan:')) { return 'approved-plan-refused' }
    if ($prefix.Contains('Candidate fixture requires a canonical dedicated catalog path')) { return 'catalog-path-refused' }
    if ($prefix.Contains('Candidate fixture requires a fresh empty named scratch parent')) { return 'scratch-parent-refused' }
    if ($prefix.Contains('Address already in use') -or $prefix.Contains('Failed to bind to address')) { return 'loopback-bind-refused' }
    if ($prefix.Contains('Unhandled exception')) { return 'startup-exception-unclassified' }
    return 'startup-output-unclassified'
}
function WriteFailureDiagnostic {
    if ($null -eq $script:failure) { return }
    $diagnostic = [ordered]@{ passed=$false; browserTested=$false; disposition=$Disposition; failure=$script:failure; host=$hostResult; httpRequests=$script:httpSequence; httpTail=@($httpTrace.ToArray()) }
    $diagnostic | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'managed-qualification-failure.json') -Encoding utf8NoBOM
}
$checks = [Collections.Generic.List[string]]::new()
$observations = [Collections.Generic.List[object]]::new()
$observedChildren = [ordered]@{ manager = [Collections.Generic.HashSet[int]]::new(); companion = [Collections.Generic.HashSet[int]]::new() }
$terminal = $false
$hostStopped = $false
$summary = $null
$token = $null
$jobId = [string]$plan.command.jobId
function Request([string]$Method,[string]$Route,[object]$Body=$null,[string]$ControlToken='') {
    Require ($Route.StartsWith('/api/')) 'Exact local API path required.'
    $headers = @{ Origin = $base }
    if ($ControlToken) { $headers['X-Qualification-Control'] = $ControlToken }
    $parameters = @{ Method=$Method; Uri=$base+$Route; Headers=$headers; NoProxy=$true; SkipHttpErrorCheck=$true; TimeoutSec=10 }
    if ($null -ne $Body) { $parameters['Body'] = ConvertTo-Json -InputObject $Body -Depth 64 -Compress; $parameters['ContentType'] = 'application/json' }
    $routeClass = if ($Route -ceq '/api/health') { 'health' } elseif ($Route -ceq '/api/execution') { 'execution-mode' } elseif ($Route -ceq '/api/native-candidates') { 'candidate-state' } elseif ($Route -ceq "/api/native-candidates/$jobId/start") { 'candidate-start' } elseif ($Route -ceq "/api/native-candidates/$jobId/control") { 'candidate-control' } else { 'unexpected-route' }
    Require ($routeClass -cne 'unexpected-route') 'Unexpected qualification request route.'
    try {
        $response = Invoke-WebRequest @parameters
        RecordHttp $Method $routeClass ([int]$response.StatusCode) (HttpCategory $response)
        return $response
    } catch {
        RecordHttp $Method $routeClass $null (ErrorClass $_.Exception)
        throw
    }
}
function State {
    $response = Request GET '/api/native-candidates'
    Require ($response.StatusCode -eq 200) 'Managed candidate state unavailable.'
    $view = $response.Content | ConvertFrom-Json -Depth 64
    Require ($view.mode -ceq 'managed-native' -and @($view.jobs).Count -eq 1 -and $view.jobs[0].jobId -ceq $jobId -and $view.jobs[0].commandSha256 -ceq $plan.commandSha256) 'Unexpected actual managed job identity.'
    if ($FullTitleSynthetic) { Require ($view.scope -ceq $plan.scope -and $view.approvedUntilUtc -eq $plan.approvedUntilUtc) 'Actual full-title scope/lifetime not bound to review.' }
    return $view
}
function PackagedChildren {
    return @(Get-Process -Name 'Library.Manager','Library.Companion' -ErrorAction SilentlyContinue | Where-Object { $_.Path -in @($plan.managerExecutable,$plan.companionExecutable) })
}
function Observe($View) {
    foreach ($child in @(PackagedChildren)) {
        if ($child.Path -ieq $plan.managerExecutable) { [void]$observedChildren.manager.Add($child.Id) }
        elseif ($child.Path -ieq $plan.companionExecutable) { [void]$observedChildren.companion.Add($child.Id) }
    }
    $job = $View.jobs[0]; $snapshot = $job.snapshot
    $safeStatus = if ($snapshot.state.status -cin @('queued','running','cancel-requested','cancelled','review-required','candidate-completed','paused')) { $snapshot.state.status } else { 'unknown' }
    $safePhase = if ($null -eq $snapshot.progress) { $null } elseif ($snapshot.progress.phase -cin @('hashing-source','preflight-inventory','preflight-frames','preflight-packets','encoding','verify-inventory','verify-frames','verify-packets','verify-dts-packets','verify-dts-frames','verify-decode','verify-hashes','publishing','reconciling','candidate-ready')) { $snapshot.progress.phase } else { 'other-native-phase' }
    $receiptVerification = if ($null -ne $snapshot.PSObject.Properties['receiptVerification']) { $snapshot.receiptVerification } else { $null }
    $safeReceiptPhase = if ($null -eq $receiptVerification) { $null } elseif ($receiptVerification.phase -cin @('receipt-hash-before','preflight-inventory','preflight-frames','preflight-packets','verify-inventory','verify-frames','verify-packets','verify-decode','verify-hashes','receipt-hash-after')) { $receiptVerification.phase } else { 'other-receipt-phase' }
    $script:lastObservation = [ordered]@{ status=$safeStatus; revision=$snapshot.state.revision; nativePhase=$safePhase; receiptPhase=$safeReceiptPhase }
    $record = [ordered]@{ utc=[DateTimeOffset]::UtcNow.ToString('o'); status=$snapshot.state.status; revision=$snapshot.state.revision; progress=$snapshot.progress; receiptVerification=$receiptVerification; launchPending=$job.launchPending }
    if ($observations.Count -eq 0 -or $observations[$observations.Count-1].revision -ne $record.revision) { $observations.Add($record) }
}
try {
    $proc = [Diagnostics.Process]::Start($startInfo)
    $hostResult.started = $true
    $stdout = $proc.StandardOutput.ReadToEndAsync(); $stderr = $proc.StandardError.ReadToEndAsync()
    $script:qualificationPhase = 'startup-health'
    $until = [DateTimeOffset]::UtcNow.AddSeconds(45)
    do {
        Require (-not $proc.HasExited) 'Isolated API exited before readiness.'
        try { $health = Request GET '/api/health'; if ($health.StatusCode -eq 200) { break } } catch { }
        Start-Sleep -Milliseconds 250
    } while ([DateTimeOffset]::UtcNow -lt $until)
    Require ($null -ne $script:lastHttp -and $script:lastHttp.routeClass -ceq 'health' -and $script:lastHttp.status -eq 200) 'Isolated API readiness deadline expired.'
    $script:qualificationPhase = 'execution-mode'
    $executionResponse = Request GET '/api/execution'
    Require ($executionResponse.StatusCode -eq 200) 'Qualification execution mode unavailable.'
    $execution = $executionResponse.Content | ConvertFrom-Json
    Require ($execution.candidateQueueEnabled -eq $true -and $execution.backend -ceq 'windows-worker' -and -not $execution.localExecution -and -not $execution.mediaTransfer) 'Explicit isolated app gate did not activate.'
    $script:qualificationPhase = 'initial-state'
    $view = State; $token = $view.controlToken; $initial = $view.jobs[0].snapshot
    Require ($initial.state.status -ceq 'queued' -and $view.jobs[0].launchAllowed -eq $true -and $null -eq $initial.claim) 'Actual queued binding must be unclaimed before approval.'
    $route = "/api/native-candidates/$jobId/start"
    $request = @{ expectedRevision=$initial.state.revision; commandSha256=$plan.commandSha256 }
    $script:qualificationPhase = 'negative-start-checks'
    foreach ($case in @(
        @{ body=$request; token=''; status=403 },
        @{ body=$request; token='wrong'; status=403 },
        @{ body=@{expectedRevision=$initial.state.revision; commandSha256=('f'*64)}; token=$token; status=409 },
        @{ body=@{expectedRevision=$initial.state.revision+1; commandSha256=$plan.commandSha256}; token=$token; status=409 }
    )) {
        Require ((Request POST $route $case.body $case.token).StatusCode -eq $case.status) 'Wrong token, stale revision, or wrong command was not refused.'
        $still = (State).jobs[0].snapshot
        Require ($still.state.revision -eq $initial.state.revision -and $still.state.status -ceq 'queued' -and $null -eq $still.claim) 'Refused start changed durable job.'
    }
    $checks.Add('unauthorized, wrong-digest and stale start refused without durable mutation')
    Observe $view
    $script:qualificationPhase = 'approved-start'
    Require ((Request POST $route $request $token).StatusCode -eq 202) 'Exact approved launch did not return accepted.'
    $checks.Add('exact approved launch accepted once')
    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(25)
    $completed = $null; $candidateSha = $null; $claimId = $null
    if ($Disposition -in @('cancel','cancel-reproof')) {
        $script:qualificationPhase = if ($Disposition -eq 'cancel-reproof') { 'awaiting-receipt-reproof' } else { 'awaiting-native-progress' }
        # Wait for actual authenticated durable progress or reproof phase.
        # Never manufacture cancellation if the small fixture completes first.
        do {
            Require (-not $proc.HasExited) 'Actual API exited during native qualification.'
            $view = State; Observe $view; $snapshot = $view.jobs[0].snapshot
            Require ($snapshot.state.status -ceq 'running') 'Cancellation gate raced completion/refusal before intent.'
            if ($Disposition -eq 'cancel-reproof') {
                if ($null -ne $snapshot.PSObject.Properties['receiptVerification'] -and $null -ne $snapshot.receiptVerification) { break }
            } elseif ($null -ne $snapshot.progress) { break }
            Start-Sleep -Milliseconds 50
        } while ([DateTimeOffset]::UtcNow -lt $deadline)
        Require ($null -ne $snapshot.progress -and $null -ne $snapshot.claim) 'No real native progress/claim observed before cancellation.'
        $claimId = $snapshot.claim.claimId
        if ($Disposition -eq 'cancel-reproof') {
            Require ($null -ne $snapshot.PSObject.Properties['receiptVerification'] -and $null -ne $snapshot.receiptVerification -and
                $snapshot.progress.phase -ceq 'candidate-ready' -and $snapshot.progress.completedMilestones -eq 11 -and
                $snapshot.receiptVerification.sequence -gt 0 -and $null -eq $snapshot.completedCandidate) 'No actual nonterminal receipt reproof observed before cancellation.'
            $checks.Add('actual witnessed nonterminal receipt reproof observed before exact cancellation')
        }
        $script:qualificationPhase = 'cancel-intent'
        $cancelAccepted = $false
        for ($attempt=0; $attempt -lt 5; $attempt++) {
            Require ($snapshot.state.status -ceq 'running' -and $snapshot.claim.claimId -ceq $claimId) 'Exact active claim changed before cancel intent.'
            $revision = $snapshot.state.revision
            $response = Request POST "/api/native-candidates/$jobId/control" @{expectedRevision=$revision;action='cancel'} $token
            if ($response.StatusCode -eq 200) { $cancelAccepted = $true; break }
            Require ($response.StatusCode -eq 409) 'Exact revision cancellation refused unexpectedly.'
            $view = State; Observe $view; $snapshot = $view.jobs[0].snapshot
            Require ($snapshot.state.status -ceq 'running' -and $snapshot.state.revision -gt $revision) 'Only a stale revision while still running may refresh the cancel intent.'
        }
        Require $cancelAccepted 'Bounded revision cancellation never accepted.'
        $checks.Add('actual native progress observed; exact revision cancel request accepted')
        $script:qualificationPhase = 'awaiting-cancel'
        do {
            Require (-not $proc.HasExited) 'Actual API exited during cancellation.'
            $view = State; Observe $view; $snapshot = $view.jobs[0].snapshot
            if ($snapshot.state.status -ceq 'review-required') { break }
            Require ($snapshot.state.status -ceq 'cancel-requested') 'Cancellation did not retain the active claim for review.'
            Start-Sleep -Milliseconds 100
        } while ([DateTimeOffset]::UtcNow -lt $deadline)
        Require ($snapshot.state.status -ceq 'review-required' -and $snapshot.reviewReason -ceq 'cancelled-unconfirmed' -and $snapshot.claim.claimId -ceq $claimId -and $null -eq $snapshot.completedCandidate -and $null -eq $snapshot.quarantinedResult) 'Authenticated cancellation did not retain the exact claim and refuse terminal receipt.'
        if ($Disposition -eq 'cancel-reproof') {
            Require ($null -ne $snapshot.PSObject.Properties['receiptVerification'] -and $null -ne $snapshot.receiptVerification) 'Cancelled reproof lost historical verification evidence.'
        }
        $checks.Add('authenticated cancelled-unconfirmed review retained; no completed or quarantined receipt')
    } else {
        $script:qualificationPhase = 'awaiting-completion'
        Require ((Request POST $route $request $token).StatusCode -eq 409) 'Duplicate launch was not refused.'
        do {
            Require (-not $proc.HasExited) 'Actual API exited during native qualification.'
            $view = State; Observe $view; $snapshot = $view.jobs[0].snapshot
            if ($snapshot.state.status -ceq 'candidate-completed') { break }
            Require ($snapshot.state.status -notin @('review-required','cancelled')) 'Native candidate ended in retained review/refusal, not completion.'
            Start-Sleep -Milliseconds 250
        } while ([DateTimeOffset]::UtcNow -lt $deadline)
        Require ($snapshot.state.status -ceq 'candidate-completed' -and $null -ne $snapshot.completedCandidate -and $null -eq $snapshot.quarantinedResult) 'Actual native candidate-only completion not observed.'
        $completed = $snapshot.completedCandidate
        Require ($null -ne $snapshot.claim) 'Completed snapshot is missing its bound historical claim.'
        $claimId = $snapshot.claim.claimId
        Require ($completed.archiveEligible -eq $false -and $completed.executable -eq $false -and $completed.signedReceiptSha256 -cmatch '^[a-f0-9]{64}$' -and $completed.nativeResultSha256 -cmatch '^[a-f0-9]{64}$') 'Candidate receipt must remain non-archive/non-executable.'
        Require ($snapshot.progress.phase -ceq 'candidate-ready' -and $snapshot.progress.completedMilestones -eq 11 -and $snapshot.progress.totalMilestones -eq 11) 'Final native milestones differ.'
        Require ($null -ne $snapshot.PSObject.Properties['receiptVerification'] -and
            $null -ne $snapshot.receiptVerification -and $snapshot.receiptVerification.phase -ceq 'receipt-hash-after' -and
            $snapshot.receiptVerification.sessionId -ceq $completed.sessionId -and
            $snapshot.receiptVerification.observedUtc -ceq $snapshot.lastContactUtc) 'Actual witnessed final reproof phase is missing or differs from signed receipt.'
        $checks.Add('actual authenticated receipt reproof phase and last contact persisted without terminal inference')
        $candidate = $completed.candidate
        Require ($candidate.rootId -ceq 'stage' -and $candidate.relativePath -cmatch '^.*\.mkv$' -and $candidate.relativePath -notmatch '[\\/:]') 'Exact local staging candidate path required.'
        $candidateFile = Join-Path $stage $candidate.relativePath
        Require ((HashFile $candidateFile) -ceq $candidate.sha256 -and (Get-Item -LiteralPath $candidateFile).Length -eq $candidate.observation.bytes) 'Published candidate bytes/observation differ.'
        $candidateSha = $candidate.sha256
        $checks.Add('native progress and candidate-only terminal receipt verified; exact staged bytes')
    }
    $script:qualificationPhase = 'terminal-validation'
    Require ((HashFile $source) -ceq $sourceSha -and (SourceInventory (Split-Path $source -Parent)) -ceq $sourceInventory -and (HashFile $planPath) -ceq $ApprovedPlanSha256 -and (HashFile $plan.invocationPath) -ceq $plan.invocationBytesSha256) 'Original source inventory or reviewed plan changed.'
    Require ((Request POST $route @{expectedRevision=$snapshot.state.revision;commandSha256=$plan.commandSha256} $token).StatusCode -eq 409) 'Duplicate start after observed disposition was not refused.'
    if ($FullTitleSynthetic) {
        Require ((HashFile (Join-Path $fixture 'source-proof.json')) -ceq $plan.generatedEvidenceSha256) 'Exact approved source proof changed.'
        Require ([DateTimeOffset]$snapshot.claim.expiresUtc -eq [DateTimeOffset]$plan.approvedUntilUtc) 'Claim lifetime differs from exact approved plan.'
        $checks.Add('exact full-title approval expiry and source-proof bytes preserved')
    }
    $checks.Add('all bounded generated source files intact; final duplicate start refused')
    $terminal = $true
    $script:qualificationPhase = 'child-exit'
    $childDeadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
    while (@(PackagedChildren).Count -ne 0 -and [DateTimeOffset]::UtcNow -lt $childDeadline) { Start-Sleep -Milliseconds 250 }
    Require (@(PackagedChildren).Count -eq 0) 'Exact packaged Manager/Companion children did not exit after terminal receipt.'
    $diagnosticDeadline = [DateTimeOffset]::UtcNow.AddSeconds(10)
    do { $finalView = State; if ($null -ne $finalView.childDiagnostics) { break }; Start-Sleep -Milliseconds 100 } while ([DateTimeOffset]::UtcNow -lt $diagnosticDeadline)
    Require ($null -ne $finalView.childDiagnostics -and $null -ne $finalView.childDiagnostics.exitCode) 'Exact native child exit code unavailable.'
    if ($Disposition -in @('cancel','cancel-reproof')) { Require ($finalView.childDiagnostics.exitCode -ne 0) 'Authenticated cancellation requires nonzero child exit.' }
    else { Require ($finalView.childDiagnostics.exitCode -eq 0) 'Completed native candidate requires clean child exit.' }
    Require ($observedChildren.manager.Count -eq 1 -and $observedChildren.companion.Count -eq 1 -and $observedChildren.manager.Contains($finalView.childDiagnostics.processId)) 'Expected exactly one observed path-verified Manager and Companion PID, tied to native exit evidence.'
    $checks.Add('exact packaged Manager and Companion children observed and exited with expected disposition code')
    $finalReceiptObservation = if ($null -ne $snapshot.PSObject.Properties['receiptVerification']) { $snapshot.receiptVerification } else { $null }
    $summary = [ordered]@{ passed=$true; browserTested=$false; fullTitleSynthetic=[bool]$FullTitleSynthetic; sourceCommit=$manifest.source_commit; gitTree=$manifest.git_tree; planSha256=$ApprovedPlanSha256; commandSha256=$plan.commandSha256; originalSha256=$sourceSha; candidateSha256=$candidateSha; disposition=$Disposition; claimId=$claimId; reviewReason=$snapshot.reviewReason; childExitCode=$finalView.childDiagnostics.exitCode; managerPids=@($observedChildren.manager); companionPids=@($observedChildren.companion); completed=$completed; progress=$snapshot.progress; receiptVerification=$finalReceiptObservation; sourceInventory=($sourceInventory | ConvertFrom-Json); checks=$checks; observations=$observations }
} catch {
    MarkFailure $_.Exception
    throw "Managed qualification failed in phase $($script:failure.phase); see sanitized failure evidence."
} finally {
    $script:qualificationPhase = 'host-cleanup'
    try {
    if ($null -ne $proc) {
    $hostResult.exitedBeforeStop = $proc.HasExited
    if (-not $proc.HasExited) {
        # On failure never retry the worker. Ask the existing authorized queue
        # to cancel once; retain the entire scratch and any partial evidence.
        if (-not $terminal -and $token) {
            try {
                $last = State; $active = $last.jobs[0].snapshot
                if ($active.state.status -ceq 'running') { [void](Request POST "/api/native-candidates/$jobId/control" @{expectedRevision=$active.state.revision;action='cancel'} $token) }
                $until = [DateTimeOffset]::UtcNow.AddSeconds(45)
                do { Start-Sleep -Milliseconds 500; $last = State } while ($last.jobs[0].snapshot.state.status -in @('running','cancel-requested') -and [DateTimeOffset]::UtcNow -lt $until)
            } catch { }
        }
        # The candidate worker has its own bounded cancellation protocol. Stop
        # only the disposable API instance; do not target unrelated processes.
        if (-not $proc.HasExited -and @(PackagedChildren).Count -eq 0) { $hostResult.stopRequested=$true; $proc.Kill(); $proc.WaitForExit(10000) | Out-Null }
        elseif (-not $proc.HasExited) {
            [ordered]@{ apiProcessId=$proc.Id; reason='Native child exit uncertain; disposable host retained for review.' } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'host-retained.json') -Encoding utf8NoBOM
        }
    }
    if ($proc.HasExited) {
        $hostStopped = $true; $hostResult.stopped=$true; $hostResult.exitCode=$proc.ExitCode
        if ($null -ne $stdout -and $null -ne $stderr) {
            $outText=$stdout.GetAwaiter().GetResult(); $errText=$stderr.GetAwaiter().GetResult()
            if ($null -ne $script:failure -and $script:failure.phase -in @('startup-launch','startup-health','execution-mode')) { $hostResult.startupCategory=StartupCategory $errText; if ($hostResult.startupCategory -ceq 'startup-output-unclassified') { $hostResult.startupCategory=StartupCategory $outText } }
        }
    }
    $proc.Dispose()
    }
    } catch {
        MarkFailure $_.Exception
        throw "Managed qualification cleanup failed; see sanitized failure evidence."
    } finally {
        WriteFailureDiagnostic
    }
}
try {
$script:qualificationPhase = 'slot-verification'
Require ($terminal -and $hostStopped -and $null -ne $summary) 'Disposable host did not stop after verified terminal candidate; no passing evidence recorded.'
$slotMode = if ($Disposition -in @('cancel','cancel-reproof')) { 'retained' } else { 'completed' }
$slot = & "$Package\prep\NativeReceiptQualification.exe" --verify-managed-slot $Parent $ApprovedPlanSha256 $slotMode 2>$null
Require ($LASTEXITCODE -eq 0) 'Independent read-only durable active-slot verification refused.'
$expectedSlot = if ($Disposition -in @('cancel','cancel-reproof')) { 'MANAGED_SLOT=retained;terminal_receipts=0;source_reservations=preserved' } else { 'MANAGED_SLOT=released;terminal_receipts=1;source_reservations=preserved' }
Require ($slot -ceq $expectedSlot) 'Independent read-only active-slot evidence differs.'
$summary['durableSlotEvidence'] = $slot
$summary['externalWitnessMarkerMatched'] = $true
$summary['hostStopped'] = $true
$summary | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'managed-qualification.json') -Encoding utf8NoBOM
Write-Output "Invented-only managed candidate API qualification passed (browser not tested). Evidence: $EvidenceDirectory"
} catch {
    MarkFailure $_.Exception
    WriteFailureDiagnostic
    throw "Managed qualification failed in phase $($script:failure.phase); see sanitized failure evidence."
}
