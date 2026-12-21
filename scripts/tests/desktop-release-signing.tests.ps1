# Self-test of scripts/ci/desktop-release-take-signed.ps1, scripts/sign-desktop-installer.ps1 and the argument
# checks of scripts/ci/desktop-release-build-installer.ps1, with stand-ins: a stand-in for gh that answers from
# a list and writes down every call, files signed with certificates made for the test, and a git repository
# made for the test. It calls nobody but the timestamp server and logs in nowhere. It cannot prove what only a
# release run shows: that the run's token lists the draft, the owner's SimplySign login, and the states
# GitHub gives the jobs (ADR-0082, amendment of 2026-12-14).
#
# It runs in the sign job of desktop-release.yml on a pull request, which has Inno Setup and signtool. It puts
# certificates into the user's store and starts and ends a process named SimplySignDesktop, so it refuses to
# run outside CI.
#
# Exit: 0 = every case passed, 1 = a case failed or the test could not run.
#Requires -Version 7.5
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:CI -ne 'true') { throw 'Run this only on a CI machine: it changes the certificate store and starts and ends a process named SimplySignDesktop.' }

$takeScript = Join-Path $PSScriptRoot '..\ci\desktop-release-take-signed.ps1'
$ownerScript = Join-Path $PSScriptRoot '..\sign-desktop-installer.ps1'
$buildScript = Join-Path $PSScriptRoot '..\ci\desktop-release-build-installer.ps1'
$work = New-Item -ItemType Directory -Path (Join-Path ([System.IO.Path]::GetTempPath()) "desktop-release-signing-$([Guid]::NewGuid().ToString('N'))")
$repoName = 'koniecdev/LotroKoniecDev'
$version = '0.3.0'
$runId = '4242'
$commit = '0123456789abcdef0123456789abcdef01234567'
$installerName = "LotroPoPolsku-Setup-$version.exe"
$failed = 0

# The test's own git settings: no background maintenance, and a name for its commits.
$env:GIT_CONFIG_GLOBAL = Join-Path $work 'gitconfig'
[System.IO.File]::WriteAllText($env:GIT_CONFIG_GLOBAL, "[maintenance]`n`tauto = false`n[user]`n`tname = Self-test`n`temail = self-test@example.invalid`n")

function Complete-Case([string] $name, [string[]] $problems) {
    if ($problems.Count -eq 0) {
        Write-Host "PASS  $name"
        return
    }
    $script:failed++
    Write-Host "FAIL  $name"
    $problems | ForEach-Object { Write-Host "      $_" }
}

function ConvertTo-Plain([string] $output) { return ($output -replace '\x1b\[[0-9;]*m', '') -replace '\s*\n\s*(\|\s*)?', ' ' }

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
function New-Exe([string] $path, [string] $source) {
    Set-Content -Path "$path.cs" -Value $source
    $compiled = & $csc /nologo "/out:$path" "$path.cs"
    if ($LASTEXITCODE -ne 0) { $compiled | Write-Host; throw "$path did not compile." }
}

# ---- The stand-in for gh. Each line of its list: a regex for the joined arguments, what to do (text, file, or
# copydir: copy a folder's files into the folder after --dir), the text or path, the exit code, how often the
# line may answer (no limit when empty or left out), and a program to start, as the owner starts SimplySign
# Desktop during a run; <NL> in a text stands for a line end. The first line that matches answers. It refuses
# every pending_deployments call: no script may approve.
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
        int clients = System.Diagnostics.Process.GetProcessesByName("SimplySignDesktop").Length;
        File.AppendAllText(Environment.GetEnvironmentVariable("STAND_IN_GH_LOG") + ".clients", clients + "\t" + line + "\n");
        if (line.Contains("pending_deployments")) { Console.Error.WriteLine("The stand-in never approves."); return 97; }
        string rulesPath = Environment.GetEnvironmentVariable("STAND_IN_GH_RULES");
        string[] rules = File.ReadAllLines(rulesPath);
        string usesPath = rulesPath + ".uses";
        int[] uses = new int[rules.Length];
        if (File.Exists(usesPath))
        {
            string[] counted = File.ReadAllLines(usesPath);
            for (int i = 0; i < counted.Length && i < uses.Length; i++) { int.TryParse(counted[i], out uses[i]); }
        }
        for (int i = 0; i < rules.Length; i++)
        {
            string[] parts = rules[i].Split('\t');
            if (parts.Length < 4 || !Regex.IsMatch(line, parts[0])) { continue; }
            if (parts.Length > 4 && parts[4] != "" && uses[i] >= int.Parse(parts[4])) { continue; }
            if (parts.Length > 5 && parts[5] != "") { System.Diagnostics.Process.Start(parts[5]); }
            uses[i]++;
            File.WriteAllLines(usesPath, Array.ConvertAll(uses, u => u.ToString()));
            Stream output = Console.OpenStandardOutput();
            if (parts[1] == "text") { byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(parts[2].Replace("<NL>", "\n")); output.Write(bytes, 0, bytes.Length); }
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

# Each rule: @(the call as gh gets it, what, value, exit code[, uses[, program]]). The call is matched whole and
# literally.
function Set-GhRules([object[]] $rules) {
    $lines = foreach ($rule in $rules) { (@("^$([regex]::Escape($rule[0]))$") + $rule[1..($rule.Count - 1)]) -join "`t" }
    [System.IO.File]::WriteAllLines($ghRules, [string[]] @($lines))
    Remove-Item -LiteralPath "$ghRules.uses" -ErrorAction SilentlyContinue
    [System.IO.File]::WriteAllText($ghLog, '')
    [System.IO.File]::WriteAllText("$ghLog.clients", '')
}
function Get-GhCalls { return @([System.IO.File]::ReadAllLines($ghLog) | Where-Object { $_ }) }
# How many SimplySign Desktop processes ran at each call whose text starts with $start.
function Get-ClientsAt([string] $start) {
    return @([System.IO.File]::ReadAllLines("$ghLog.clients") | Where-Object { $_.Split("`t", 2)[1].StartsWith($start) } | ForEach-Object { [int] $_.Split("`t", 2)[0] })
}

function ConvertTo-Line($value) { return ConvertTo-Json -InputObject $value -Compress -Depth 10 }
function New-Release([long] $id, [string] $tag, [bool] $draft, [string] $name, [object[]] $assets) {
    return [ordered]@{ id = $id; tag_name = $tag; draft = $draft; name = $name; assets = @($assets) }
}
function New-Asset([long] $id, [string] $name) { return [ordered]@{ id = $id; name = $name } }
# gh api --paginate --slurp: one array of pages.
function ConvertTo-Pages([object[]] $releases) { return ConvertTo-Line @(, @($releases)) }
# More than one page, as a list of over 100 releases comes back.
function ConvertTo-PageList([object[]] $pages) {
    $wrapped = foreach ($page in $pages) { , @($page) }
    return ConvertTo-Line @($wrapped)
}
$listCall = "api --paginate --slurp repos/$repoName/releases?per_page=100"
function Get-AssetCall([long] $id) { return "api -H Accept: application/octet-stream repos/$repoName/releases/assets/$id" }

$store = 'Cert:\CurrentUser\My'
$authority = New-SelfSignedCertificate -Type Custom -Subject 'CN=Certum stand-in' -KeyUsage CertSign -CertStoreLocation $store `
    -TextExtension '2.5.29.19={text}CA=true' -NotBefore (Get-Date).AddDays(-30) -NotAfter (Get-Date).AddDays(60)
$otherAuthority = New-SelfSignedCertificate -Type Custom -Subject 'CN=Other authority stand-in' -KeyUsage CertSign -CertStoreLocation $store `
    -TextExtension '2.5.29.19={text}CA=true' -NotBefore (Get-Date).AddDays(-30) -NotAfter (Get-Date).AddDays(60)
$certificates = @($authority, $otherAuthority)
$clientPath = Join-Path $work 'SimplySignDesktop.exe'
try {
    $owner = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Owner stand-in' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(5)
    $someoneElse = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Someone else' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(5)
    $notCertum = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Not from Certum' -Signer $otherAuthority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(5)
    $certificates += $owner, $someoneElse, $notCertum

    # An exe with the given product version text and file version.
    function New-StampedFile([string] $folder, [string] $name, [string] $productText, [string] $fileVersion, $signer, [bool] $timestamp = $true, [string] $chain = 'All') {
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        $path = Join-Path $folder $name
        New-Exe $path @"
[assembly: System.Reflection.AssemblyInformationalVersion("$productText")]
[assembly: System.Reflection.AssemblyFileVersion("$fileVersion")]
public static class Program { public static void Main() { } }
"@
        if ($null -ne $signer) {
            $signing = @{ LiteralPath = $path; Certificate = $signer; HashAlgorithm = 'SHA256'; IncludeChain = $chain }
            if ($timestamp) { $signing.TimestampServer = 'http://time.certum.pl' }
            # The timestamp server can refuse for a moment, as the build's own signing allows for.
            for ($attempt = 1; $attempt -le 4; $attempt++) {
                $result = Set-AuthenticodeSignature @signing
                if ($null -ne $result.SignerCertificate -and (-not $timestamp -or $null -ne $result.TimeStamperCertificate)) { break }
                if ($attempt -eq 4) { throw "Signing $path failed: $($result.StatusMessage)" }
                Start-Sleep -Seconds 10
            }
        }
        return $path
    }
    # An installer as the owner's script hands it on, with its .sha256. Inno Setup pads the stamp with spaces.
    function New-ServedInstaller([string] $label, [string] $productText, $signer, [string] $lineEnd = "`n", [bool] $timestamp = $true, [string] $chain = 'All') {
        $path = New-StampedFile (Join-Path $work "served-$label") $installerName $productText.PadRight(50) "$version.0" $signer $timestamp $chain
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant()
        [System.IO.File]::WriteAllText("$path.sha256", "$hash  $installerName$lineEnd", [System.Text.Encoding]::ASCII)
        return @{ Path = $path; Hash = $hash }
    }

    . (Join-Path $PSScriptRoot '..\ci\desktop-release-shared.ps1')
    $stamp = Get-BuildStamp $version $commit $runId
    $good = New-ServedInstaller 'good' $stamp $owner
    $otherRun = New-ServedInstaller 'other-run' (Get-BuildStamp $version $commit '4243') $owner
    $otherVersion = New-ServedInstaller 'other-version' (Get-BuildStamp '0.2.9' $commit $runId) $owner
    $otherCommit = New-ServedInstaller 'other-commit' (Get-BuildStamp $version ('f' * 40) $runId) $owner
    $unsigned = New-ServedInstaller 'unsigned' $stamp $null
    $otherSigner = New-ServedInstaller 'other-signer' $stamp $someoneElse
    $crlf = New-ServedInstaller 'crlf' $stamp $owner "`r`n"
    $noTimestamp = New-ServedInstaller 'no-timestamp' $stamp $owner "`n" $false
    $noIssuerInside = New-ServedInstaller 'no-issuer-inside' $stamp $owner "`n" $true 'Signer'
    $otherIssuer = New-ServedInstaller 'other-issuer' $stamp $notCertum
    $tag = Get-TransportTag $runId
    $goodAssets = @((New-Asset 11 $installerName), (New-Asset 12 "$installerName.sha256"))

    # ================= desktop-release-take-signed.ps1 =================
    # $pages: the releases as more than one page, in place of $releases.
    function Invoke-Take([string] $pin, [object[]] $releases, $served, [bool] $releaseDefaults = $false, [int] $listExit = 0, [int] $installerExit = 0, [hashtable] $override = @{}, [object[]] $pages = $null) {
        $list = if ($null -ne $pages) { ConvertTo-PageList $pages } else { ConvertTo-Pages $releases }
        $rules = @(, @($listCall, 'text', $list, $listExit))
        if ($null -ne $served) {
            $rules += , @((Get-AssetCall 11), 'file', $served.Path, $installerExit)
            $rules += , @((Get-AssetCall 12), 'file', "$($served.Path).sha256", 0)
            $rules += , @((Get-AssetCall 13), 'file', "$($served.Path).sha256", 0)
        }
        Set-GhRules $rules
        $outputFile = Join-Path $work "github-output-$([Guid]::NewGuid().ToString('N')).txt"
        New-Item -ItemType File -Path $outputFile | Out-Null
        $outDir = Join-Path $work "taken-$([Guid]::NewGuid().ToString('N'))"
        # Every value is set here, so the CI job's own run attempt never reaches the script.
        $environment = @{ GITHUB_REPOSITORY = $repoName; GITHUB_RUN_ID = $runId; GITHUB_RUN_ATTEMPT = '1'; GITHUB_SHA = $commit; APP_VERSION = $version
            INSTALLER_NAME = $installerName; SIGNER_THUMBPRINT = $pin; GITHUB_OUTPUT = $outputFile }
        foreach ($change in $override.GetEnumerator()) { $environment[$change.Name] = $change.Value }
        # A self-signed chain reads UnknownError on Windows; only the release default case keeps Valid.
        $arguments = @('-OutputDir', $outDir, '-Gh', $standIn)
        if (-not $releaseDefaults) { $arguments += '-ExpectedStatus', 'UnknownError' }
        try {
            foreach ($variable in $environment.GetEnumerator()) { Set-Item -Path "Env:$($variable.Name)" -Value $variable.Value }
            $output = (& pwsh -NoProfile -File $takeScript @arguments 2>&1 | ForEach-Object { "$_" }) -join "`n"
            $exitCode = $LASTEXITCODE
        }
        finally {
            foreach ($variable in $environment.GetEnumerator()) { Remove-Item -Path "Env:$($variable.Name)" -ErrorAction SilentlyContinue }
        }
        return @{ ExitCode = $exitCode; Plain = (ConvertTo-Plain $output); GhOutput = "$(Get-Content -Path $outputFile -Raw)".Trim(); Dir = $outDir }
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
    Complete-Case 'take: the draft of this run, stamped for it (padded as Inno Setup pads it) and signed by the pinned certificate' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if (($result.GhOutput -replace "`r", '') -cne "installer=$($good.Hash)`ndraft=7") { "it handed on '$($result.GhOutput)'" }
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
        @('an installer stamped for another version', $owner.Thumbprint, @($draft), $otherVersion, 'was made for'),
        @('an installer stamped for another commit', $owner.Thumbprint, @($draft), $otherCommit, 'was made for'),
        @('an unsigned installer', $owner.Thumbprint, @($draft), $unsigned, 'is NotSigned'),
        @('an installer signed by someone else', $owner.Thumbprint, @($draft), $otherSigner, 'is signed with the certificate'),
        @('a signature with no timestamp', $owner.Thumbprint, @($draft), $noTimestamp, 'has no timestamp'),
        @('a signature that does not hold its issuer''s certificate', $owner.Thumbprint, @($draft), $noIssuerInside, 'does not hold the certificate of its issuer'),
        @('a signature from an issuer that is not Certum', $notCertum.Thumbprint, @($draft), $otherIssuer, 'not from Certum')
    )
    foreach ($case in $refusals) {
        $name, $pin, $releases, $served, $expected = $case
        Complete-Case "take refuses: $name" @(Get-TakeRefusalProblems (Invoke-Take $pin $releases $served) $expected)
    }
    # Over 100 releases come back as more than one page: the draft can be on any of them.
    $published = @(1..3 | ForEach-Object { New-Release (600 + $_) "desktop-v0.1.$_" $false "desktop-v0.1.$_" @() })
    $result = Invoke-Take $owner.Thumbprint @() $good $false 0 0 @{} @(, $published + , @($draft))
    Complete-Case 'take: the draft of this run on the second page of releases' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if (($result.GhOutput -replace "`r", '') -cne "installer=$($good.Hash)`ndraft=7") { "it handed on '$($result.GhOutput)'" }
    )
    $result = Invoke-Take $owner.Thumbprint @() $good $false 0 0 @{} @(, @($draft) + , @((New-Release 8 $tag $true 'x' $goodAssets)))
    Complete-Case 'take refuses: one draft of this run on each of two pages' @(Get-TakeRefusalProblems $result 'Found 2 draft releases')

    Complete-Case 'take refuses, with the release defaults: a signature Windows does not trust' @(
        Get-TakeRefusalProblems (Invoke-Take $owner.Thumbprint @($draft) $good $true) 'is UnknownError, not Valid'
    )
    Complete-Case 'take refuses: a release list it cannot read' @(
        Get-TakeRefusalProblems (Invoke-Take $owner.Thumbprint @($draft) $good $false 1) 'Could not list the releases'
    )
    Complete-Case 'take refuses: an installer it cannot download' @(
        Get-TakeRefusalProblems (Invoke-Take $owner.Thumbprint @($draft) $good $false 0 1) "Could not download $installerName"
    )
    $null = Invoke-Take '' @($draft) $good
    Complete-Case 'take: a missing pin stops it before it asks GitHub anything' @(if (@(Get-GhCalls).Count -gt 0) { "it called gh: $(@(Get-GhCalls) -join '; ')" })
    # The workflow's own values, broken as only a wrong edit of the workflow could break them, and the attempt
    # number a plain re-run gives.
    $environmentRefusals = @(
        @('a commit that is not one', @{ GITHUB_SHA = 'abc' }, 'is not a commit'),
        @('a version that is not X.Y.Z', @{ APP_VERSION = '0.3' }, 'is not X.Y.Z'),
        @('an installer name for another version', @{ INSTALLER_NAME = 'LotroPoPolsku-Setup-0.2.9.exe' }, 'does not name version'),
        @('a run id that is not a number', @{ GITHUB_RUN_ID = 'x' }, 'is not a number'),
        @('a re-run', @{ GITHUB_RUN_ATTEMPT = '2' }, 'This is attempt 2 of the run. A re-run never takes a signed installer'),
        @('a run attempt that is not one', @{ GITHUB_RUN_ATTEMPT = '01' }, 'is not a run attempt')
    )
    foreach ($case in $environmentRefusals) {
        $name, $override, $expected = $case
        Complete-Case "take refuses: $name" @(Get-TakeRefusalProblems (Invoke-Take $owner.Thumbprint @($draft) $good $false 0 0 $override) $expected)
    }

    # ================= desktop-release-build-installer.ps1, the checks before Inno Setup =================
    $buildRefusals = @(
        @('a version that is not X.Y.Z', '3.0', "3.0+$($commit.Substring(0, 12)).$runId", ('A' * 40), 'is not X.Y.Z'),
        @('a stamp for another version', $version, "0.2.9+$($commit.Substring(0, 12)).$runId", ('A' * 40), 'is not 0.3.0+'),
        @('a stamp with the whole commit', $version, "$version+$commit.$runId", ('A' * 40), 'is not 0.3.0+'),
        @('a stamp longer than Inno Setup keeps', $version, "$version+$($commit.Substring(0, 12)).$('1' * 32)", ('A' * 40), 'longer than the 50 characters'),
        @('no certificate', $version, $stamp, 'not-a-thumbprint', 'No certificate to sign with')
    )
    foreach ($case in $buildRefusals) {
        $name, $buildVersion, $buildStamp, $thumbprint, $expected = $case
        $output = (& pwsh -NoProfile -File $buildScript -PublishDir $work -Version $buildVersion -Stamp $buildStamp -Thumbprint $thumbprint -OutputDir (Join-Path $work 'never') -RepoRoot $work 2>&1 | ForEach-Object { "$_" }) -join "`n"
        $exitCode = $LASTEXITCODE
        Complete-Case "build refuses: $name" @(
            if ($exitCode -eq 0) { 'it exited with 0' }
            if (-not (ConvertTo-Plain $output).Contains($expected)) { "the output does not say '$expected': $(ConvertTo-Plain $output)" }
            if (Test-Path (Join-Path $work 'never')) { 'it wrote an installer folder' }
        )
    }
    # The build script looks for Inno Setup 6 and signtool under Program Files (x86): a folder that lacks them.
    $fakeProgramFiles = New-Item -ItemType Directory -Path (Join-Path $work 'program-files')
    function Invoke-BuildWithTools {
        $realProgramFiles = ${env:ProgramFiles(x86)}
        ${env:ProgramFiles(x86)} = $fakeProgramFiles.FullName
        try {
            $output = (& pwsh -NoProfile -File $buildScript -PublishDir $work -Version $version -Stamp $stamp -Thumbprint ('A' * 40) `
                -OutputDir (Join-Path $work 'never') -RepoRoot $work 2>&1 | ForEach-Object { "$_" }) -join "`n"
            $exitCode = $LASTEXITCODE
        }
        finally { ${env:ProgramFiles(x86)} = $realProgramFiles }
        return @{ ExitCode = $exitCode; Plain = (ConvertTo-Plain $output) }
    }
    foreach ($case in @(@('no Inno Setup 6 for all users', 'Inno Setup 6 is not at'), @('no signtool', 'No signtool.exe'))) {
        $name, $expected = $case
        $result = Invoke-BuildWithTools
        Complete-Case "build refuses: $name" @(
            if ($result.ExitCode -eq 0) { 'it exited with 0' }
            if (-not $result.Plain.Contains($expected)) { "the output does not say '$expected': $($result.Plain)" }
        )
        # The second case finds a compiler where it looks, and no signtool.
        New-Item -ItemType Directory -Force -Path (Join-Path $fakeProgramFiles 'Inno Setup 6') | Out-Null
        Set-Content -Path (Join-Path $fakeProgramFiles 'Inno Setup 6\ISCC.exe') -Value 'not a compiler'
    }

    # ================= sign-desktop-installer.ps1, function by function =================
    $testVersion, $testRunId = $version, $runId
    . $ownerScript
    # The dot-source sets the script's own parameters, and PowerShell's names ignore case.
    $Gh = $standIn
    $version, $runId = $testVersion, $testRunId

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
            head_sha = $commit; display_title = "Desktop release $version"; actor = [ordered]@{ login = 'owner' }; triggering_actor = [ordered]@{ login = 'owner' }; run_attempt = 1 }
        foreach ($change in $changes.GetEnumerator()) { $run[$change.Name] = $change.Value }
        return $run
    }
    $returned = Assert-Run ([pscustomobject] (New-Run)) 'owner'
    Complete-Case 'owner: a release run of main that you started and that waits' @(if ($returned -cne $version) { "it returned '$returned', not $version" })
    $runRefusals = @(
        @('another workflow', @{ path = '.github/workflows/ci.yml' }, 'is not a run of'),
        @('a push run', @{ event = 'push' }, 'was not started with Run workflow'),
        @('a run of another branch', @{ head_branch = 'feature' }, 'is not a run of main'),
        @('a run that does not wait', @{ status = 'in_progress' }, 'not waiting for an approval'),
        @('a run someone else started', @{ triggering_actor = [ordered]@{ login = 'someone' } }, 'was started by someone'),
        @('a run someone else started first and you re-ran', @{ actor = [ordered]@{ login = 'someone' } }, 'was first started by someone'),
        @('a title with no full version', @{ display_title = 'Desktop release 0.3' }, "not 'Desktop release X.Y.Z'"),
        @('version 0.0.0', @{ display_title = 'Desktop release 0.0.0' }, 'never released'),
        @('no commit', @{ head_sha = 'abc' }, 'names no commit'),
        @('a re-run', @{ run_attempt = 2 }, 'is attempt 2. A re-run is never signed'),
        @('no run attempt', @{ run_attempt = $null }, 'names no run attempt')
    )
    foreach ($case in $runRefusals) {
        $name, $changes, $expected = $case
        Complete-Case "owner refuses: $name" @(Get-RefusalProblems { Assert-Run ((ConvertTo-Line (New-Run $changes)) | ConvertFrom-Json) 'owner' } $expected)
    }
    $noAttemptField = New-Run
    $noAttemptField.Remove('run_attempt')
    Complete-Case 'owner refuses: a run answer with no run_attempt field' @(Get-RefusalProblems { Assert-Run ((ConvertTo-Line $noAttemptField) | ConvertFrom-Json) 'owner' } 'names no run attempt')

    # A job record as the jobs API gives it, with the runner fields the runner check reads. The shapes are copied
    # from real runs: a job that ran has a runner and steps, one that never got a runner has neither.
    function New-JobRecord([string] $name, [int] $attempt, $runnerId, $groupId, [string] $groupName, [int] $steps, [string] $status = 'completed', [string] $conclusion = 'success', [string] $runnerName = '') {
        if (-not $runnerName -and $null -ne $runnerId -and $runnerId -gt 0) { $runnerName = "GitHub Actions $runnerId" }
        return [ordered]@{ name = $name; status = $status; conclusion = $conclusion; run_attempt = $attempt; runner_id = $runnerId
            runner_name = $(if ($runnerName) { $runnerName } else { $null }); runner_group_id = $groupId
            runner_group_name = $(if ($groupName) { $groupName } else { $null }); steps = @(for ($i = 1; $i -le $steps; $i++) { [ordered]@{ number = $i } }) }
    }
    $runnerIds = @{ next = 1000015958 }
    function New-Job([string] $name, [string] $status, [string] $conclusion = '', [int] $attempt = 1) {
        if (($status -ceq 'completed' -and $conclusion -cne 'skipped') -or $status -ceq 'in_progress') {
            $runnerIds.next++
            return New-JobRecord $name $attempt $runnerIds.next 0 'GitHub Actions' 1 $status $conclusion
        }
        return New-JobRecord $name $attempt $null $null '' 0 $status $conclusion
    }
    $firstGate = @((New-Job 'Build the app' 'completed' 'success'), (New-Job 'Build and sign the installer' 'completed' 'skipped'), (New-Job 'Take the installer the owner signed' 'waiting'))
    $secondGate = @((New-Job 'Build the app' 'completed' 'success'), (New-Job 'Take the installer the owner signed' 'completed' 'success'), (New-Job 'Check the signatures, install and uninstall' 'completed' 'success'), (New-Job 'Tag and publish the release' 'waiting'))
    $taken = @((New-Job 'Build the app' 'completed' 'success'), (New-Job 'Take the installer the owner signed' 'completed' 'success'), (New-Job 'Check the signatures, install and uninstall' 'queued'))
    function ConvertTo-Jobs([object[]] $jobs, [int] $total = -1) {
        return (ConvertTo-Line ([ordered]@{ total_count = $(if ($total -ge 0) { $total } else { @($jobs).Count }); jobs = @($jobs) }))
    }
    function Get-Jobs([object[]] $jobs) { return (ConvertTo-Jobs $jobs | ConvertFrom-Json).jobs }
    Complete-Case 'owner: the first gate, with no record of the later jobs yet' @(Get-PassProblems { Assert-FirstGate (Get-Jobs $firstGate) })
    Complete-Case 'owner: the first gate, with the later jobs pending' @(Get-PassProblems { Assert-FirstGate (Get-Jobs ($firstGate + (New-Job 'Check the signatures, install and uninstall' 'pending'))) })
    $gateRefusals = @(
        @('the second gate', $secondGate, 'does not wait for its approval'),
        @('a failed build', @((New-Job 'Build the app' 'completed' 'failure'), (New-Job 'Take the installer the owner signed' 'waiting')), 'has not succeeded'),
        @('an install test that runs', ($firstGate + (New-Job 'Check the signatures, install and uninstall' 'in_progress')), 'is already in_progress')
    )
    foreach ($case in $gateRefusals) {
        $name, $jobs, $expected = $case
        Complete-Case "owner refuses: $name" @(Get-RefusalProblems { Assert-FirstGate (Get-Jobs $jobs) } $expected)
    }

    # The runner check (#1709), with the record shapes of real runs.
    function Get-Answer([object[]] $jobs, [int] $total = -1) { return (ConvertTo-Jobs $jobs $total | ConvertFrom-Json) }
    $buildRecord = New-JobRecord 'Build the app' 1 1000015958 0 'GitHub Actions' 10
    $takeRecord = New-JobRecord 'Take the installer the owner signed' 1 1000015960 0 'GitHub Actions' 7
    $selfHosted = New-JobRecord 'Build the app' 1 17 1 'Default' 10 -runnerName 'build-box'
    Complete-Case 'owner: the runners of the first gate' @(Get-PassProblems { Assert-GitHubRunners (Get-Answer $firstGate) })
    Complete-Case 'owner: a job that never got a runner' @(Get-PassProblems { Assert-GitHubRunners (Get-Answer @($buildRecord, (New-JobRecord 'Build and sign the installer' 1 0 0 '' 0 'completed' 'skipped'))) })
    Complete-Case 'owner: the copies that "Re-run failed jobs" lists of the jobs it did not run again' @(Get-PassProblems {
            Assert-GitHubRunners (Get-Answer @($buildRecord, $takeRecord, (New-JobRecord 'Build the app' 2 1000015958 $null 'GitHub Actions' 10),
                (New-JobRecord 'Take the installer the owner signed' 2 1000015960 $null 'GitHub Actions' 7), (New-JobRecord 'Tag and publish the release' 2 1000016101 0 'GitHub Actions' 10)))
        })
    $runnerRefusals = @(
        @('a self-hosted runner', @($selfHosted), "ran on the runner 'build-box' in the group 'Default', not on GitHub's own machines"),
        @('a runner group named like GitHub''s', @((New-JobRecord 'Build the app' 1 17 3 'GitHub Actions' 10)), "ran on the runner 'GitHub Actions 17' in the group 'GitHub Actions'"),
        @('a copy with no earlier record', @($takeRecord, (New-JobRecord 'Build the app' 2 17 $null 'GitHub Actions' 10)), "The job 'Build the app' of attempt 2 ran on"),
        @('a copy whose earlier record had another runner', @($buildRecord, (New-JobRecord 'Build the app' 2 17 $null 'GitHub Actions' 10)), "The job 'Build the app' of attempt 2 ran on"),
        @('a copy of a self-hosted record', @($selfHosted, (New-JobRecord 'Build the app' 2 17 $null 'Default' 10 -runnerName 'build-box')), "The job 'Build the app' of attempt 1 ran on"),
        @('a record in another runner group with the runner id of an earlier hosted record', @($buildRecord, (New-JobRecord 'Build the app' 2 1000015958 1 'Default' 10 -runnerName 'build-box')), "The job 'Build the app' of attempt 2 ran on the runner 'build-box' in the group 'Default'"),
        @('a copy with steps and no runner id', @((New-JobRecord 'Build the app' 1 $null 0 'GitHub Actions' 10), (New-JobRecord 'Build the app' 2 $null $null 'GitHub Actions' 10)), "The job 'Build the app' of attempt 2 ran on"),
        @('a copy whose earlier record never ran', @((New-JobRecord 'Build the app' 1 0 0 '' 0 'completed' 'skipped'), (New-JobRecord 'Build the app' 2 0 $null '' 5)), "The job 'Build the app' of attempt 2 ran on"),
        @('a job with steps and no runner', @($takeRecord, (New-JobRecord 'Build the app' 1 $null 1 'Default' 5)), "The job 'Build the app' of attempt 1 ran on the runner '' in the group 'Default'"),
        @('a job with steps and runner 0', @($takeRecord, (New-JobRecord 'Build the app' 1 0 1 'Default' 5)), "The job 'Build the app' of attempt 1 ran on the runner '' in the group 'Default'"),
        @('a copy whose hosted record is in a later attempt', @((New-JobRecord 'Build the app' 1 1000015958 $null 'GitHub Actions' 10), (New-JobRecord 'Build the app' 2 1000015958 0 'GitHub Actions' 10)), "The job 'Build the app' of attempt 1 ran on"),
        @('a copy whose earlier record is another job''s', @($takeRecord, (New-JobRecord 'Build the app' 2 1000015960 $null 'GitHub Actions' 10)), "The job 'Build the app' of attempt 2 ran on"),
        @('a runner in group 0 under another name', @((New-JobRecord 'Build the app' 1 17 0 'Default' 10 -runnerName 'build-box')), "ran on the runner 'build-box' in the group 'Default'"),
        @('a runner with no step', @((New-JobRecord 'Build the app' 1 17 1 'Default' 0 -runnerName 'build-box')), "ran on the runner 'build-box' in the group 'Default'"),
        @('a runner name with control characters', @((New-JobRecord 'Build the app' 1 17 1 'Default' 10 -runnerName "box`e[2K")), "the runner 'box?[2K'"),
        @('a job name with control characters', @((New-JobRecord "Build`e[2K" 1 17 1 'Default' 10 -runnerName 'build-box')), "The job 'Build?[2K' of attempt 1")
    )
    foreach ($case in $runnerRefusals) {
        $name, $jobs, $expected = $case
        Complete-Case "owner refuses: $name" @(Get-RefusalProblems { Assert-GitHubRunners (Get-Answer $jobs) } $expected)
    }
    Complete-Case 'owner refuses: more job records than were read' @(Get-RefusalProblems { Assert-GitHubRunners (Get-Answer @($buildRecord) 101) } 'The run has 101 job records, and only 1 could be read.')
    $laterJob = New-JobRecord 'Check the signatures, install and uninstall' 1 1000015961 $null 'GitHub Actions' 0 'in_progress' ''
    Complete-Case 'owner: with names, a job outside them with no runner group yet is not checked' @(Get-PassProblems { Assert-GitHubRunners (Get-Answer @($buildRecord, $takeRecord, $laterJob)) @('Build the app', 'Take the installer the owner signed') })
    $foreignLaterJob = New-JobRecord 'Check the signatures, install and uninstall' 1 17 1 'Default' 3 'in_progress' '' -runnerName 'build-box'
    Complete-Case 'owner refuses: with names, a job outside them in another runner group' @(Get-RefusalProblems { Assert-GitHubRunners (Get-Answer @($buildRecord, $takeRecord, $foreignLaterJob)) @('Build the app', 'Take the installer the owner signed') } "The job 'Check the signatures, install and uninstall' of attempt 1 ran on the runner 'build-box' in the group 'Default'")
    Complete-Case 'owner refuses: with names, a named job with a runner and no runner group' @(Get-RefusalProblems { Assert-GitHubRunners (Get-Answer @($takeRecord, (New-JobRecord 'Build the app' 2 17 $null 'GitHub Actions' 10))) @('Build the app', 'Take the installer the owner signed') } "The job 'Build the app' of attempt 2 ran on")
    $groupZeroLaterJob = New-JobRecord 'Check the signatures, install and uninstall' 1 17 0 'Default' 3 'in_progress' '' -runnerName 'build-box'
    Complete-Case 'owner refuses: with names, a job outside them in group 0 under another name' @(Get-RefusalProblems { Assert-GitHubRunners (Get-Answer @($buildRecord, $takeRecord, $groupZeroLaterJob)) @('Build the app', 'Take the installer the owner signed') } "ran on the runner 'build-box' in the group 'Default'")
    Complete-Case 'owner refuses: with names, a named job on a machine that is not GitHub''s' @(Get-RefusalProblems { Assert-GitHubRunners (Get-Answer @($selfHosted, $laterJob)) @('Build the app', 'Take the installer the owner signed') } "The job 'Build the app' of attempt 1 ran on the runner 'build-box'")
    Complete-Case 'owner refuses: with names, the count check still covers every record' @(Get-RefusalProblems { Assert-GitHubRunners (Get-Answer @($buildRecord, $laterJob) 3) @('Build the app') } 'The run has 3 job records, and only 2 could be read.')
    Complete-Case 'owner refuses: one job record more than were read' @(Get-RefusalProblems { Assert-GitHubRunners (Get-Answer @($buildRecord) 2) } 'The run has 2 job records, and only 1 could be read.')
    Complete-Case 'owner refuses: an answer with no total count' @(Get-RefusalProblems { Assert-GitHubRunners ((ConvertTo-Line ([ordered]@{ jobs = @($buildRecord) })) | ConvertFrom-Json) } 'no total count')
    foreach ($case in @(@('null', $null), @('below zero', -1), @('a word', 'many'))) {
        $name, $total = $case
        Complete-Case "owner refuses: a total count that is $name" @(Get-RefusalProblems { Assert-GitHubRunners ((ConvertTo-Line ([ordered]@{ total_count = $total; jobs = @($buildRecord) })) | ConvertFrom-Json) } 'no total count')
    }

    # A git repository with a remote, holding the files the owner's script runs, so the checkout checks and the
    # whole run below work as on the owner's computer, where the script checks its own checkout.
    $origin = Join-Path $work 'origin.git'
    $clone = Join-Path $work 'clone'
    $repoRoot = Join-Path $PSScriptRoot '..\..'
    git init --quiet --bare $origin
    git init --quiet $clone
    foreach ($file in @('scripts\sign-desktop-installer.ps1', 'scripts\ci\desktop-release-shared.ps1', 'scripts\ci\desktop-release-build-installer.ps1',
            'installer\LotroPoPolsku.iss', 'src\Player\LotroKoniecDev.DesktopApp.Presentation\Assets\app.ico', 'LICENSE', 'THIRD-PARTY-NOTICES.md')) {
        New-Item -ItemType Directory -Force -Path (Split-Path (Join-Path $clone $file)) | Out-Null
        Copy-Item -LiteralPath (Join-Path $repoRoot $file) -Destination (Join-Path $clone $file)
    }
    git -C $clone add --all
    git -C $clone commit --quiet -m one
    git -C $clone remote add origin $origin
    git -C $clone push --quiet origin HEAD:refs/heads/main
    if ($LASTEXITCODE -ne 0) { throw 'The test repository was not made.' }
    $cloneCommit = "$(git -C $clone rev-parse HEAD)"

    Complete-Case 'owner: a clean checkout of a commit on origin/main' @(Get-PassProblems { Assert-Checkout $cloneCommit $clone })
    Complete-Case 'owner refuses: a checkout at another commit' @(Get-RefusalProblems { Assert-Checkout ('0' * 40) $clone } "not at the run's commit")
    Set-Content -Path (Join-Path $clone 'stray.txt') -Value 'x'
    Complete-Case 'owner refuses: a checkout with an untracked file' @(Get-RefusalProblems { Assert-Checkout $cloneCommit $clone } 'has changes or untracked files')
    Remove-Item -LiteralPath (Join-Path $clone 'stray.txt')
    Add-Content -Path (Join-Path $clone 'LICENSE') -Value 'two'
    git -C $clone commit --quiet -am two
    Complete-Case 'owner refuses: a commit that is not on origin/main' @(Get-RefusalProblems { Assert-Checkout "$(git -C $clone rev-parse HEAD)" $clone } 'is not on origin/main')
    git -C $clone reset --quiet --hard $cloneCommit
    Complete-Case 'owner refuses: a folder that is not a git checkout' @(Get-RefusalProblems { Assert-Checkout $cloneCommit $work } 'is not a git checkout')
    git -C $clone remote set-url origin (Join-Path $work 'no-such-origin.git')
    Complete-Case 'owner refuses: a fetch of origin that fails' @(Get-RefusalProblems { Assert-Checkout $cloneCommit $clone } 'git fetch origin main failed')
    git -C $clone remote set-url origin $origin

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
    Set-GhRules @(, @($listCall, 'text', (ConvertTo-PageList @(, @((New-Release 1 'one' $true 'one' @()), (New-Release 2 'two' $false 'two' @())) + , @((New-Release 3 'three' $true 'three' @())))), 0))
    $allReleases = @(Get-AllReleases $repoName $standIn)
    Complete-Case 'owner: reads every page of the release list' @(
        if ((($allReleases | ForEach-Object { $_.id }) -join ',') -cne '1,2,3') { "it read the releases $(($allReleases | ForEach-Object { $_.id }) -join ',')" }
    )
    Complete-Case 'owner: deletes only the drafts of runs that have ended' @(
        $problems
        if (($deletes -join '|') -cne "api -X DELETE repos/$repoName/releases/501") { "it deleted: $($deletes -join '; ')" }
    )
    Set-GhRules @(
        @("api repos/$repoName/actions/runs/111", 'text', '{"status":"completed"}', 0),
        @("api repos/$repoName/actions/runs/222", 'text', '{"status":"waiting"}', 0),
        @("api repos/$repoName/actions/runs/333", 'text', '', 1),
        @("api -X DELETE repos/$repoName/releases/501", 'text', '', 1)
    )
    Complete-Case 'owner refuses: a draft it cannot delete' @(Get-RefusalProblems { Remove-FinishedRunDrafts $releases $tag } 'Could not delete the draft signed-installer-run-111')

    $postCall = "api -X POST repos/$repoName/releases -f tag_name=$tag -f name=Signed installer for run $runId -F draft=true -f body=Carries the installer signed on the owner's computer to release run $runId. The run takes it and deletes it. Never publish it."
    $installerPath = Join-Path $work "upload\$installerName"
    Set-GhRules @(
        @($postCall, 'text', '{"id":9,"draft":true}', 0),
        @("release upload $tag $installerPath $installerPath.sha256 --repo $repoName", 'text', '', 0)
    )
    $problems = @(Get-PassProblems { Publish-TransportDraft $tag $runId $installerPath })
    $calls = @(Get-GhCalls)
    Complete-Case 'owner: makes a draft with no target commit and uploads both files to it' @(
        $problems
        if ($calls.Count -ne 2) { "it made $($calls.Count) calls: $($calls -join '; ')" }
        if (($calls -join ' ').Contains('target_commitish')) { 'it named a target commit' }
    )
    Set-GhRules @(, @($postCall, 'text', '{"id":9,"draft":false}', 0))
    Complete-Case 'owner refuses: a release that GitHub did not make a draft' @(Get-RefusalProblems { Publish-TransportDraft $tag $runId $installerPath } 'not a draft')

    # The app folder as the build job makes it: the exe and other makers' files beside it.
    function New-AppFolder([string] $label, [string] $fileVersion, $signer) {
        $folder = Join-Path $work "app-$label"
        $null = New-StampedFile $folder 'LotroPoPolsku.exe' $fileVersion $fileVersion $signer
        Set-Content -Path (Join-Path $folder 'other-maker.dll') -Value 'not ours'
        return $folder
    }
    $appFolders = @{ good = New-AppFolder 'good' "$version.0" $null; signed = New-AppFolder 'signed' "$version.0" $owner; old = New-AppFolder 'old' '0.2.9.0' $null }
    $appFolders.noExe = (New-Item -ItemType Directory -Path (Join-Path $work 'app-no-exe')).FullName
    Set-Content -Path (Join-Path $appFolders.noExe 'other-maker.dll') -Value 'not ours'
    $appCases = @(@('good', $null), @('signed', 'is already signed'), @('old', "is version 0.2.9.0, not $version"), @('noExe', 'has no LotroPoPolsku.exe'))
    foreach ($case in $appCases) {
        $label, $expected = $case
        $target = Join-Path $work "downloaded-$label"
        Set-GhRules @(, @("run download $runId --repo $repoName --name desktop-app --dir $target", 'copydir', $appFolders[$label], 0))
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

    # A stand-in for SimplySign Desktop: it runs on, and a /close start ends at once, as the client's does.
    New-Exe $clientPath @'
public static class Client
{
    public static void Main(string[] arguments)
    {
        if (System.Array.IndexOf(arguments, "/close") >= 0) { return; }
        System.Threading.Thread.Sleep(300000);
    }
}
'@
    function Get-StandInClients { return @(Get-Process -Name 'SimplySignDesktop' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $clientPath }) }
    $null = Start-Process -FilePath $clientPath -PassThru
    Start-Sleep -Seconds 1
    Complete-Case 'owner refuses: SimplySign Desktop already runs' @(Get-RefusalProblems { Assert-NoSigningClient } 'already runs')
    Stop-SigningClient
    Complete-Case 'owner: closes SimplySign Desktop after the signing' @(if (@(Get-StandInClients).Count -gt 0) { 'the client still runs' })
    Complete-Case 'owner: SimplySign Desktop does not run' @(Get-PassProblems { Assert-NoSigningClient })

    # The one valid Certum code signing certificate: an issuer with one valid certificate, and decoys that are not.
    $filterAuthority = New-SelfSignedCertificate -Type Custom -Subject 'CN=Filter authority stand-in' -KeyUsage CertSign -CertStoreLocation $store `
        -TextExtension '2.5.29.19={text}CA=true' -NotBefore (Get-Date).AddDays(-30) -NotAfter (Get-Date).AddDays(60)
    $certificates += $filterAuthority
    $wanted = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=the valid one' -Signer $filterAuthority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(20)
    $certificates += $wanted
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=ended' -Signer $filterAuthority -CertStoreLocation $store -NotBefore (Get-Date).AddDays(-10) -NotAfter (Get-Date).AddDays(-1)
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=not valid yet' -Signer $filterAuthority -CertStoreLocation $store -NotBefore (Get-Date).AddDays(1) -NotAfter (Get-Date).AddDays(29)
    $certificates += New-SelfSignedCertificate -Type SSLServerAuthentication -Subject 'CN=another use' -Signer $filterAuthority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(25)
    # Only its public part is in the store.
    $withKey = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=no private key' -Signer $filterAuthority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(40)
    $certificates += $withKey
    $publicPart = [System.Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadCertificate($withKey.RawData)
    Remove-Item -Path "$store\$($withKey.Thumbprint)" -DeleteKey
    $userStore = [System.Security.Cryptography.X509Certificates.X509Store]::new('My', 'CurrentUser')
    $userStore.Open('ReadWrite')
    $userStore.Add($publicPart)
    $userStore.Close()
    $picked = Select-SigningCertificate 'Filter authority stand-in'
    Complete-Case 'owner: picks the one valid Certum code signing certificate with a private key' @(
        if ($null -eq $picked -or $picked.Thumbprint -cne $wanted.Thumbprint) { "it picked $(if ($picked) { $picked.Subject } else { 'nothing' })" }
    )
    # A renewal: two valid certificates of the issuer, and the run accepts only the pinned one.
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=the renewed one' -Signer $filterAuthority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(50)
    Complete-Case 'owner refuses to choose between two valid certificates' @(Get-RefusalProblems { Select-SigningCertificate 'Filter authority stand-in' } 'offers 2 valid Certum code signing certificates')
    # As it comes from the Windows certificate window: lower case, spaces, an invisible mark in front.
    $messyWanted = "$([char] 0x200E)" + (($wanted.Thumbprint.ToLowerInvariant() -split '(..)' | Where-Object { $_ }) -join ' ')
    $chosen = Select-SigningCertificate 'Filter authority stand-in' $messyWanted
    Complete-Case 'owner: takes the certificate the owner names by its thumbprint, copied as Windows shows it' @(
        if ($null -eq $chosen -or $chosen.Thumbprint -cne $wanted.Thumbprint) { "it took $(if ($chosen) { $chosen.Subject } else { 'nothing' })" }
    )
    Complete-Case 'owner refuses a named certificate that is not valid' @(Get-RefusalProblems { Select-SigningCertificate 'Filter authority stand-in' $withKey.Thumbprint } 'No valid Certum code signing certificate has the thumbprint')
    Complete-Case 'owner: no certificate when none is valid for the issuer' @(if ($null -ne (Select-SigningCertificate 'No such issuer')) { 'it picked one' })
    # An issuer whose only certificate has ended: nothing else could win, so only the end date keeps it out.
    $endedAuthority = New-SelfSignedCertificate -Type Custom -Subject 'CN=Ended-only authority stand-in' -KeyUsage CertSign -CertStoreLocation $store `
        -TextExtension '2.5.29.19={text}CA=true' -NotBefore (Get-Date).AddDays(-30) -NotAfter (Get-Date).AddDays(60)
    $certificates += $endedAuthority
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=only ended' -Signer $endedAuthority -CertStoreLocation $store -NotBefore (Get-Date).AddDays(-10) -NotAfter (Get-Date).AddDays(-1)
    Complete-Case 'owner: no certificate when the issuer''s only one has ended' @(if ($null -ne (Select-SigningCertificate 'Ended-only authority stand-in')) { 'it picked the ended one' })

    # The token gh uses: a classic or OAuth token with repo or public_repo could approve a deployment.
    $userAnswer = 'HTTP/2.0 200 OK<NL>Content-Type: application/json; charset=utf-8<NL><NL>{"login":"owner"}'
    function Get-ScopedAnswer([string] $scopes) { return "HTTP/2.0 200 OK<NL>X-Oauth-Scopes: $scopes<NL>Content-Type: application/json<NL><NL>{`"login`":`"owner`"}" }
    foreach ($case in @(@('a fine-grained token, which names no scopes', $userAnswer, $null), @('a token with scopes that cannot approve', (Get-ScopedAnswer 'gist, read:org'), $null),
            @('a token with the repo scope', (Get-ScopedAnswer 'gist, repo, workflow'), "has the scopes 'gist, repo, workflow'"), @('a token with the public_repo scope', (Get-ScopedAnswer 'public_repo'), "has the scopes 'public_repo'"))) {
        $name, $answer, $expected = $case
        Set-GhRules @(, @('api -i user', 'text', $answer, 0))
        if ($null -eq $expected) {
            $login = Get-SignedInUser
            Complete-Case "owner: accepts $name" @(if ($login -cne 'owner') { "it read the login '$login'" })
        }
        else {
            Complete-Case "owner refuses: $name" @(Get-RefusalProblems { Get-SignedInUser } $expected)
        }
    }


    # ================= sign-desktop-installer.ps1, the whole run, in a process of its own =================
    # signtool puts no root into a file, so the run signs with a certificate that is its own issuer, as the
    # pull request leg does, and the only one of its issuer.
    $runSigner = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Certum run signer' -CertStoreLocation $store -NotAfter (Get-Date).AddDays(50)
    $certificates += $runSigner
    $cloneScript = Join-Path $clone 'scripts\sign-desktop-installer.ps1'
    $runJson = ConvertTo-Line (New-Run @{ head_sha = $cloneCommit })
    $workFolder = Join-Path $work 'owner-run'
    # Started from another folder: the script checks its own checkout, not the folder it is started from.
    function Invoke-Owner([object[]] $rules, [string] $issuer = 'Certum run signer', [string] $expectedStatus = 'UnknownError', [string[]] $extra = @()) {
        Set-GhRules $rules
        Push-Location $work
        try {
            # The empty line answers the script's "log in, then press Enter".
            $output = ('' | & pwsh -NoProfile -File $cloneScript $testRunId -Gh $standIn -PollSeconds 1 -ExpectedStatus $expectedStatus `
                -IssuerPattern $issuer -WorkFolder $workFolder @extra 2>&1 | ForEach-Object { "$_" }) -join "`n"
            $exitCode = $LASTEXITCODE
        }
        finally { Pop-Location }
        return @{ ExitCode = $exitCode; Plain = (ConvertTo-Plain $output); Calls = @(Get-GhCalls) }
    }
    function Get-DraftCalls([hashtable] $result) { return @($result.Calls | Where-Object { $_.StartsWith('api -X POST') -or $_.StartsWith('release upload') }) }
    $jobsCall = "api repos/$repoName/actions/runs/$testRunId/jobs?filter=all&per_page=100"
    $upload = "release upload $tag $workFolder\installer\$installerName $workFolder\installer\$installerName.sha256 --repo $repoName"
    $appDownload = "run download $testRunId --repo $repoName --name desktop-app --dir $workFolder\publish"
    # The run's answers in order: the first gate, the gate again before the upload, then what the waiting loop
    # sees: still waiting, no answer at all, and the installer taken.
    $waitingThenTaken = @(@((ConvertTo-Jobs $firstGate), 0, 1), @('', 1, 1), @((ConvertTo-Jobs $taken), 0, ''))
    # $first: rules that answer before the usual ones, to change one answer.
    function Get-RunRules([string] $installerSource, [object[]] $jobsBeforeUpload = $firstGate, [object[]] $afterUpload = $waitingThenTaken,
            [string] $appFolder = $appFolders.good, [string] $startDuringRun = '', [int] $uploadExit = 0, [object[]] $first = @()) {
        $rules = @($first)
        $rules += @(
            @('api -i user', 'text', $userAnswer, 0),
            @("api repos/$repoName/actions/runs/$testRunId", 'text', $runJson, 0),
            @($jobsCall, 'text', (ConvertTo-Jobs $firstGate), 0, 1),
            @($jobsCall, 'text', (ConvertTo-Jobs $jobsBeforeUpload), 0, 1)
        )
        foreach ($answer in $afterUpload) { $rules += , @($jobsCall, 'text', $answer[0], $answer[1], $answer[2]) }
        $rules += @(
            @($listCall, 'text', (ConvertTo-Pages @()), 0),
            @($appDownload, 'copydir', $appFolder, 0, '', $startDuringRun),
            @($postCall, 'text', '{"id":9,"draft":true}', 0),
            @($upload, 'text', '', $uploadExit),
            @("run download $testRunId --repo $repoName --name desktop-installer --dir $workFolder\taken", 'copydir', $installerSource, 0)
        )
        return $rules
    }

    # The owner starts SimplySign Desktop while the run's app downloads; the session must be closed again before
    # the draft is made.
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -startDuringRun $clientPath)
    $clientsAtDraft = @(Get-ClientsAt 'api -X POST') + @(Get-ClientsAt 'release upload')
    $clientsLeft = @(Get-StandInClients).Count
    Stop-SigningClient
    Complete-Case 'owner run: checks, builds, signs, closes SimplySign, uploads, waits out a moment with no answer, and the run took exactly its file' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if (-not $result.Plain.Contains("MATCH: run $testRunId took exactly the installer signed here")) { "it does not say MATCH: $($result.Plain)" }
        $matchHash = [regex]::Match($result.Plain, 'signed here \(SHA-256 ([0-9a-f]{64})\)').Groups[1].Value
        $compareHash = [regex]::Match($result.Plain, "\(Get-FileHash -Algorithm SHA256 -LiteralPath \.\\$([regex]::Escape($installerName))\)\.Hash -eq '([0-9a-f]{64})'").Groups[1].Value
        if (-not $matchHash -or $compareHash -cne $matchHash) { "it does not print the compare line with the MATCH hash: $($result.Plain)" }
        if (-not $result.Plain.Contains('Asking again')) { 'it did not wait out the moment with no answer' }
        if ($result.Calls.Count -eq 0 -or $result.Calls[0] -cne 'api -i user') { "its first call was '$(if ($result.Calls.Count) { $result.Calls[0] })'" }
        if (@($result.Calls | Where-Object { $_ -ceq $upload }).Count -ne 1) { 'it did not upload exactly once' }
        if ($clientsAtDraft.Count -ne 2 -or @($clientsAtDraft | Where-Object { $_ -gt 0 }).Count -gt 0) { "SimplySign Desktop still ran when it made and filled the draft: $($clientsAtDraft -join ', ')" }
        if ($clientsLeft -gt 0) { 'SimplySign Desktop still runs after the script' }
        if (Test-Path $workFolder) { 'it left the signed files behind' }
    )

    $result = Invoke-Owner (Get-RunRules (Split-Path $good.Path))
    Complete-Case 'owner run refuses: the run took a file other than the one signed here' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('MISMATCH')) { "it does not say MISMATCH: $($result.Plain)" }
        if (Test-Path $workFolder) { 'it left the signed files behind' }
    )

    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" $secondGate)
    Complete-Case 'owner run refuses: an approval came before the upload' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('does not wait for its approval')) { "it does not say so: $($result.Plain)" }
        if (@(Get-DraftCalls $result).Count -gt 0) { 'it made or filled a draft' }
    )

    $refused = @((New-Job 'Build the app' 'completed' 'success'), (New-Job 'Take the installer the owner signed' 'completed' 'failure'))
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" $firstGate @(, @((ConvertTo-Jobs $refused), 0, '')) `
        -first @(, @("api -X DELETE repos/$repoName/releases/9", 'text', '', 0)))
    Complete-Case 'owner run refuses: the run did not take the installer, and its signed draft goes at once' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('ended with failure: the run did not take the installer. Its draft signed-installer-run-4242 is deleted.')) { "it does not say so: $($result.Plain)" }
        if (@($result.Calls | Where-Object { $_ -ceq "api -X DELETE repos/$repoName/releases/9" }).Count -ne 1) { 'it did not delete its draft' }
        if (@($result.Calls | Where-Object { $_.Contains('desktop-installer') }).Count -gt 0) { 'it downloaded an installer anyway' }
    )

    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -uploadExit 1 -first @(, @("api -X DELETE repos/$repoName/releases/9", 'text', '', 0)))
    Complete-Case 'owner run refuses: an upload that failed, and deletes the draft it made' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('Could not upload the installer to the draft signed-installer-run-4242. The draft is deleted again.')) { "it does not say so: $($result.Plain)" }
        if (@($result.Calls | Where-Object { $_ -ceq "api -X DELETE repos/$repoName/releases/9" }).Count -ne 1) { 'it did not delete the draft it made' }
        if (@($result.Calls | Where-Object { $_.Contains('/jobs') }).Count -gt 2) { 'it waited for the run anyway' }
    )

    # A second signing for the same run, as after a first try that failed before the run took the installer: the
    # earlier draft goes before the new one.
    # Also a draft of a run that has ended, which the run deletes before it downloads anything.
    # Two pages of releases: this run's earlier draft on the first, the ended run's on the second.
    $earlier = ConvertTo-PageList @(, @((New-Release 777 $tag $true 'Signed installer for run 4242' $goodAssets)) + , @((New-Release 501 'signed-installer-run-111' $true 'x' @())))
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -first @(
            @($listCall, 'text', $earlier, 0),
            @("api repos/$repoName/actions/runs/111", 'text', '{"status":"completed"}', 0),
            @("api -X DELETE repos/$repoName/releases/501", 'text', '', 0),
            @("api -X DELETE repos/$repoName/releases/777", 'text', '', 0)))
    $endedAt = [Array]::IndexOf($result.Calls, "api -X DELETE repos/$repoName/releases/501")
    $deleteAt = [Array]::IndexOf($result.Calls, "api -X DELETE repos/$repoName/releases/777")
    $downloadAt = [Array]::IndexOf($result.Calls, $appDownload)
    $postAt = [Array]::IndexOf($result.Calls, ($result.Calls | Where-Object { $_.StartsWith('api -X POST') } | Select-Object -First 1))
    Complete-Case 'owner run: deletes an ended run''s draft first, signs the same run again, and deletes its earlier draft before the upload' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if ($endedAt -lt 0 -or $downloadAt -lt 0 -or $endedAt -gt $downloadAt) { 'it did not delete the ended run''s draft before the download' }
        if ($deleteAt -lt 0) { 'it did not delete the earlier draft' }
        if ($postAt -lt 0 -or $deleteAt -gt $postAt) { 'it made the new draft before it deleted the earlier one' }
        if (@($result.Calls | Where-Object { $_.Contains('DELETE') }).Count -ne 2) { 'it deleted other drafts too' }
    )

    $result = Invoke-Owner (Get-RunRules "$workFolder\installer") 'Certum run signer' 'Valid'
    Complete-Case 'owner run refuses: its own check of the signed files, before the upload' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('is UnknownError, not Valid')) { "it does not say so: $($result.Plain)" }
        if (@(Get-DraftCalls $result).Count -gt 0) { 'it made or filled a draft' }
    )

    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -first @(, @("run download $testRunId --repo $repoName --name desktop-installer --dir $workFolder\taken", 'text', '', 1)))
    Complete-Case 'owner run refuses: the file the run took cannot be downloaded' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains("Could not download the installer that run $testRunId took")) { "it does not say so: $($result.Plain)" }
        if ($result.Plain.Contains('MATCH:')) { 'it said MATCH' }
    )

    # The owner started SimplySign Desktop early, and the script stops before the signing.
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -first @(, @($appDownload, 'text', '', 1, '', $clientPath)))
    $clientsLeft = @(Get-StandInClients).Count
    Stop-SigningClient
    Complete-Case 'owner run refuses: the run''s app cannot be downloaded, and SimplySign Desktop is closed all the same' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains("Could not download the app of run $testRunId")) { "it does not say so: $($result.Plain)" }
        if (@(Get-DraftCalls $result).Count -gt 0) { 'it made or filled a draft' }
        if ($clientsLeft -gt 0) { 'SimplySign Desktop still runs after the script' }
    )

    # The checkout check is part of the run, not only a function. The owner started SimplySign Desktop during the
    # first checks, and the early stop closes it.
    Set-Content -Path (Join-Path $clone 'stray.txt') -Value 'x'
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -first @(, @('api -i user', 'text', $userAnswer, 0, '', $clientPath)))
    Remove-Item -LiteralPath (Join-Path $clone 'stray.txt')
    $clientsLeft = @(Get-StandInClients).Count
    Stop-SigningClient
    Complete-Case 'owner run refuses: its own checkout has an untracked file, and SimplySign Desktop is closed all the same' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('has changes or untracked files')) { "it does not say so: $($result.Plain)" }
        if (@($result.Calls | Where-Object { $_.StartsWith('run download') }).Count -gt 0) { 'it downloaded the app anyway' }
        if ($clientsLeft -gt 0) { 'SimplySign Desktop still runs after the script' }
    )

    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -first @(, @('api -i user', 'text', (Get-ScopedAnswer 'repo'), 0)))
    Complete-Case 'owner run refuses: a gh token that could approve, before it reads the run' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains("has the scopes 'repo'")) { "it does not say so: $($result.Plain)" }
        if ($result.Calls.Count -ne 1) { "it went on after that: $($result.Calls -join '; ')" }
    )

    # The run cannot be read, as with the short run number in place of the run id.
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -first @(, @("api repos/$repoName/actions/runs/$testRunId", 'text', '', 1)))
    Complete-Case 'owner run refuses: a run that gh cannot read' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains("gh api repos/$repoName/actions/runs/$testRunId failed")) { "it does not say so: $($result.Plain)" }
        if ($result.Calls.Count -ne 2) { "it went on after that: $($result.Calls -join '; ')" }
    )

    # The run did not take the installer, and its draft cannot be deleted: the owner is told to do it.
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" $firstGate @(, @((ConvertTo-Jobs $refused), 0, '')) `
        -first @(, @("api -X DELETE repos/$repoName/releases/9", 'text', '', 1)))
    Complete-Case 'owner run refuses: the run did not take the installer, and the draft must go by hand' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('Delete its draft signed-installer-run-4242 on the Releases page.')) { "it does not say so: $($result.Plain)" }
    )

    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -first @(, @('api -i user', 'text', '', 1)))
    Complete-Case 'owner run refuses: gh cannot say who you are' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('gh api user failed')) { "it does not say so: $($result.Plain)" }
        if ($result.Calls.Count -ne 1) { "it went on after that: $($result.Calls -join '; ')" }
    )

    $result = Invoke-Owner (Get-RunRules "$workFolder\installer") 'No such issuer'
    Complete-Case 'owner run refuses: no valid Certum certificate after the login' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('offers no valid Certum code signing certificate')) { "it does not say so: $($result.Plain)" }
        if (@(Get-DraftCalls $result).Count -gt 0) { 'it made or filled a draft' }
    )

    # The owner starts SimplySign Desktop during the run, and the build fails: an app folder with no other files.
    $exeOnly = Join-Path $work 'app-exe-only'
    New-Item -ItemType Directory -Path $exeOnly | Out-Null
    Copy-Item (Join-Path $appFolders.good 'LotroPoPolsku.exe') $exeOnly
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -appFolder $exeOnly -startDuringRun $clientPath)
    $clientsLeft = @(Get-StandInClients).Count
    Stop-SigningClient
    Complete-Case 'owner run refuses: a failed build, and SimplySign Desktop is closed all the same' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('ISCC failed')) { "it does not say so: $($result.Plain)" }
        if ($clientsLeft -gt 0) { 'SimplySign Desktop still runs' }
        if (@(Get-DraftCalls $result).Count -gt 0) { 'it made or filled a draft' }
    )

    $null = Start-Process -FilePath $clientPath -PassThru
    Start-Sleep -Seconds 1
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer")
    Stop-SigningClient
    Complete-Case 'owner run refuses first of all: SimplySign Desktop already runs' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('already runs')) { "it does not say so: $($result.Plain)" }
        if ($result.Calls.Count -gt 0) { "it called gh: $($result.Calls -join '; ')" }
    )

    $rules = Get-RunRules "$workFolder\installer"
    $rules[1] = @("api repos/$repoName/actions/runs/$testRunId", 'text', (ConvertTo-Line (New-Run @{ head_sha = $cloneCommit; status = 'in_progress' })), 0)
    $result = Invoke-Owner $rules
    Complete-Case 'owner run refuses a run that does not wait, before it downloads anything' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('not waiting for an approval')) { "it does not say so: $($result.Plain)" }
        if (@($result.Calls | Where-Object { $_.StartsWith('run download') -or $_.Contains('/jobs') }).Count -gt 0) { "it went on: $($result.Calls -join '; ')" }
    )

    # A renewal: a second valid certificate of the same issuer. The run must not guess which one the pin names.
    $renewedSigner = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Certum run signer renewed' -CertStoreLocation $store -NotAfter (Get-Date).AddDays(55)
    $certificates += $renewedSigner
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer")
    Complete-Case 'owner run refuses: two valid certificates and no choice between them' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('offers 2 valid Certum code signing certificates')) { "it does not say so: $($result.Plain)" }
        if (@(Get-DraftCalls $result).Count -gt 0) { 'it made or filled a draft' }
    )
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer") -extra @('-Thumbprint', $runSigner.Thumbprint)
    Complete-Case 'owner run: signs with the certificate the owner names while two are valid' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if (-not $result.Plain.Contains("thumbprint $($runSigner.Thumbprint)")) { 'it signed with another certificate' }
        if (-not $result.Plain.Contains('MATCH:')) { 'it did not end with MATCH' }
    )
    Remove-Item -Path "$store\$($renewedSigner.Thumbprint)" -DeleteKey

    # The runner check, in the run (#1709): before anything is downloaded or signed, and again before MATCH.
    $selfHostedGate = @((New-JobRecord 'Build the app' 1 17 1 'Default' 10 -runnerName 'build-box'), (New-Job 'Take the installer the owner signed' 'waiting'))
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -first @(, @($jobsCall, 'text', (ConvertTo-Jobs $selfHostedGate), 0, 1)))
    Complete-Case 'owner run refuses: a build on a machine that is not GitHub''s, before it downloads or signs anything' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains("ran on the runner 'build-box' in the group 'Default'")) { "it does not say so: $($result.Plain)" }
        if (@($result.Calls | Where-Object { $_.StartsWith('run download') }).Count -gt 0) { 'it downloaded the app anyway' }
        if (@(Get-DraftCalls $result).Count -gt 0) { 'it made or filled a draft' }
    )

    $selfHostedTake = @((New-Job 'Build the app' 'completed' 'success'), (New-JobRecord 'Take the installer the owner signed' 1 17 1 'Default' 7 -runnerName 'build-box'))
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" $firstGate @(, @((ConvertTo-Jobs $selfHostedTake), 0, '')))
    Complete-Case 'owner run refuses: a take job on a machine that is not GitHub''s, before MATCH' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains("The job 'Take the installer the owner signed' of attempt 1 ran on the runner 'build-box'")) { "it does not say so: $($result.Plain)" }
        if (@($result.Calls | Where-Object { $_.Contains('desktop-installer') }).Count -gt 0) { 'it downloaded the installer anyway' }
        if ($result.Plain.Contains('MATCH:')) { 'it said MATCH' }
    )

    # Should the read that sees the take job done list the install test with its runner and no runner group yet
    # (not seen on real runs), the check before MATCH must not refuse a good release for it.
    $takenWithInstallTest = @((New-Job 'Build the app' 'completed' 'success'), (New-Job 'Take the installer the owner signed' 'completed' 'success'),
        (New-JobRecord 'Check the signatures, install and uninstall' 1 1000016050 $null 'GitHub Actions' 0 'in_progress' ''))
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" $firstGate @(, @((ConvertTo-Jobs $takenWithInstallTest), 0, '')))
    Complete-Case 'owner run: the install test has a runner and no group yet when the take job is done, and it says MATCH' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if (-not $result.Plain.Contains("MATCH: run $testRunId took exactly the installer signed here")) { "it does not say MATCH: $($result.Plain)" }
    )

    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -first @(
            @("api repos/$repoName/actions/runs/$testRunId", 'text', $runJson, 0, 1),
            @("api repos/$repoName/actions/runs/$testRunId", 'text', (ConvertTo-Line (New-Run @{ head_sha = $cloneCommit; status = 'in_progress'; run_attempt = 2 })), 0)))
    Complete-Case 'owner run refuses: a re-run that started before MATCH' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains("Run $testRunId is attempt 2. A re-run is never signed")) { "it does not say so: $($result.Plain)" }
        if (@($result.Calls | Where-Object { $_.Contains('desktop-installer') }).Count -gt 0) { 'it downloaded the installer anyway' }
        if ($result.Plain.Contains('MATCH:')) { 'it said MATCH' }
    )

    # The read of the run before MATCH fails once: the script asks again, as the waiting loop does.
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" -first @(
            @("api repos/$repoName/actions/runs/$testRunId", 'text', $runJson, 0, 1),
            @("api repos/$repoName/actions/runs/$testRunId", 'text', '', 1, 1)))
    Complete-Case 'owner run: the read of the run before MATCH fails once, and it asks again' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if (-not $result.Plain.Contains("MATCH: run $testRunId took exactly the installer signed here")) { "it does not say MATCH: $($result.Plain)" }
        if (@($result.Calls | Where-Object { $_ -ceq "api repos/$repoName/actions/runs/$testRunId" }).Count -lt 3) { 'it did not read the run again' }
    )

    # Someone cancelled the run and re-ran it while the script signed: the gate before the upload reads only the
    # first attempt's records, so the re-run's waiting take job does not count.
    $rerunBeforeUpload = @((New-Job 'Build the app' 'completed' 'success'), (New-Job 'Take the installer the owner signed' 'completed' 'cancelled'), (New-Job 'Take the installer the owner signed' 'waiting' '' 2))
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" $rerunBeforeUpload)
    Complete-Case 'owner run refuses: a run cancelled and re-run while it signed, before the upload' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('does not wait for its approval')) { "it does not say so: $($result.Plain)" }
        if (@(Get-DraftCalls $result).Count -gt 0) { 'it made or filled a draft' }
    )

    # An answer about the jobs with no list of them, while the script waits: it asks again.
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" $firstGate @(@('{"total_count":0}', 0, 1), @((ConvertTo-Jobs $taken), 0, '')))
    Complete-Case 'owner run: an answer with no list of jobs while it waits, and it asks again' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if (-not $result.Plain.Contains('Asking again')) { 'it did not ask again' }
        if (-not $result.Plain.Contains("MATCH: run $testRunId took exactly the installer signed here")) { "it does not say MATCH: $($result.Plain)" }
    )

    # The run failed at the take job and someone re-ran it: the waiting loop reads the first attempt's record.
    $rerunWaiting = @((New-Job 'Take the installer the owner signed' 'waiting' '' 2), (New-Job 'Build the app' 'completed' 'success'), (New-Job 'Take the installer the owner signed' 'completed' 'failure'))
    $result = Invoke-Owner (Get-RunRules "$workFolder\installer" $firstGate @(, @((ConvertTo-Jobs $rerunWaiting), 0, '')) `
        -first @(, @("api -X DELETE repos/$repoName/releases/9", 'text', '', 0)))
    Complete-Case 'owner run refuses: the first attempt''s take job failed, whatever a re-run lists first' @(
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains('ended with failure: the run did not take the installer. Its draft signed-installer-run-4242 is deleted.')) { "it does not say so: $($result.Plain)" }
        if (@($result.Calls | Where-Object { $_.Contains('desktop-installer') }).Count -gt 0) { 'it downloaded an installer anyway' }
    )

    # The run id is the script's one input: anything else ends with the usage line before any gh call.
    $usageCases = @(
        @('no run id', @(), 'Usage: pwsh scripts/sign-desktop-installer.ps1 <run id>'),
        @('a run id that is not a number', @('49197690784x'), 'Usage: pwsh scripts/sign-desktop-installer.ps1 <run id>'),
        @('a second word, which must not become one of the self-test''s parameters', @($testRunId, 'extra'), 'A positional parameter cannot be found')
    )
    foreach ($case in $usageCases) {
        $name, $arguments, $expected = $case
        Set-GhRules @()
        $output = (& pwsh -NoProfile -File $cloneScript @arguments -Gh $standIn 2>&1 | ForEach-Object { "$_" }) -join "`n"
        $exitCode = $LASTEXITCODE
        Complete-Case "owner run refuses: $name" @(
            if ($exitCode -eq 0) { 'it exited with 0' }
            if (-not (ConvertTo-Plain $output).Contains($expected)) { "the output does not say '$expected': $(ConvertTo-Plain $output)" }
            if (@(Get-GhCalls).Count -gt 0) { "it called gh: $(@(Get-GhCalls) -join '; ')" }
        )
    }

    # The owner's script finds the jobs by the names the workflow gives them.
    $workflow = Get-Content -Raw -LiteralPath (Join-Path $repoRoot '.github\workflows\desktop-release.yml')
    $jobNames = @{}
    foreach ($match in [regex]::Matches($workflow, '(?m)^  ([a-z-]+):\r?\n    name: (.+?)\r?$')) { $jobNames[$match.Groups[1].Value] = $match.Groups[2].Value }
    Complete-Case 'owner: the job names match the workflow' @(
        foreach ($pair in @(@('build', $BuildJob), @('signed-installer', $TakeJob), @('install-test', $LaterJobs[0]), @('release', $LaterJobs[1]))) {
            if ($jobNames[$pair[0]] -cne $pair[1]) { "the workflow names job $($pair[0]) '$($jobNames[$pair[0]])', the script '$($pair[1])'" }
        }
    )
    # Ties kept by hand otherwise: the run title the owner's script reads, the result checks that alone stop a
    # release after a failed job (the if: lines start with !cancelled()), and a take step with no test-only switch.
    Complete-Case 'the workflow keeps the title, the result checks and the plain take step the scripts rely on' @(
        if (-not $workflow.Contains("format('Desktop release {0}', inputs.version)")) { 'the run title is no longer "Desktop release X.Y.Z"' }
        if (-not $workflow.Contains("(needs.sign.result == 'success' || needs.signed-installer.result == 'success')")) { 'install-test no longer needs one of the two installer jobs to succeed' }
        if (-not $workflow.Contains("needs.signed-installer.result == 'success' && needs.install-test.result == 'success'")) { 'release no longer needs the take job and the install test to succeed' }
        if ($workflow -cnotmatch '(?m)^        run: \./scripts/ci/desktop-release-take-signed\.ps1 -OutputDir "\$env:RUNNER_TEMP\\installer"\r?$') { 'the take step is not the plain call with only -OutputDir' }
    )

    # Every case above passes its own signature settings, so the defaults the real runs use are checked here.
    $defaultProblems = foreach ($script in @('sign-desktop-installer.ps1', 'ci\desktop-release-take-signed.ps1')) {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot "..\$script"), [ref] $null, [ref] $null)
        foreach ($pair in @(@('ExpectedStatus', 'Valid'), @('IssuerPattern', 'Certum'))) {
            $parameter = $ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq $pair[0] }
            if ("$($parameter.DefaultValue.Value)" -cne $pair[1]) { "$script sets -$($pair[0]) to '$($parameter.DefaultValue)', not '$($pair[1])'" }
        }
    }
    Complete-Case 'both scripts check for a Valid Certum signature when no test says otherwise' @($defaultProblems)

    $approving = @(Get-ChildItem -Path (Join-Path $PSScriptRoot '..') -Recurse -Include 'sign-desktop-installer.ps1', 'desktop-release-*.ps1' |
        Where-Object { $_.FullName -notlike '*\tests\*' -and (Get-Content -Raw -LiteralPath $_.FullName).Contains('pending_deployments') })
    Complete-Case 'no script asks GitHub about approving a deployment' @(if ($approving.Count -gt 0) { "these do: $($approving.Name -join ', ')" })
}
finally {
    Get-Process -Name 'SimplySignDesktop' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $clientPath } | Stop-Process -Force
    # Windows also copies a signing chain's certificates into the store of intermediate authorities.
    foreach ($certificate in $certificates) {
        Remove-Item -Path "$store\$($certificate.Thumbprint)" -DeleteKey -ErrorAction SilentlyContinue
        Remove-Item -Path "Cert:\CurrentUser\CA\$($certificate.Thumbprint)" -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failed -gt 0) { throw "$failed case(s) failed." }
Write-Host 'All cases passed.'
# GitHub ends a pwsh step with the exit code of its last program, and the last one here refused on purpose.
exit 0
