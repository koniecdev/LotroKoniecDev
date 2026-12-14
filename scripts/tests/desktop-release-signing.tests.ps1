# Self-test of scripts/ci/desktop-release-take-signed.ps1 and scripts/sign-desktop-installer.ps1 with
# stand-ins: a stand-in for gh that answers from a list and writes down every call, and files signed with
# certificates made for the test. It calls nobody but the timestamp server and logs in nowhere. It cannot
# prove what only a release run shows: that the run's token lists the draft, the owner's SimplySign login,
# and the states GitHub gives the jobs (ADR-0082, amendment of 2026-12-14).
#
# It runs in the sign job of desktop-release.yml on a pull request. It puts certificates into the user's
# store and starts and ends a process named SimplySignDesktop, so it refuses to run outside CI.
#
# Exit: 0 = every case passed, 1 = a case failed or the test could not run.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:CI -ne 'true') { throw 'Run this only on a CI machine: it changes the certificate store and starts and ends a process named SimplySignDesktop.' }

$takeScript = Join-Path $PSScriptRoot '..\ci\desktop-release-take-signed.ps1'
$ownerScript = Join-Path $PSScriptRoot '..\sign-desktop-installer.ps1'
$work = New-Item -ItemType Directory -Path (Join-Path ([System.IO.Path]::GetTempPath()) "desktop-release-signing-$([Guid]::NewGuid().ToString('N'))")
$repoName = 'koniecdev/LotroKoniecDev'
$version = '0.3.0'
$runId = '4242'
$commit = '0123456789abcdef0123456789abcdef01234567'
$installerName = "LotroPoPolsku-Setup-$version.exe"
$failed = 0

function Complete-Case([string] $name, [string[]] $problems) {
    if ($problems.Count -eq 0) {
        Write-Host "PASS  $name"
        return
    }
    $script:failed++
    Write-Host "FAIL  $name"
    $problems | ForEach-Object { Write-Host "      $_" }
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
function New-Exe([string] $path, [string] $source) {
    Set-Content -Path "$path.cs" -Value $source
    $compiled = & $csc /nologo "/out:$path" "$path.cs"
    if ($LASTEXITCODE -ne 0) { $compiled | Write-Host; throw "$path did not compile." }
}

# ---- The stand-in for gh. Each line of its list: a regex for the joined arguments, what to do (text, file
# or copydir: copy a folder's files into the folder after --dir), the text or path, and the exit code. The
# first line that matches answers. It refuses every pending_deployments call: no script may approve.
$standIn = Join-Path $work 'gh.exe'
$ghRules = Join-Path $work 'gh-rules.txt'
$ghLog = Join-Path $work 'gh-calls.txt'
New-Exe $standIn @'
using System;
using System.IO;
using System.Text.RegularExpressions;
public static class StandIn
{
    public static int Main(string[] arguments)
    {
        string line = string.Join(" ", arguments);
        File.AppendAllText(Environment.GetEnvironmentVariable("STAND_IN_GH_LOG"), line + "\n");
        if (line.Contains("pending_deployments")) { Console.Error.WriteLine("The stand-in never approves."); return 97; }
        foreach (string rule in File.ReadAllLines(Environment.GetEnvironmentVariable("STAND_IN_GH_RULES")))
        {
            string[] parts = rule.Split('\t');
            if (parts.Length != 4 || !Regex.IsMatch(line, parts[0])) { continue; }
            Stream output = Console.OpenStandardOutput();
            if (parts[1] == "text") { byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(parts[2]); output.Write(bytes, 0, bytes.Length); }
            if (parts[1] == "file") { byte[] bytes = File.ReadAllBytes(parts[2]); output.Write(bytes, 0, bytes.Length); }
            if (parts[1] == "copydir")
            {
                string folder = arguments[Array.IndexOf(arguments, "--dir") + 1];
                Directory.CreateDirectory(folder);
                foreach (string file in Directory.GetFiles(parts[2])) { File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), true); }
            }
            output.Flush();
            return int.Parse(parts[3]);
        }
        Console.Error.WriteLine("The stand-in has no answer for: " + line);
        return 98;
    }
}
'@
$env:STAND_IN_GH_RULES = $ghRules
$env:STAND_IN_GH_LOG = $ghLog

# Each rule: @(the call as gh gets it, what, value, exit code). The call is matched whole and literally.
function Set-GhRules([object[]] $rules) {
    $lines = foreach ($rule in $rules) { "^$([regex]::Escape($rule[0]))$`t$($rule[1])`t$($rule[2])`t$($rule[3])" }
    [System.IO.File]::WriteAllLines($ghRules, [string[]] @($lines))
    [System.IO.File]::WriteAllText($ghLog, '')
}
function Get-GhCalls { return @([System.IO.File]::ReadAllLines($ghLog) | Where-Object { $_ }) }

function ConvertTo-Line($value) { return ConvertTo-Json -InputObject $value -Compress -Depth 10 }
function New-Release([long] $id, [string] $tag, [bool] $draft, [string] $name, [object[]] $assets) {
    return [ordered]@{ id = $id; tag_name = $tag; draft = $draft; name = $name; assets = @($assets) }
}
function New-Asset([long] $id, [string] $name) { return [ordered]@{ id = $id; name = $name } }
# gh api --paginate --slurp: one array of pages.
function ConvertTo-Pages([object[]] $releases) { return ConvertTo-Line @(, @($releases)) }
$listCall = "api --paginate --slurp repos/$repoName/releases?per_page=100"
function Get-AssetCall([long] $id) { return "api -H Accept: application/octet-stream repos/$repoName/releases/assets/$id" }

$store = 'Cert:\CurrentUser\My'
$authority = New-SelfSignedCertificate -Type Custom -Subject 'CN=Certum stand-in' -KeyUsage CertSign -CertStoreLocation $store `
    -TextExtension '2.5.29.19={text}CA=true' -NotBefore (Get-Date).AddDays(-30) -NotAfter (Get-Date).AddDays(30)
$certificates = @($authority)
try {
    $owner = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Owner stand-in' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(5)
    $someoneElse = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Someone else' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(5)
    $certificates += $owner, $someoneElse

    # An exe with the given product version text and file version. The timestamp is real, as in a release.
    function New-StampedFile([string] $folder, [string] $name, [string] $productText, [string] $fileVersion, $signer) {
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        $path = Join-Path $folder $name
        New-Exe $path @"
[assembly: System.Reflection.AssemblyInformationalVersion("$productText")]
[assembly: System.Reflection.AssemblyFileVersion("$fileVersion")]
public static class Program { public static void Main() { } }
"@
        if ($null -ne $signer) {
            $result = Set-AuthenticodeSignature -LiteralPath $path -Certificate $signer -HashAlgorithm SHA256 -IncludeChain All -TimestampServer 'http://time.certum.pl'
            if ($null -eq $result.SignerCertificate) { throw "Signing $path failed: $($result.StatusMessage)" }
        }
        return $path
    }
    # An installer as the owner's script hands it on, with its .sha256.
    function New-ServedInstaller([string] $label, [string] $productText, $signer, [string] $lineEnd = "`n") {
        $path = New-StampedFile (Join-Path $work "served-$label") $installerName $productText "$version.0" $signer
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant()
        [System.IO.File]::WriteAllText("$path.sha256", "$hash  $installerName$lineEnd", [System.Text.Encoding]::ASCII)
        return @{ Path = $path; Hash = $hash }
    }

    . (Join-Path $PSScriptRoot '..\ci\desktop-release-shared.ps1')
    $stamp = Get-BuildStamp $version $commit $runId
    $good = New-ServedInstaller 'good' $stamp $owner
    $otherRun = New-ServedInstaller 'other-run' (Get-BuildStamp $version $commit '4243') $owner
    $unsigned = New-ServedInstaller 'unsigned' $stamp $null
    $otherSigner = New-ServedInstaller 'other-signer' $stamp $someoneElse
    $crlf = New-ServedInstaller 'crlf' $stamp $owner "`r`n"
    $tag = Get-TransportTag $runId
    $goodAssets = @((New-Asset 11 $installerName), (New-Asset 12 "$installerName.sha256"))

    # ================= desktop-release-take-signed.ps1 =================
    function Invoke-Take([string] $pin, [object[]] $releases, $served) {
        $rules = @(, @($listCall, 'text', (ConvertTo-Pages $releases), 0))
        if ($null -ne $served) {
            $rules += , @((Get-AssetCall 11), 'file', $served.Path, 0)
            $rules += , @((Get-AssetCall 12), 'file', "$($served.Path).sha256", 0)
            $rules += , @((Get-AssetCall 13), 'file', "$($served.Path).sha256", 0)
        }
        Set-GhRules $rules
        $outputFile = Join-Path $work "github-output-$([Guid]::NewGuid().ToString('N')).txt"
        New-Item -ItemType File -Path $outputFile | Out-Null
        $outDir = Join-Path $work "taken-$([Guid]::NewGuid().ToString('N'))"
        $environment = @{ GITHUB_REPOSITORY = $repoName; GITHUB_RUN_ID = $runId; GITHUB_SHA = $commit; APP_VERSION = $version
            INSTALLER_NAME = $installerName; SIGNER_THUMBPRINT = $pin; GITHUB_OUTPUT = $outputFile }
        try {
            foreach ($variable in $environment.GetEnumerator()) { Set-Item -Path "Env:$($variable.Name)" -Value $variable.Value }
            # A self-signed chain reads UnknownError on Windows; the issuer's name contains Certum.
            $output = (& pwsh -NoProfile -File $takeScript -OutputDir $outDir -Gh $standIn -ExpectedStatus UnknownError 2>&1 | ForEach-Object { "$_" }) -join "`n"
            $exitCode = $LASTEXITCODE
        }
        finally {
            foreach ($variable in $environment.GetEnumerator()) { Remove-Item -Path "Env:$($variable.Name)" -ErrorAction SilentlyContinue }
        }
        $plain = ($output -replace '\x1b\[[0-9;]*m', '') -replace '\s*\n\s*(\|\s*)?', ' '
        return @{ ExitCode = $exitCode; Plain = $plain; GhOutput = "$(Get-Content -Path $outputFile -Raw)".Trim(); Dir = $outDir }
    }
    function Get-TakeRefusalProblems([hashtable] $result, [string] $expected) {
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains($expected)) { "the output does not say '$expected': $($result.Plain)" }
        if ($result.GhOutput) { "it handed something on: $($result.GhOutput)" }
    }

    # Lower case, spaces and the invisible mark that the Windows certificate window copies.
    $messyPin = "$([char] 0x200E)" + (($owner.Thumbprint.ToLowerInvariant() -split '(..)' | Where-Object { $_ }) -join ' ')
    $draft = New-Release 7 $tag $true "Signed installer for run $runId" $goodAssets
    $result = Invoke-Take $messyPin @($draft) $good
    $takenInstaller = Join-Path $result.Dir $installerName
    Complete-Case 'take: the draft of this run, stamped for it and signed by the pinned certificate' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if ($result.GhOutput -cne "installer=$($good.Hash)`ndraft=7" -and $result.GhOutput -cne "installer=$($good.Hash)`r`ndraft=7") { "it handed on '$($result.GhOutput)'" }
        if (-not (Test-Path $takenInstaller) -or (Get-FileHash $takenInstaller).Hash -ne (Get-FileHash $good.Path).Hash) { 'the taken installer is not the served one, byte for byte' }
        if (-not $result.Plain.Contains('The installer is signed by: Owner stand-in')) { 'it does not name the holder' }
        if (-not $result.Plain.Contains($owner.Thumbprint)) { 'it does not print the pin it compared with' }
    )

    $refusals = @(
        @('an empty pin', '', @($draft), $good, 'DESKTOP_SIGNER_THUMBPRINT is empty'),
        @('a pin that is not a thumbprint', 'not-a-thumbprint', @($draft), $good, 'is not a thumbprint of 40 hexadecimal digits'),
        @('the pin of another certificate', $someoneElse.Thumbprint, @($draft), $good, 'is signed with the certificate'),
        @('no draft, only a published release with the tag', $owner.Thumbprint, @((New-Release 7 $tag $false 'x' $goodAssets)), $good, 'Found 0 draft releases'),
        @('a draft of another run only', $owner.Thumbprint, @((New-Release 7 'signed-installer-run-4243' $true 'x' $goodAssets)), $good, 'Found 0 draft releases'),
        @('two drafts of this run', $owner.Thumbprint, @($draft, (New-Release 8 $tag $true 'x' $goodAssets)), $good, 'Found 2 draft releases'),
        @('a draft named like a release', $owner.Thumbprint, @((New-Release 7 $tag $true "desktop-v$version" $goodAssets)), $good, 'would make it look like a release'),
        @('a third file in the draft', $owner.Thumbprint, @((New-Release 7 $tag $true 'x' ($goodAssets + (New-Asset 13 'extra.txt')))), $good, 'not exactly'),
        @('a .sha256 with Windows line ends', $owner.Thumbprint, @($draft), $crlf, 'does not name this installer as sha256sum would'),
        @('an installer stamped for another run', $owner.Thumbprint, @($draft), $otherRun, 'was made for'),
        @('an unsigned installer', $owner.Thumbprint, @($draft), $unsigned, 'is NotSigned'),
        @('an installer signed by someone else', $owner.Thumbprint, @($draft), $otherSigner, 'is signed with the certificate')
    )
    foreach ($case in $refusals) {
        $name, $pin, $releases, $served, $expected = $case
        Complete-Case "take refuses: $name" @(Get-TakeRefusalProblems (Invoke-Take $pin $releases $served) $expected)
    }
    $null = Invoke-Take '' @($draft) $good
    Complete-Case 'take: a missing pin stops it before it asks GitHub anything' @(if (@(Get-GhCalls).Count -gt 0) { "it called gh: $(@(Get-GhCalls) -join '; ')" })

    # ================= sign-desktop-installer.ps1, function by function =================
    $ownerVersion = $version
    . $ownerScript
    $Gh = $standIn
    $version = $ownerVersion

    function Get-RefusalProblems([scriptblock] $action, [string] $expected) {
        try {
            & $action | Out-Null
            "it did not refuse (expected '$expected')"
        }
        catch {
            if (-not "$($_.Exception.Message)".Contains($expected)) { "it refused with '$($_.Exception.Message)', not '$expected'" }
        }
    }
    function Get-PassProblems([scriptblock] $action) {
        try { & $action | Out-Null } catch { "it refused: $($_.Exception.Message)" }
    }

    function New-Run([hashtable] $changes = @{}) {
        $run = [ordered]@{ id = 4242; path = '.github/workflows/desktop-release.yml'; event = 'workflow_dispatch'; head_branch = 'main'; status = 'waiting'
            head_sha = $commit; display_title = "Desktop release $version"; triggering_actor = [pscustomobject] @{ login = 'owner' } }
        foreach ($change in $changes.GetEnumerator()) { $run[$change.Name] = $change.Value }
        return [pscustomobject] $run
    }
    $returned = Assert-Run (New-Run) 'owner'
    Complete-Case 'owner: a release run of main that you started and that waits' @(if ($returned -cne $version) { "it returned '$returned', not $version" })
    $runRefusals = @(
        @('another workflow', @{ path = '.github/workflows/ci.yml' }, 'is not a run of'),
        @('a push run', @{ event = 'push' }, 'was not started with Run workflow'),
        @('a run of another branch', @{ head_branch = 'feature' }, 'is not a run of main'),
        @('a run that does not wait', @{ status = 'in_progress' }, 'not waiting for an approval'),
        @('a run someone else started', @{ triggering_actor = [pscustomobject] @{ login = 'someone' } }, 'was started by someone'),
        @('a title with no full version', @{ display_title = 'Desktop release 0.3' }, "not 'Desktop release X.Y.Z'"),
        @('version 0.0.0', @{ display_title = 'Desktop release 0.0.0' }, 'never released'),
        @('no commit', @{ head_sha = 'abc' }, 'names no commit')
    )
    foreach ($case in $runRefusals) {
        $name, $changes, $expected = $case
        Complete-Case "owner refuses: $name" @(Get-RefusalProblems { Assert-Run (New-Run $changes) 'owner' } $expected)
    }

    function New-Job([string] $name, [string] $status, [string] $conclusion = '') { return [pscustomobject] @{ name = $name; status = $status; conclusion = $conclusion } }
    $firstGate = @((New-Job 'Build the app' 'completed' 'success'), (New-Job 'Build and sign the installer' 'completed' 'skipped'), (New-Job 'Take the installer the owner signed' 'waiting'))
    Complete-Case 'owner: the first gate, with no record of the later jobs yet' @(Get-PassProblems { Assert-FirstGate $firstGate })
    Complete-Case 'owner: the first gate, with the later jobs pending' @(Get-PassProblems { Assert-FirstGate ($firstGate + (New-Job 'Check the signatures, install and uninstall' 'pending')) })
    $gateRefusals = @(
        @('the second gate', @((New-Job 'Build the app' 'completed' 'success'), (New-Job 'Take the installer the owner signed' 'completed' 'success'), (New-Job 'Check the signatures, install and uninstall' 'completed' 'success'), (New-Job 'Tag and publish the release' 'waiting')), 'does not wait for its approval'),
        @('a failed build', @((New-Job 'Build the app' 'completed' 'failure'), (New-Job 'Take the installer the owner signed' 'waiting')), 'has not succeeded'),
        @('an install test that runs', ($firstGate + (New-Job 'Check the signatures, install and uninstall' 'in_progress')), 'is already in_progress')
    )
    foreach ($case in $gateRefusals) {
        $name, $jobs, $expected = $case
        Complete-Case "owner refuses: $name" @(Get-RefusalProblems { Assert-FirstGate $jobs } $expected)
    }

    Complete-Case 'owner refuses: a checkout at another commit' @(Get-RefusalProblems { Assert-Checkout ('0' * 40) } "not at the run's commit")

    # Drafts of ended runs go; a draft of a run that still waits, or that GitHub cannot read, stays.
    $releases = @(
        (New-Release 501 'signed-installer-run-111' $true 'x' @()),
        (New-Release 502 'signed-installer-run-222' $true 'x' @()),
        (New-Release 503 'signed-installer-run-333' $true 'x' @()),
        (New-Release 504 $tag $true 'x' @()),
        (New-Release 505 'signed-installer-run-444' $false 'x' @()),
        (New-Release 506 'desktop-v0.2.2' $false 'desktop-v0.2.2' @())
    ) | ForEach-Object { ConvertTo-Line $_ | ConvertFrom-Json }
    Set-GhRules @(
        @("api repos/$repoName/actions/runs/111", 'text', '{"status":"completed"}', 0),
        @("api repos/$repoName/actions/runs/222", 'text', '{"status":"waiting"}', 0),
        @("api repos/$repoName/actions/runs/333", 'text', '', 1),
        @("api -X DELETE repos/$repoName/releases/501", 'text', '', 0)
    )
    $problems = @(Get-PassProblems { Remove-FinishedRunDrafts $releases $tag })
    $deletes = @(Get-GhCalls | Where-Object { $_.Contains('DELETE') })
    Complete-Case 'owner: deletes only the drafts of runs that have ended' @(
        $problems
        if (($deletes -join '|') -cne "api -X DELETE repos/$repoName/releases/501") { "it deleted: $($deletes -join '; ')" }
    )

    $installerPath = Join-Path $work "upload\$installerName"
    Set-GhRules @(
        @("api -X POST repos/$repoName/releases -f tag_name=$tag -f name=Signed installer for run $runId -F draft=true -f body=Carries the installer signed on the owner's computer to release run $runId. The run takes it and deletes it. Never publish it.", 'text', '{"id":9,"draft":true}', 0),
        @("release upload $tag $installerPath $installerPath.sha256 --repo $repoName", 'text', '', 0)
    )
    $problems = @(Get-PassProblems { Publish-TransportDraft $tag $runId $installerPath })
    $calls = @(Get-GhCalls)
    Complete-Case 'owner: makes a draft with no target commit and uploads both files to it' @(
        $problems
        if ($calls.Count -ne 2) { "it made $($calls.Count) calls: $($calls -join '; ')" }
        if (($calls -join ' ').Contains('target_commitish')) { 'it named a target commit' }
    )
    Set-GhRules @(, @("api -X POST repos/$repoName/releases -f tag_name=$tag -f name=Signed installer for run $runId -F draft=true -f body=Carries the installer signed on the owner's computer to release run $runId. The run takes it and deletes it. Never publish it.", 'text', '{"id":9,"draft":false}', 0))
    Complete-Case 'owner refuses: a release that GitHub did not make a draft' @(Get-RefusalProblems { Publish-TransportDraft $tag $runId $installerPath } 'not a draft')

    $appFolders = @{
        good = New-StampedFile (Join-Path $work 'app-good') 'LotroPoPolsku.exe' $version "$version.0" $null
        signed = New-StampedFile (Join-Path $work 'app-signed') 'LotroPoPolsku.exe' $version "$version.0" $owner
        old = New-StampedFile (Join-Path $work 'app-old') 'LotroPoPolsku.exe' '0.2.9' '0.2.9.0' $null
    }
    $appCases = @(
        @('good', $null),
        @('signed', 'is already signed'),
        @('old', "is version 0.2.9.0, not $version")
    )
    foreach ($case in $appCases) {
        $label, $expected = $case
        $target = Join-Path $work "downloaded-$label"
        Set-GhRules @(, @("run download $runId --repo $repoName --name desktop-app --dir $target", 'copydir', (Split-Path $appFolders[$label]), 0))
        if ($null -eq $expected) {
            Complete-Case 'owner: an unsigned app of the run''s version' @(Get-PassProblems { Get-App $runId $version $target })
        }
        else {
            Complete-Case "owner refuses: an app that $expected" @(Get-RefusalProblems { Get-App $runId $version $target } $expected)
        }
    }

    $same = Join-Path $work 'same.bin'
    Copy-Item $good.Path $same
    Complete-Case 'owner: the same bytes match' @(Get-PassProblems { Assert-SameBytes $good.Path $same })
    Complete-Case 'owner refuses: other bytes' @(Get-RefusalProblems { Assert-SameBytes $good.Path $otherRun.Path } 'MISMATCH')

    # A running SimplySign Desktop: the session would be open before the checks.
    $client = Join-Path $work 'SimplySignDesktop.exe'
    New-Exe $client 'public static class Client { public static void Main() { System.Threading.Thread.Sleep(300000); } }'
    $running = Start-Process -FilePath $client -PassThru
    Start-Sleep -Seconds 1
    Complete-Case 'owner refuses: SimplySign Desktop already runs' @(Get-RefusalProblems { Assert-NoSigningClient } 'already runs')
    Stop-Process -Id $running.Id -Force
    $running.WaitForExit()
    Complete-Case 'owner: SimplySign Desktop does not run' @(Get-PassProblems { Assert-NoSigningClient })

    # The valid code signing certificate of Certum that ends last, as the old login script took it.
    $wanted = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=ends last' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(20)
    $certificates += $wanted
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=ended' -Signer $authority -CertStoreLocation $store -NotBefore (Get-Date).AddDays(-10) -NotAfter (Get-Date).AddDays(-1)
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=not valid yet' -Signer $authority -CertStoreLocation $store -NotBefore (Get-Date).AddDays(1) -NotAfter (Get-Date).AddDays(29)
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=another issuer' -CertStoreLocation $store -NotAfter (Get-Date).AddDays(25)
    $certificates += New-SelfSignedCertificate -Type SSLServerAuthentication -Subject 'CN=another use' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(25)
    $picked = Select-SigningCertificate 'Certum stand-in'
    Complete-Case 'owner: picks the valid Certum code signing certificate that ends last' @(
        if ($null -eq $picked -or $picked.Thumbprint -cne $wanted.Thumbprint) { "it picked $(if ($picked) { $picked.Subject } else { 'nothing' })" }
    )

    $approving = @(Get-ChildItem -Path (Join-Path $PSScriptRoot '..') -Recurse -Include 'sign-desktop-installer.ps1', 'desktop-release-*.ps1' |
        Where-Object { $_.FullName -notlike '*\tests\*' -and (Get-Content -Raw -LiteralPath $_.FullName).Contains('pending_deployments') })
    Complete-Case 'no script asks GitHub about approving a deployment' @(if ($approving.Count -gt 0) { "these do: $($approving.Name -join ', ')" })
}
finally {
    Get-Process -Name 'SimplySignDesktop' -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$work*" } | Stop-Process -Force
    $certificates | ForEach-Object { Remove-Item -Path "$store\$($_.Thumbprint)" -DeleteKey -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failed -gt 0) { throw "$failed case(s) failed." }
Write-Host 'All cases passed.'
