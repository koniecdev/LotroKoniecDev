# Self-test of scripts/ci/desktop-release-certum-install.ps1 and desktop-release-certum-login.ps1 with
# made-up values. Stand-ins take the place of Certum's client and of the certificate, so it needs no
# account, calls nobody and installs nothing. It cannot prove that Certum accepts a login (ADR-0082).
#
# It runs in the sign job of desktop-release.yml on a pull request. It puts certificates into the user's
# store and ends every SimplySignDesktop process, so it refuses to run outside CI.
#
# Exit: 0 = every case passed, 1 = a case failed or the test could not run.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:CI -ne 'true') { throw 'Run this only on a CI machine: it changes the certificate store and ends SimplySign Desktop.' }

$scripts = Join-Path $PSScriptRoot '..\ci'
$work = New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP "certum-$([Guid]::NewGuid().ToString('N'))")
$account = 'made-up@example.invalid'
# The public example seed of the otpauth format.
$seed = 'JBSWY3DPEHPK3PXP'
$goodLine = "otpauth://totp/Made%20up:made-up%40example.invalid?secret=$seed&issuer=Made%20up&algorithm=SHA256&digits=6&period=30"
$failed = 0

# Runs one of the two scripts in a process of its own. Returns its exit code, its output and what it wrote
# for the next step.
function Invoke-Script([string] $name, [string[]] $arguments, [hashtable] $environment) {
    $envFile = Join-Path $work "env-$([Guid]::NewGuid().ToString('N')).txt"
    New-Item -ItemType File -Path $envFile | Out-Null
    $before = $env:GITHUB_ENV
    try {
        foreach ($variable in $environment.GetEnumerator()) { Set-Item -Path "Env:$($variable.Name)" -Value $variable.Value }
        $env:GITHUB_ENV = $envFile
        $output = (& pwsh -NoProfile -File (Join-Path $scripts $name) @arguments 2>&1 | ForEach-Object { "$_" }) -join "`n"
        $exitCode = $LASTEXITCODE
    }
    finally {
        $env:GITHUB_ENV = $before
        foreach ($variable in $environment.GetEnumerator()) { Remove-Item -Path "Env:$($variable.Name)" -ErrorAction SilentlyContinue }
    }
    # A long error message is wrapped and coloured, so the checks read it as one line of plain text.
    $plain = ($output -replace '\x1b\[[0-9;]*m', '') -replace '\s*\n\s*(\|\s*)?', ' '
    return @{ ExitCode = $exitCode; Output = $output; Plain = $plain; Env = "$(Get-Content -Path $envFile -Raw)".Trim() }
}

function Invoke-Login([string] $email, [string] $line, [string] $client, [string[]] $arguments = @()) {
    return Invoke-Script 'desktop-release-certum-login.ps1' $arguments @{ CERTUM_EMAIL = $email; CERTUM_OTPAUTH_URI = $line; SIMPLYSIGN_CLIENT = $client }
}

function Complete-Case([string] $name, [string[]] $problems) {
    if ($problems.Count -eq 0) {
        Write-Host "PASS  $name"
        return
    }
    $script:failed++
    Write-Host "FAIL  $name"
    $problems | ForEach-Object { Write-Host "      $_" }
}

# Both scripts stop here: the output says why, and the next step gets nothing.
function Get-RefusalProblems([hashtable] $result, [string] $expected) {
    if ($result.ExitCode -eq 0) { 'it exited with 0' }
    if (-not $result.Plain.Contains($expected)) { "the output does not say '$expected': $($result.Plain)" }
    if ($result.Env) { "it wrote something for the next step: $($result.Env)" }
}

# Nothing of the login may show, except in the lines that tell GitHub to hide it.
function Get-LeakProblems([string] $output, [string[]] $codes = @()) {
    $shown = ($output -split "`n" | Where-Object { -not $_.StartsWith('::add-mask::') }) -join "`n"
    # 'example.invalid' is part of every made-up account, and 'made1up' is the seed that is not Base32.
    foreach ($value in @('example.invalid', $seed, 'made1up') + $codes) {
        if ($shown.Contains($value, [StringComparison]::OrdinalIgnoreCase)) { "the output shows '$value'" }
    }
}

function Get-MissingMasks([string] $output, [string[]] $values) {
    $masked = $output -split "`n" | Where-Object { $_.StartsWith('::add-mask::') } | ForEach-Object { $_.Substring('::add-mask::'.Length).Trim() }
    foreach ($value in $values) {
        if ($masked -cnotcontains $value) { "GitHub is not told to hide '$value'" }
    }
}

# ---- A stand-in for the client: it keeps running, as after a login, and writes down what it was given. It
# has the client's process name, so the login script can end it.
$standIn = Join-Path $work 'SimplySignDesktop.exe'
$seen = Join-Path $work 'seen.txt'
$source = Join-Path $work 'stand-in.cs'
Set-Content -Path $source -Value @"
public static class StandIn
{
    public static void Main(string[] arguments)
    {
        bool hasLogin = System.Environment.GetEnvironmentVariable("CERTUM_EMAIL") != null
            || System.Environment.GetEnvironmentVariable("CERTUM_OTPAUTH_URI") != null;
        System.IO.File.WriteAllLines(@"$seen", new[] { string.Join(" ", arguments), "login in the environment: " + hasLogin });
        System.Threading.Thread.Sleep(300000);
    }
}
"@
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo "/out:$standIn" $source
if ($LASTEXITCODE -ne 0) { throw 'The stand-in client did not compile.' }

# ---- desktop-release-certum-install.ps1: what it refuses to run.
$install = 'desktop-release-certum-install.ps1'
$pwsh = (Get-Process -Id $PID).Path
$packages = @(
    @('a package with another SHA-256', $pwsh, $null, 'The SimplySign Desktop package has the SHA-256'),
    @('a package with no signature', $standIn, (Get-FileHash $standIn).Hash, 'is NotSigned, not Valid'),
    @('a package another company signed', $pwsh, (Get-FileHash $pwsh).Hash, 'is signed by someone else')
)
foreach ($case in $packages) {
    $name, $file, $sha256, $expected = $case
    $arguments = @('-Package', $file)
    if ($sha256) { $arguments += '-Sha256', $sha256 }
    Complete-Case "not installed: $name" @(Get-RefusalProblems (Invoke-Script $install $arguments @{}) $expected)
}

# ---- desktop-release-certum-login.ps1: secrets it refuses before it starts the client.
$noClient = Join-Path $work 'no-such-client.exe'
$refusals = @(
    @('no account', '', $goodLine, 'is empty'),
    @('no otpauth line', $account, ' ', 'is empty'),
    @('an account with a space inside', 'made-up @example.invalid', $goodLine, 'has a space inside'),
    @('only the seed', $account, $seed, 'is not an otpauth://totp/ line'),
    @('a line of another kind', $account, $goodLine.Replace('totp/', 'hotp/'), 'is not an otpauth://totp/ line'),
    @('no seed', $account, 'otpauth://totp/x?algorithm=SHA256', 'has no secret= part'),
    @('no algorithm', $account, "otpauth://totp/x?secret=$seed", 'has no algorithm= part'),
    @('an unknown algorithm', $account, "otpauth://totp/x?secret=$seed&algorithm=MD5", 'names an algorithm'),
    @('too many digits', $account, "otpauth://totp/x?secret=$seed&algorithm=SHA256&digits=12", 'digits= or period= part'),
    @('a period too short to wait for', $account, "otpauth://totp/x?secret=$seed&algorithm=SHA256&period=10", 'digits= or period= part'),
    @('a seed that is not Base32', $account, 'otpauth://totp/x?secret=made1up&algorithm=SHA256', 'is not Base32')
)
foreach ($refusal in $refusals) {
    $name, $email, $line, $expected = $refusal
    $result = Invoke-Login $email $line $noClient
    Complete-Case "refused: $name" @(
        Get-RefusalProblems $result $expected
        Get-LeakProblems $result.Output
    )
}

# ---- whoami knows no /autologin and ends at once, as the client does after a refused login.
$result = Invoke-Login $account $goodLine (Join-Path $env:WINDIR 'System32\whoami.exe')
$codes = @([regex]::Matches($result.Output, '(?m)^::add-mask::([0-9]{6})\s*$') | ForEach-Object { $_.Groups[1].Value })
Complete-Case 'a client that ends: three attempts, each with a code of its own, then red' @(
    Get-RefusalProblems $result 'No login worked'
    if (-not $result.Plain.Contains('Login attempt 3.') -or $result.Plain.Contains('Login attempt 4.')) { 'it did not try exactly three times' }
    if (-not $result.Plain.Contains('The client ended with')) { 'it did not say that the client ended' }
    if (@($codes | Select-Object -Unique).Count -ne 3) { "GitHub is told to hide $($codes.Count) codes, not three different ones" }
    Get-LeakProblems $result.Output $codes
)

$store = 'Cert:\CurrentUser\My'
$authority = New-SelfSignedCertificate -Type Custom -Subject 'CN=Certum stand-in' -KeyUsage CertSign -CertStoreLocation $store `
    -TextExtension '2.5.29.19={text}CA=true' -NotBefore (Get-Date).AddDays(-30) -NotAfter (Get-Date).AddDays(30)
$certificates = @($authority)
try {
    # ---- The client runs, but the only Certum certificate ended yesterday.
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=ended' -Signer $authority -CertStoreLocation $store `
        -NotBefore (Get-Date).AddDays(-10) -NotAfter (Get-Date).AddDays(-1)
    $result = Invoke-Login $account $goodLine $standIn @('-WaitSeconds', '4')
    Complete-Case 'a client that runs on with no valid certificate: three attempts, then red' @(
        Get-RefusalProblems $result 'No login worked'
        if (-not $result.Plain.Contains('Login attempt 3.') -or $result.Plain.Contains('Login attempt 4.')) { 'it did not try exactly three times' }
        if (-not $result.Plain.Contains('The client still runs but gave no certificate that is valid today')) { 'it did not say that the client still runs' }
        if (@(Get-Process -Name 'SimplySignDesktop' -ErrorAction SilentlyContinue).Count -gt 1) { 'it did not end the client before the next attempt' }
        Get-LeakProblems $result.Output
    )

    # ---- A login that works. The right certificate is the valid one of Certum's that ends last.
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=ends first' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(2)
    $wanted = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=ends last' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(5)
    $certificates += $wanted
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=not valid yet' -Signer $authority -CertStoreLocation $store -NotBefore (Get-Date).AddDays(1) -NotAfter (Get-Date).AddDays(9)
    $certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=another issuer' -CertStoreLocation $store -NotAfter (Get-Date).AddDays(20)
    $certificates += New-SelfSignedCertificate -Type SSLServerAuthentication -Subject 'CN=another use' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(20)
    # One that would win by its end date, but only its public part is in the store.
    $withKey = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=no private key' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(20)
    $certificates += $withKey
    $publicPart = [System.Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadCertificate($withKey.RawData)
    Remove-Item -Path "$store\$($withKey.Thumbprint)" -DeleteKey
    $userStore = [System.Security.Cryptography.X509Certificates.X509Store]::new('My', 'CurrentUser')
    $userStore.Open('ReadWrite')
    $userStore.Add($publicPart)
    $userStore.Close()
    Remove-Item -Path $seen -ErrorAction SilentlyContinue
    # Line ends around the secrets, as a paste or a pipe leaves them.
    $result = Invoke-Login "$account`r`n" "$goodLine`n" $standIn
    $given = if (Test-Path $seen) { @(Get-Content -Path $seen) } else { @('nothing', 'nothing') }
    $code = ($given[0] -split ' ')[-1]
    Complete-Case 'a good login: hands on the Certum certificate that ends last' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if ($result.Env -ne "SIGNING_THUMBPRINT=$($wanted.Thumbprint)") { "it handed on '$($result.Env)', not the certificate $($wanted.Thumbprint)" }
        if ($code -notmatch '^[0-9]{6}$' -or $given[0] -ne "/autologin $account $code") { "the client was given: $($given[0])" }
        if ($given[1] -ne 'login in the environment: False') { 'the client inherited the login' }
        Get-LeakProblems $result.Output @($code)
        Get-MissingMasks $result.Output @($account, $goodLine, $seed, $code)
    )
}
finally {
    Get-Process -Name 'SimplySignDesktop' -ErrorAction SilentlyContinue | Stop-Process -Force
    $certificates | ForEach-Object { Remove-Item -Path "$store\$($_.Thumbprint)" -ErrorAction SilentlyContinue }
}

if ($failed -gt 0) { throw "$failed case(s) failed." }
Write-Host 'All cases passed.'
