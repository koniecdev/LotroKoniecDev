#Requires -Version 7.4
# Builds and signs the desktop app's installer for one release run on the owner's computer, with the
# Certum certificate that SimplySign Desktop offers there, and hands it to the run through a draft release
# (ADR-0082, amendment of 2026-12-14; runbook, "Cutting a desktop release").
#
# Run it from a clean checkout of the run's commit, after you read what changed in the files that run here
# since the last release you signed: the code of that commit runs next to your open SimplySign session. It
# never approves anything: you give both approvals in the browser. It never signs a re-run, and it refuses a
# run in which a job ran on a runner outside GitHub's own group, before the signing and again before MATCH;
# only a later job whose runner has no group yet is left to the hardware-key script (#1709). Next to MATCH
# it prints the line that checks the installer you download for the test install.
#
# Usage:   pwsh scripts/sign-desktop-installer.ps1 <run id> [-Thumbprint <the pinned one, while two are valid>]
# Needs:   gh, signed in with a token that has Actions read and Contents write and no right to approve a
#          deployment; Inno Setup 6 for all users; the Signing Tools of the Windows SDK; SimplySign Desktop
#          (runbook, "The signing computer").
# Exit:    0 = the run took exactly the installer signed here, 1 = anything else.
#
# Self-test: scripts/tests/desktop-release-signing.tests.ps1. Windows-only, so it has no .sh twin.
# Only the run id goes by position: a second word must never become one of the self-test's parameters.
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Position = 0)] [string] $RunId,
    # Only while a renewed certificate and the old one are both valid: the one DESKTOP_SIGNER_THUMBPRINT names.
    [string] $Thumbprint,
    # Only the self-test passes these: a stand-in for gh, how often to ask about the run, what its
    # self-signed files read, and a fixed folder for the files of the run.
    [string] $Gh = 'gh',
    [int] $PollSeconds = 15,
    [string] $ExpectedStatus = 'Valid',
    [string] $IssuerPattern = 'Certum',
    [string] $WorkFolder
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'ci\desktop-release-shared.ps1')

$Repo = 'koniecdev/LotroKoniecDev'
$WorkflowPath = '.github/workflows/desktop-release.yml'
$BuildJob = 'Build the app'
$TakeJob = 'Take the installer the owner signed'
$LaterJobs = @('Check the signatures, install and uninstall', 'Tag and publish the release')
$AppExe = 'LotroPoPolsku.exe'

function Invoke-GhJson([string[]] $Arguments) {
    $json = (& $Gh @Arguments) -join "`n"
    if ($LASTEXITCODE -ne 0) { throw "gh $($Arguments -join ' ') failed." }
    return $json | ConvertFrom-Json
}

# Every job record of every attempt, with total_count: Assert-GitHubRunners needs the earlier attempts.
function Get-RunJobs([string] $Id) {
    return Invoke-GhJson @('api', "repos/$Repo/actions/runs/$Id/jobs?filter=all&per_page=100")
}

# The records of the first attempt: the only one this script signs for.
function Select-FirstAttempt($Answer) {
    return @(@($Answer.jobs) | Where-Object { $null -ne $_ -and "$($_.run_attempt)" -ceq '1' })
}

# A re-run builds or takes the commit of its first attempt, so it is never signed (#1709).
function Assert-FirstAttempt($Run) {
    $property = $Run.PSObject.Properties['run_attempt']
    $attempt = if ($null -eq $property) { '' } else { "$($property.Value)" }
    if ($attempt -cnotmatch '^[0-9]+$') { throw "Run $($Run.id) names no run attempt." }
    if ($attempt -cne '1') { throw "Run $($Run.id) is attempt $attempt. A re-run is never signed: start a new run with Run workflow and sign that one." }
}

# A job that never got a runner has no runner and no step.
function Test-JobRan($Job) {
    return ($null -ne $Job.runner_id -and [int64] $Job.runner_id -gt 0) -or ($null -ne $Job.steps -and @($Job.steps).Count -gt 0)
}

function Test-HostedRecord($Job) {
    return $null -ne $Job.runner_group_id -and [int64] $Job.runner_group_id -eq 0 -and "$($Job.runner_group_name)" -ceq 'GitHub Actions'
}

# Refuses a run in which a job ran anywhere but on GitHub's own machines (#1709): the exe is signed here in
# your name. "Re-run failed jobs" lists a copy of each job it did not run again, with the same runner and no
# runner group, so such a copy passes only through its record in an earlier attempt. With $Names, a record of
# another job that has no runner group yet is skipped: the main flow names the two jobs that made and took the
# files, and a later job may only now be getting its runner. A record of any job in another group is refused.
# The hardware-key script checks every job once the run has ended.
function Assert-GitHubRunners($Answer, [string[]] $Names = @()) {
    $jobs = @(@($Answer.jobs) | Where-Object { $null -ne $_ })
    $total = $Answer.PSObject.Properties['total_count']
    if ($null -eq $total -or "$($total.Value)" -cnotmatch '^[0-9]+$') { throw 'The jobs of the run could not be read: no total count.' }
    if ([int64] "$($total.Value)" -gt $jobs.Count) { throw "The run has $($total.Value) job records, and only $($jobs.Count) could be read. Check its jobs by hand." }
    foreach ($job in $jobs) {
        if ($Names.Count -gt 0 -and "$($job.name)" -cnotin $Names -and $null -eq $job.runner_group_id) { continue }
        if (-not (Test-JobRan $job) -or (Test-HostedRecord $job)) { continue }
        if ($null -eq $job.runner_group_id -and $null -ne $job.runner_id) {
            $earlier = @($jobs | Where-Object { [int64] $_.run_attempt -lt [int64] $job.run_attempt -and "$($_.name)" -ceq "$($job.name)" -and "$($_.runner_id)" -ceq "$($job.runner_id)" -and (Test-HostedRecord $_) })
            if ($earlier.Count -gt 0) { continue }
        }
        $what = "The job '$($job.name)' of attempt $($job.run_attempt) ran on the runner '$($job.runner_name)' in the group '$($job.runner_group_name)'" -replace '[^ -~]', '?'
        throw "$what, not on GitHub's own machines. Find out who added that machine before you sign anything."
    }
}

# With no PIN window, any program of yours can sign through an open session. So the session opens only
# when this script is ready to sign, and closes right after.
function Assert-NoSigningClient {
    if (@(Get-Process -Name 'SimplySignDesktop' -ErrorAction SilentlyContinue).Count -gt 0) {
        throw 'SimplySign Desktop already runs. Close it (its tray icon, then Exit) and run this script again: it asks you to log in when it is ready to sign.'
    }
}

function Stop-SigningClient {
    $running = @(Get-Process -Name 'SimplySignDesktop' -ErrorAction SilentlyContinue)
    if ($running.Count -eq 0) { return }
    $client = $running[0].Path
    if ($client) {
        $closing = Start-Process -FilePath $client -ArgumentList '/close' -PassThru
        $null = $closing.WaitForExit(15000)
        Start-Sleep -Seconds 3
    }
    Get-Process -Name 'SimplySignDesktop' -ErrorAction SilentlyContinue | Stop-Process -Force
    Write-Host 'SimplySign Desktop is closed.'
}

# Returns the version of a release run of main that you started and that waits for an approval.
function Assert-Run($Run, [string] $Me) {
    if ("$($Run.path)" -cne $WorkflowPath) { throw "Run $($Run.id) is not a run of $WorkflowPath." }
    if ("$($Run.event)" -cne 'workflow_dispatch') { throw "Run $($Run.id) was not started with Run workflow." }
    if ("$($Run.head_branch)" -cne 'main') { throw "Run $($Run.id) is not a run of main." }
    if ("$($Run.status)" -cne 'waiting') { throw "Run $($Run.id) is $($Run.status), not waiting for an approval." }
    if ("$($Run.triggering_actor.login)" -cne $Me) { throw "Run $($Run.id) was started by $($Run.triggering_actor.login), not by you ($Me)." }
    # A re-run keeps the inputs of the first run, so the one who started that counts too.
    if ("$($Run.actor.login)" -cne $Me) { throw "Run $($Run.id) was first started by $($Run.actor.login), not by you ($Me)." }
    Assert-FirstAttempt $Run
    if ("$($Run.head_sha)" -cnotmatch '^[0-9a-f]{40}$') { throw "Run $($Run.id) names no commit." }
    if ("$($Run.display_title)" -cnotmatch '^Desktop release ((0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))$') {
        throw "Run $($Run.id) is titled '$($Run.display_title)', not 'Desktop release X.Y.Z'."
    }
    $version = $Matches[1]
    if ($version -eq '0.0.0') { throw 'Version 0.0.0 is never released.' }
    return $version
}

# The first approval, not the second: the app is built, the job that takes the installer waits for its
# approval, and the install test and the release have not started.
function Assert-FirstGate($Jobs) {
    $byName = @{}
    foreach ($job in @($Jobs)) { $byName["$($job.name)"] = $job }
    $build = $byName[$BuildJob]
    if ($null -eq $build -or "$($build.conclusion)" -cne 'success') { throw "The job '$BuildJob' has not succeeded." }
    $take = $byName[$TakeJob]
    if ($null -eq $take -or "$($take.status)" -cne 'waiting') { throw "The job '$TakeJob' does not wait for its approval: sign only while the run waits at its first approval." }
    foreach ($name in $LaterJobs) {
        # A job that waits for an earlier one may have no record yet.
        $later = $byName[$name]
        if ($null -ne $later -and "$($later.status)" -cnotin @('queued', 'pending', 'waiting')) { throw "The job '$name' is already $($later.status)." }
    }
}

# $Root is the checkout this script and the build script come from: the code that runs next to the session.
function Assert-Checkout([string] $Commit, [string] $Root) {
    $head = git -C $Root rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw "$Root is not a git checkout." }
    if ($head -cne $Commit) { throw "This checkout is at $head, not at the run's commit $Commit (git fetch origin, then git switch --detach $Commit)." }
    $changes = git -C $Root status --porcelain --untracked-files=all
    if ($LASTEXITCODE -ne 0) { throw 'git status failed.' }
    if ($changes) { throw "This checkout has changes or untracked files. Sign only from a clean checkout of the run's commit." }
    # Full ref names, so a tag called main changes nothing.
    git -C $Root fetch --quiet origin '+refs/heads/main:refs/remotes/origin/main'
    if ($LASTEXITCODE -ne 0) { throw 'git fetch origin main failed.' }
    git -C $Root merge-base --is-ancestor $Commit refs/remotes/origin/main
    if ($LASTEXITCODE -ne 0) { throw "The commit $Commit is not on origin/main." }
}

# A draft of a run that has ended holds a signed installer that no run will take. A draft of a run that
# GitHub cannot read stays: it may be one that has not ended.
function Remove-FinishedRunDrafts($Releases, [string] $CurrentTag) {
    # An empty list arrives as $null, which Where-Object would hand on as one item.
    $drafts = @($Releases | Where-Object { $null -ne $_ -and $_.draft -eq $true -and "$($_.tag_name)" -cmatch '^signed-installer-run-[1-9][0-9]*$' -and "$($_.tag_name)" -cne $CurrentTag })
    foreach ($draft in $drafts) {
        $otherRunId = "$($draft.tag_name)".Substring('signed-installer-run-'.Length)
        $answer = (& $Gh api "repos/$Repo/actions/runs/$otherRunId" 2>$null) -join "`n"
        if ($LASTEXITCODE -ne 0) {
            Write-Host "Kept the draft of run ${otherRunId}: GitHub did not say whether that run has ended. Delete it on the Releases page if that run is gone."
            continue
        }
        if ("$(($answer | ConvertFrom-Json).status)" -cne 'completed') { continue }
        Remove-Draft $draft "run $otherRunId has ended"
    }
}

function Remove-Draft($Draft, [string] $Why) {
    if ("$($Draft.id)" -notmatch '^[0-9]+$') { throw "The draft $($Draft.tag_name) has no numeric id." }
    & $Gh api -X DELETE "repos/$Repo/releases/$($Draft.id)" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not delete the draft $($Draft.tag_name)." }
    Write-Host "Deleted the draft $($Draft.tag_name): $Why."
}

# The app as the run's build job made it. Nothing of it runs here.
function Get-App([string] $Id, [string] $Version, [string] $Folder) {
    & $Gh run download $Id --repo $Repo --name desktop-app --dir $Folder
    if ($LASTEXITCODE -ne 0) { throw "Could not download the app of run $Id." }
    $exe = Join-Path $Folder $AppExe
    if (-not (Test-Path -LiteralPath $exe)) { throw "The app of run $Id has no $AppExe." }
    $status = (Get-AuthenticodeSignature -LiteralPath $exe).Status
    if ($status -ne 'NotSigned') { throw "The $AppExe of run $Id is already signed ($status). The build job never signs it." }
    $fileVersion = "$((Get-Item -LiteralPath $exe).VersionInfo.FileVersion)"
    if ($fileVersion -cne "$Version.0") { throw "The $AppExe of run $Id is version $fileVersion, not $Version." }
}

# Read from the certificate itself: PowerShell's own EnhancedKeyUsageList can be empty in a process that has
# not used the Cert: drive yet.
function Test-CodeSigningUse([System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate) {
    foreach ($extension in $Certificate.Extensions) {
        if ($extension -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] -and
            @($extension.EnhancedKeyUsages | ForEach-Object { $_.Value }) -contains '1.3.6.1.5.5.7.3.3') {
            return $true
        }
    }
    return $false
}

# The valid Certum code signing certificate. While a renewed one and the old one are both valid, the owner names
# the one that DESKTOP_SIGNER_THUMBPRINT pins, because the run refuses any other. Not the Cert: drive, which can go
# on showing what it read first.
function Select-SigningCertificate([string] $IssuerPattern, [string] $Thumbprint) {
    $store = [System.Security.Cryptography.X509Certificates.X509Store]::new('My', 'CurrentUser')
    $store.Open('ReadOnly')
    try {
        $now = Get-Date
        $valid = @($store.Certificates |
            Where-Object { $_.HasPrivateKey -and $_.NotBefore -le $now -and $_.NotAfter -gt $now -and $_.Issuer -match $IssuerPattern -and (Test-CodeSigningUse $_) } |
            Sort-Object -Property NotAfter -Descending)
    }
    finally { $store.Close() }
    if ($Thumbprint) {
        $wanted = ConvertTo-Thumbprint $Thumbprint
        $chosen = @($valid | Where-Object { $_.Thumbprint -ceq $wanted })
        if ($chosen.Count -eq 0) { throw "No valid Certum code signing certificate has the thumbprint $wanted." }
        return $chosen[0]
    }
    if ($valid.Count -gt 1) {
        $list = ($valid | ForEach-Object { "$($_.Thumbprint) (until $($_.NotAfter.ToString('yyyy-MM-dd')))" }) -join ', '
        throw "SimplySign Desktop offers $($valid.Count) valid Certum code signing certificates: $list. Run the script again with -Thumbprint and the one DESKTOP_SIGNER_THUMBPRINT names."
    }
    if ($valid.Count -eq 0) { return $null }
    return $valid[0]
}

# The user gh is signed in as. A classic or OAuth token lists its scopes, and one with repo or public_repo can
# approve a deployment, which no stored token may do (ADR-0082 §4). A fine-grained token lists none.
function Get-SignedInUser {
    $answer = (& $Gh api -i user) -join "`n"
    if ($LASTEXITCODE -ne 0) { throw 'gh api user failed.' }
    $head, $body = $answer -split "\r?\n\r?\n", 2
    $scopes = [regex]::Match($head, '(?im)^X-OAuth-Scopes:[ \t]*(.*?)\r?$').Groups[1].Value
    if ($scopes -match '(^|[\s,])(public_)?repo([\s,]|$)') {
        throw "gh is signed in with a token that has the scopes '$scopes', which can approve a deployment. Sign gh in with a fine-grained token (runbook, 'The signing computer', step 3)."
    }
    return "$(($body | ConvertFrom-Json).login)"
}

function Assert-SameBytes([string] $Expected, [string] $Actual) {
    $same = [System.Linq.Enumerable]::SequenceEqual([byte[]] [System.IO.File]::ReadAllBytes($Expected), [byte[]] [System.IO.File]::ReadAllBytes($Actual))
    if (-not $same) { throw "MISMATCH: the run's $(Split-Path $Actual -Leaf) is not the file signed here. Reject the run and find out who changed the draft." }
}

# Never with a target commit: a release that targets a commit which changes a workflow would need a right
# that a token of this script should not have.
function Publish-TransportDraft([string] $Tag, [string] $Id, [string] $Installer) {
    $created = Invoke-GhJson @('api', '-X', 'POST', "repos/$Repo/releases",
        '-f', "tag_name=$Tag", '-f', "name=Signed installer for run $Id", '-F', 'draft=true',
        '-f', "body=Carries the installer signed on the owner's computer to release run $Id. The run takes it and deletes it. Never publish it.")
    if ($created.draft -ne $true) { throw "GitHub made $Tag a published release, not a draft. Delete it at once." }
    & $Gh release upload $Tag $Installer "$Installer.sha256" --repo $Repo | Out-Host
    if ($LASTEXITCODE -ne 0) {
        # The draft may hold a part of the upload, signed in the owner's name, that no run will take.
        & $Gh api -X DELETE "repos/$Repo/releases/$($created.id)" | Out-Null
        $draftNote = if ($LASTEXITCODE -eq 0) { 'The draft is deleted again.' } else { "Delete the draft $Tag on the Releases page." }
        throw "Could not upload the installer to the draft $Tag. $draftNote"
    }
    return "$($created.id)"
}

# The self-test dot-sources this file for its functions.
if ($MyInvocation.InvocationName -eq '.') { return }

if ($RunId -notmatch '^[1-9][0-9]*$') { throw 'Usage: pwsh scripts/sign-desktop-installer.ps1 <run id> [-Thumbprint <thumbprint>]' }
Assert-NoSigningClient
$work = $null
# Every stop after this point closes SimplySign Desktop, also one before the signing after the owner started it
# early, and deletes the signed files: they stay only in the run.
try {
    $me = Get-SignedInUser
    $run = Invoke-GhJson @('api', "repos/$Repo/actions/runs/$RunId")
    $version = Assert-Run $run $me
    $commit = "$($run.head_sha)"
    $jobs = Get-RunJobs $RunId
    Assert-GitHubRunners $jobs @($BuildJob, $TakeJob)
    Assert-FirstGate (Select-FirstAttempt $jobs)
    $checkout = Split-Path -Path $PSScriptRoot -Parent
    Assert-Checkout $commit $checkout
    $tag = Get-TransportTag $RunId
    Remove-FinishedRunDrafts (Get-AllReleases $Repo $Gh) $tag

    if (-not $WorkFolder) { $WorkFolder = Join-Path ([System.IO.Path]::GetTempPath()) "lotro-sign-$RunId-$([Guid]::NewGuid().ToString('N'))" }
    $work = New-Item -ItemType Directory -Path $WorkFolder
    $publish = Join-Path $work 'publish'
    Get-App $RunId $version $publish
    Write-Host "Run $RunId builds version $version from $commit, and it waits at its first approval."

    $installerDir = Join-Path $work 'installer'
    $name = "LotroPoPolsku-Setup-$version.exe"
    $installer = Join-Path $installerDir $name
    $stamp = Get-BuildStamp $version $commit $RunId
    # Inno Setup and signtool run in an empty folder: Windows may load a library from the working folder, and
    # the checkout root holds files outside the diff the owner reads.
    Push-Location (New-Item -ItemType Directory -Path (Join-Path $work 'empty'))
    try {
        Read-Host 'Start SimplySign Desktop, log in with the code from your phone, then press Enter here' | Out-Null
        # The certificate stays in the store after a session ends, so it proves no login: the signing does,
        # and it fails when there is none.
        $certificate = Select-SigningCertificate $IssuerPattern $Thumbprint
        if ($null -eq $certificate) { throw 'SimplySign Desktop offers no valid Certum code signing certificate.' }
        Write-Host "Signing with the certificate of $($certificate.GetNameInfo('SimpleName', $false)), thumbprint $($certificate.Thumbprint), valid until $($certificate.NotAfter.ToString('yyyy-MM-dd'))."
        & (Join-Path $PSScriptRoot 'ci\desktop-release-build-installer.ps1') -PublishDir $publish -Version $version -Stamp $stamp `
            -Thumbprint $certificate.Thumbprint -OutputDir $installerDir -RepoRoot $checkout
    }
    finally {
        Pop-Location
        Stop-SigningClient
    }

    foreach ($file in @((Join-Path $publish $AppExe), $installer)) {
        $signer = Assert-CodeSignature $file $ExpectedStatus $IssuerPattern
        if ($signer.Thumbprint -cne $certificate.Thumbprint) { throw "$(Split-Path $file -Leaf) is signed with $($signer.Thumbprint), not with $($certificate.Thumbprint)." }
    }
    if ((Get-ProductVersionText $installer) -cne $stamp) { throw "The installer carries the stamp '$(Get-ProductVersionText $installer)', not $stamp." }
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $installer).Hash.ToLowerInvariant()

    # You may have approved in the meantime: then the run would not take this file.
    Assert-FirstGate (Select-FirstAttempt (Get-RunJobs $RunId))
    foreach ($old in @(Get-AllReleases $Repo $Gh | Where-Object { $_.draft -eq $true -and "$($_.tag_name)" -ceq $tag })) { Remove-Draft $old 'an earlier try for this run' }
    $draftId = Publish-TransportDraft $tag $RunId $installer
    Write-Host "Uploaded. SHA-256 $hash, signed with $($certificate.Thumbprint)."
    Write-Host "Now give the first approval in the browser: https://github.com/$Repo/actions/runs/$RunId"

    while ($true) {
        Start-Sleep -Seconds $PollSeconds
        # The upload is done, so a moment without an answer from GitHub must not end the wait.
        try {
            $jobs = Get-RunJobs $RunId
            $take = @(Select-FirstAttempt $jobs | Where-Object { "$($_.name)" -ceq $TakeJob }) | Select-Object -First 1
        }
        catch {
            Write-Host "GitHub did not answer about run $RunId. Asking again."
            continue
        }
        if ($null -eq $take -or "$($take.status)" -cne 'completed') { continue }
        if ("$($take.conclusion)" -cne 'success') {
            # No run takes this signed installer now, so it leaves the draft at once.
            & $Gh api -X DELETE "repos/$Repo/releases/$draftId" | Out-Null
            $draftNote = if ($LASTEXITCODE -eq 0) { "Its draft $tag is deleted." } else { "Delete its draft $tag on the Releases page." }
            throw "The job '$TakeJob' ended with $($take.conclusion): the run did not take the installer. $draftNote"
        }
        # The run has gone on since the first checks: a re-run may have started.
        try { $runNow = Invoke-GhJson @('api', "repos/$Repo/actions/runs/$RunId") }
        catch {
            Write-Host "GitHub did not answer about run $RunId. Asking again."
            continue
        }
        break
    }
    Assert-FirstAttempt $runNow
    # The records of the read that saw the take job done: they hold its runner too.
    Assert-GitHubRunners $jobs @($BuildJob, $TakeJob)
    $taken = Join-Path $work 'taken'
    & $Gh run download $RunId --repo $Repo --name desktop-installer --dir $taken
    if ($LASTEXITCODE -ne 0) { throw "Could not download the installer that run $RunId took." }
    Assert-SameBytes $installer (Join-Path $taken $name)
    Assert-SameBytes "$installer.sha256" (Join-Path $taken "$name.sha256")
    Write-Host "MATCH: run $RunId took exactly the installer signed here (SHA-256 $hash), signed by $($certificate.GetNameInfo('SimpleName', $false))."
    # The release publishes this file. Before the test install, the owner checks the copy he downloads (#1709).
    Write-Host "Before the test install, run this in the folder you downloaded $name to. Install only if it prints True:"
    Write-Host "  (Get-FileHash -Algorithm SHA256 -LiteralPath .\$name).Hash -eq '$hash'"
    Write-Host 'Give the second approval once the install test is green.'
}
finally {
    try { Stop-SigningClient }
    finally {
        if ($null -ne $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
    }
}
