#Requires -Version 7.4
# Takes the installer that the owner built and signed on his computer for this release run, from the
# draft release that scripts/sign-desktop-installer.ps1 made for the run, and checks that the file
# belongs to this run and carries the owner's signature (ADR-0082, amendment of 2026-12-14). The
# signed-installer job of desktop-release.yml runs it after the first approval.
#
# A draft can be changed by anyone who may write to the repository. So the file must name this run in its
# signed stamp, and its signature must come from the certificate pinned in the desktop-release
# environment. GitHub's docs give only the owner the right to set an environment's variables in a
# personal account repository (its REST reference reads looser).
#
# A re-run is refused: "Re-run failed jobs" can start at this job without the build job, and the file in
# a re-run's draft could be a copy of one the owner signed for an earlier attempt (#1709).
#
# Env:     GH_TOKEN (contents: write: GitHub lists draft releases only to a token that may push),
#          GITHUB_REPOSITORY, GITHUB_RUN_ID, GITHUB_RUN_ATTEMPT, GITHUB_SHA, APP_VERSION, INSTALLER_NAME,
#          GITHUB_OUTPUT, SIGNER_THUMBPRINT (the environment variable DESKTOP_SIGNER_THUMBPRINT)
# Output:  the installer and its .sha256 in -OutputDir; installer=<SHA-256> and draft=<release id> in
#          GITHUB_OUTPUT.
# Exit:    0 = taken and checked, 1 = anything else.
#
# Self-test: scripts/tests/desktop-release-signing.tests.ps1. Windows-only, so it has no .sh twin.
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory)] [string] $OutputDir,
    # Only the self-test passes these: a stand-in for gh, and what its self-signed files read.
    [string] $Gh = 'gh',
    [string] $ExpectedStatus = 'Valid',
    [string] $IssuerPattern = 'Certum'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'desktop-release-shared.ps1')

function Get-SignerPin([string] $Value) {
    $pin = ConvertTo-Thumbprint $Value
    if (-not $pin) { throw 'DESKTOP_SIGNER_THUMBPRINT is empty. Set it in the desktop-release environment (runbook, "The signing computer").' }
    if ($pin -cnotmatch '^[0-9A-F]{40}$') { throw 'DESKTOP_SIGNER_THUMBPRINT is not a thumbprint of 40 hexadecimal digits.' }
    return $pin
}

$repo = "$env:GITHUB_REPOSITORY"
$runId = "$env:GITHUB_RUN_ID"
$attempt = "$env:GITHUB_RUN_ATTEMPT"
$commit = "$env:GITHUB_SHA"
if ($attempt -cnotmatch '^[1-9][0-9]*$') { throw "GITHUB_RUN_ATTEMPT '$attempt' is not a run attempt." }
if ($attempt -cne '1') { throw "This is attempt $attempt of the run. A re-run never takes a signed installer: start a new run with Run workflow and sign that one." }
$version = "$env:APP_VERSION"
$name = "$env:INSTALLER_NAME"
if ($commit -cnotmatch '^[0-9a-f]{40}$') { throw "GITHUB_SHA '$commit' is not a commit." }
if ($version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') { throw "APP_VERSION '$version' is not X.Y.Z." }
if ($name -cne "LotroPoPolsku-Setup-$version.exe") { throw "INSTALLER_NAME '$name' does not name version $version." }

$pin = Get-SignerPin $env:SIGNER_THUMBPRINT
Write-Host "The installer must be signed with the certificate $pin (DESKTOP_SIGNER_THUMBPRINT)."

$tag = Get-TransportTag $runId
$drafts = @(Get-AllReleases $repo $Gh | Where-Object { $_.draft -eq $true -and $_.tag_name -ceq $tag })
if ($drafts.Count -ne 1) {
    throw "Found $($drafts.Count) draft releases tagged $tag, not one. This run has ended: start a new run with Run workflow, sign that one with scripts/sign-desktop-installer.ps1 while it waits at its first approval, then approve. A re-run is never signed (#1709)."
}
$draft = $drafts[0]
if ("$($draft.id)" -notmatch '^[0-9]+$') { throw "The draft $tag has no numeric id." }
if ("$($draft.name)" -match 'desktop-v') { throw "The draft $tag is named '$($draft.name)'. A desktop-v name would make it look like a release." }
$assets = @($draft.assets)
$found = @($assets | ForEach-Object { "$($_.name)" } | Sort-Object)
$wanted = @($name, "$name.sha256" | Sort-Object)
if (($found -join '|') -cne ($wanted -join '|')) { throw "The draft $tag holds '$($found -join ', ')', not exactly $($wanted -join ' and ')." }

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
foreach ($asset in $assets) {
    if ("$($asset.id)" -notmatch '^[0-9]+$') { throw "The asset $($asset.name) has no numeric id." }
    # By the asset's id, so the file comes from this draft and from no other release with a like name.
    # PowerShell 7.4 keeps the bytes of a native command that is redirected to a file.
    & $Gh api -H 'Accept: application/octet-stream' "repos/$repo/releases/assets/$($asset.id)" > (Join-Path $OutputDir $asset.name)
    if ($LASTEXITCODE -ne 0) { throw "Could not download $($asset.name) from the draft $tag." }
}

$installer = Join-Path $OutputDir $name
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $installer).Hash.ToLowerInvariant()
# sha256sum format, ASCII, LF, no byte order mark (spec 0016), compared byte for byte.
$expectedSha256 = [System.Text.Encoding]::ASCII.GetBytes("$hash  $name`n")
$actualSha256 = [System.IO.File]::ReadAllBytes("$installer.sha256")
if (-not [System.Linq.Enumerable]::SequenceEqual([byte[]] $expectedSha256, [byte[]] $actualSha256)) { throw "The .sha256 file in the draft does not name this installer as sha256sum would." }

$stamp = Get-BuildStamp $version $commit $runId
$actualStamp = Get-ProductVersionText $installer
if ($actualStamp -cne $stamp) { throw "The installer was made for '$actualStamp', not for this run ($stamp)." }

$signer = Assert-CodeSignature $installer $ExpectedStatus $IssuerPattern
if ($signer.Thumbprint -cne $pin) { throw "The installer is signed with the certificate $($signer.Thumbprint), not with $pin." }

# The owner reads this line before the second approval. Only the name, which every signed file shows:
# the other parts of a certificate's subject can hold a place or an e-mail address.
Write-Host "The installer is signed by: $($signer.GetNameInfo('SimpleName', $false))"
Write-Host "SHA-256 $hash"
"installer=$hash" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8
"draft=$($draft.id)" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8
# GitHub ends a pwsh step with the exit code of its last program.
exit 0
