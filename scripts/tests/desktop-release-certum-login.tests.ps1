# Self-test of scripts/ci/desktop-release-certum-login.ps1 with made-up values: stand-ins take the place
# of Certum's client and of the certificate, so it needs no account and calls nobody. It cannot prove
# that Certum accepts a login (ADR-0082).
#
# It runs in the sign job of desktop-release.yml on a pull request. It puts certificates into the user's
# store and ends every SimplySignDesktop process, so it refuses to run outside CI.
#
# Exit: 0 = every case passed, 1 = a case failed or the test could not run.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:CI -ne 'true') { throw 'Run this only on a CI machine: it changes the certificate store and ends SimplySign Desktop.' }

$script = Join-Path $PSScriptRoot '..\ci\desktop-release-certum-login.ps1'
$work = New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP "certum-login-$([Guid]::NewGuid().ToString('N'))")
$account = 'made-up@example.invalid'
# The public example seed of the otpauth format.
$seed = 'JBSWY3DPEHPK3PXP'
$goodLine = "otpauth://totp/Made%20up:made-up%40example.invalid?secret=$seed&issuer=Made%20up&algorithm=SHA256&digits=6&period=30"
$failed = 0

# Runs the script in a process of its own. Returns its exit code, its output and what it wrote for the
# next step.
function Invoke-Login([string] $email, [string] $line, [string] $client) {
    $envFile = Join-Path $work "env-$([Guid]::NewGuid().ToString('N')).txt"
    New-Item -ItemType File -Path $envFile | Out-Null
    $before = $env:GITHUB_ENV
    try {
        $env:CERTUM_EMAIL = $email
        $env:CERTUM_OTPAUTH_URI = $line
        $env:SIMPLYSIGN_CLIENT = $client
        $env:GITHUB_ENV = $envFile
        $output = (& pwsh -NoProfile -File $script 2>&1 | ForEach-Object { "$_" }) -join "`n"
        $exitCode = $LASTEXITCODE
    }
    finally {
        $env:GITHUB_ENV = $before
        Remove-Item -Path 'Env:CERTUM_EMAIL', 'Env:CERTUM_OTPAUTH_URI', 'Env:SIMPLYSIGN_CLIENT' -ErrorAction SilentlyContinue
    }
    # A long error message is wrapped and coloured, so the checks read it as one line of plain text.
    $plain = ($output -replace '\x1b\[[0-9;]*m', '') -replace '\s*\n\s*(\|\s*)?', ' '
    return @{ ExitCode = $exitCode; Output = $output; Plain = $plain; Env = (Get-Content -Path $envFile -Raw) }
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

# Nothing of the login may show, except in the line that tells GitHub to hide it.
function Get-LeakProblems([string] $output) {
    $shown = ($output -split "`n" | Where-Object { -not $_.StartsWith('::add-mask::') }) -join "`n"
    foreach ($value in $account, 'made-up%40example.invalid', $seed) {
        if ($shown.Contains($value, [StringComparison]::OrdinalIgnoreCase)) { "the output shows '$value'" }
    }
}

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
        if ($result.ExitCode -eq 0) { 'it exited with 0' }
        if (-not $result.Plain.Contains($expected)) { "the output does not say '$expected': $($result.Plain)" }
        if ($result.Env) { 'it wrote something for the next step' }
        Get-LeakProblems $result.Output
    )
}

# whoami knows no /autologin and ends at once, as the client does after a refused login.
$result = Invoke-Login $account $goodLine (Join-Path $env:WINDIR 'System32\whoami.exe')
Complete-Case 'a refused login: three attempts, then red' @(
    if ($result.ExitCode -eq 0) { 'it exited with 0' }
    if (-not $result.Plain.Contains('Login attempt 3.')) { 'it did not try three times' }
    if ($result.Plain.Contains('Login attempt 4.')) { 'it tried a fourth time' }
    if (-not $result.Plain.Contains('usually a refused account or code')) { 'it did not say that the client ended' }
    if (-not $result.Plain.Contains('No login worked')) { "it did not say that no login worked: $($result.Plain)" }
    if ($result.Env) { 'it wrote something for the next step' }
    Get-LeakProblems $result.Output
)

# A client that keeps running, as after a good login, and writes down what it was given.
$standIn = Join-Path $work 'stand-in.exe'
$seen = Join-Path $work 'seen.txt'
$source = Join-Path $work 'stand-in.cs'
Set-Content -Path $source -Value @"
public static class StandIn
{
    public static void Main(string[] arguments)
    {
        bool hasLogin = System.Environment.GetEnvironmentVariable("CERTUM_EMAIL") != null
            || System.Environment.GetEnvironmentVariable("CERTUM_OTPAUTH_URI") != null;
        string code = arguments.Length == 3 ? System.Text.RegularExpressions.Regex.Replace(arguments[2], "[0-9]", "9") : "";
        System.IO.File.WriteAllText(@"$seen", arguments[0] + " " + arguments[1] + " " + code + " login in the environment: " + hasLogin);
        System.Threading.Thread.Sleep(15000);
    }
}
"@
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo "/out:$standIn" $source
if ($LASTEXITCODE -ne 0) { throw 'The stand-in client did not compile.' }

$store = 'Cert:\CurrentUser\My'
$authority = New-SelfSignedCertificate -Type Custom -Subject 'CN=Certum stand-in' -KeyUsage CertSign -CertStoreLocation $store -TextExtension '2.5.29.19={text}CA=true' -NotAfter (Get-Date).AddDays(30)
$certificates = @($authority)
$certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=ends first' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(2)
$wanted = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=ends last' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(5)
$certificates += $wanted
$certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=not valid yet' -Signer $authority -CertStoreLocation $store -NotBefore (Get-Date).AddDays(1) -NotAfter (Get-Date).AddDays(9)
$certificates += New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=another issuer' -CertStoreLocation $store -NotAfter (Get-Date).AddDays(20)
$certificates += New-SelfSignedCertificate -Type SSLServerAuthentication -Subject 'CN=another use' -Signer $authority -CertStoreLocation $store -NotAfter (Get-Date).AddDays(20)
try {
    # Line ends around the secrets, as a paste or a pipe leaves them.
    $result = Invoke-Login "$account`r`n" "$goodLine`n" $standIn
    $given = if (Test-Path $seen) { Get-Content -Path $seen -Raw } else { 'nothing' }
    Complete-Case 'a good login: hands on the Certum certificate that ends last' @(
        if ($result.ExitCode -ne 0) { "it exited with $($result.ExitCode): $($result.Plain)" }
        if ("$($result.Env)".Trim() -ne "SIGNING_THUMBPRINT=$($wanted.Thumbprint)") { "it handed on '$("$($result.Env)".Trim())', not the certificate $($wanted.Thumbprint)" }
        if ($given -ne "/autologin $account 999999 login in the environment: False") { "the client was given: $given" }
        Get-LeakProblems $result.Output
    )
}
finally {
    $certificates | ForEach-Object { Remove-Item -Path "$store\$($_.Thumbprint)" -ErrorAction SilentlyContinue }
    Get-Process -Name 'stand-in' -ErrorAction SilentlyContinue | Stop-Process -Force
}

if ($failed -gt 0) { throw "$failed case(s) failed." }
Write-Host 'All cases passed.'
