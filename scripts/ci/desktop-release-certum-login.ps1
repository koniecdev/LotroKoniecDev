# Logs SimplySign Desktop in to the maintainer's Certum account with no person present, so that
# signtool finds the code signing certificate (ADR-0082). The key itself stays at Certum. This is the
# only step of a release that sees the login.
#
# Env:     CERTUM_EMAIL        the SimplySign account
#          CERTUM_OTPAUTH_URI  the whole otpauth:// line of the SimplySign QR code
#          SIMPLYSIGN_CLIENT   the client's path, from desktop-release-certum-install.ps1
#          GITHUB_ENV
# Output:  SIGNING_THUMBPRINT in GITHUB_ENV. A thumbprint is public: every signed file carries it.
# Exit:    0 = logged in and the certificate is there, 1 = anything else.
#
# Nothing here prints the account, the seed or a code. The client's own log in Documents\SimplySignLog
# names the account, so never print or upload it.
#
# Self-test: scripts/tests/desktop-release-certum.tests.ps1. CI-only and Windows-only, so it has
# no .sh twin.
param(
    # How long one login may take. Only the self-test passes another number.
    [int] $WaitSeconds = 90
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function ConvertFrom-Base32([string] $text) {
    $alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'
    $bytes = [System.Collections.Generic.List[byte]]::new()
    $buffer = 0
    $bits = 0
    foreach ($character in $text.TrimEnd('=').ToUpperInvariant().ToCharArray()) {
        $value = $alphabet.IndexOf($character)
        if ($value -lt 0) { throw 'The secret= part of CERTUM_OTPAUTH_URI is not Base32.' }
        $buffer = (($buffer -shl 5) -bor $value) -band 0xFFF
        $bits += 5
        if ($bits -ge 8) {
            $bits -= 8
            $bytes.Add(($buffer -shr $bits) -band 0xFF)
        }
    }
    return , $bytes.ToArray()
}

# TOTP (RFC 6238). $counter is the number of whole periods since 1970.
function Get-OneTimeCode([byte[]] $seed, [long] $counter, [string] $algorithm, [int] $digits) {
    $message = [BitConverter]::GetBytes($counter)
    [Array]::Reverse($message)
    $hash = switch ($algorithm) {
        'SHA1' { [System.Security.Cryptography.HMACSHA1]::HashData($seed, $message) }
        'SHA256' { [System.Security.Cryptography.HMACSHA256]::HashData($seed, $message) }
        'SHA512' { [System.Security.Cryptography.HMACSHA512]::HashData($seed, $message) }
    }
    $offset = $hash[-1] -band 0x0F
    $number = ([int] ($hash[$offset] -band 0x7F) -shl 24) -bor ([int] $hash[$offset + 1] -shl 16) -bor
        ([int] $hash[$offset + 2] -shl 8) -bor [int] $hash[$offset + 3]
    return ($number % [long] [Math]::Pow(10, $digits)).ToString().PadLeft($digits, '0')
}

# A wrong generator would look exactly like a refused login, so these vectors of RFC 6238, Appendix B
# run before every login.
function Assert-CodeGenerator {
    $digitsInBase32 = 'GEZDGNBVGY3TQOJQ'
    $vectors = @(
        @('SHA1', ($digitsInBase32 * 2), 1111111109, '07081804'),
        @('SHA256', ($digitsInBase32 * 3 + 'GEZA'), 1111111109, '68084774'),
        @('SHA256', ($digitsInBase32 * 3 + 'GEZA'), 20000000000, '77737706'),
        @('SHA512', ($digitsInBase32 * 6 + 'GEZDGNA'), 1111111109, '25091201')
    )
    foreach ($vector in $vectors) {
        $algorithm, $seed, $seconds, $expected = $vector
        $code = Get-OneTimeCode (ConvertFrom-Base32 $seed) ([Math]::Floor($seconds / 30)) $algorithm 8
        if ($code -ne $expected) { throw "The one-time code generator fails RFC 6238: $algorithm at $seconds gives $code, not $expected." }
    }
    Write-Host 'The one-time code generator passes the RFC 6238 vectors.'
}

# Every message here is fixed text: the line holds the seed, and its label can hold the account.
function Read-OtpAuthLine([string] $line) {
    $uri = $null
    if (-not [Uri]::TryCreate($line, [UriKind]::Absolute, [ref] $uri) -or $uri.Scheme -ne 'otpauth' -or $uri.Host -ne 'totp') {
        throw 'CERTUM_OTPAUTH_URI is not an otpauth://totp/ line. Store the whole text of the QR code.'
    }
    $query = [System.Web.HttpUtility]::ParseQueryString($uri.Query)
    if (-not $query['secret']) { throw 'CERTUM_OTPAUTH_URI has no secret= part. Store the whole text of the QR code.' }
    # The usual default is SHA-1 and Certum uses SHA-256, so a guess could only end as a refused login.
    if (-not $query['algorithm']) { throw 'CERTUM_OTPAUTH_URI has no algorithm= part, so it is not the whole text of the QR code.' }
    $algorithm = $query['algorithm'].ToUpperInvariant()
    if ($algorithm -notin 'SHA1', 'SHA256', 'SHA512') { throw 'CERTUM_OTPAUTH_URI names an algorithm this script does not know.' }
    $digits = if ($query['digits']) { $query['digits'] } else { '6' }
    $period = if ($query['period']) { $query['period'] } else { '30' }
    # The login below waits for a period with 20 seconds left, so a shorter one would never come.
    if ($digits -notmatch '^[6-8]$' -or $period -notmatch '^(30|60)$') { throw 'CERTUM_OTPAUTH_URI has a digits= or period= part this script does not know.' }
    return @{ Secret = $query['secret']; Algorithm = $algorithm; Digits = [int] $digits; Period = [int] $period }
}

# Read from the certificate itself: PowerShell's own EnhancedKeyUsageList was empty for every certificate
# on GitHub's runner, in a process that had not used the Cert: drive yet.
function Test-CodeSigningUse([System.Security.Cryptography.X509Certificates.X509Certificate2] $certificate) {
    foreach ($extension in $certificate.Extensions) {
        if ($extension -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] -and
            @($extension.EnhancedKeyUsages | ForEach-Object { $_.Value }) -contains '1.3.6.1.5.5.7.3.3') {
            return $true
        }
    }
    return $false
}

# Not the Cert: drive, which can go on showing what it read first.
function Find-SigningCertificate {
    $store = [System.Security.Cryptography.X509Certificates.X509Store]::new('My', 'CurrentUser')
    $store.Open('ReadOnly')
    try {
        $now = Get-Date
        return $store.Certificates |
            Where-Object {
                $_.HasPrivateKey -and $_.NotBefore -le $now -and $_.NotAfter -gt $now -and $_.Issuer -match 'Certum' -and
                (Test-CodeSigningUse $_)
            } |
            Sort-Object -Property NotAfter -Descending |
            Select-Object -First 1
    }
    finally { $store.Close() }
}

function Stop-Client {
    Get-Process -Name 'SimplySignDesktop' -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 2
}

Assert-CodeGenerator

# Read once and then gone from the environment, so no program this script starts inherits the login.
$account = "$env:CERTUM_EMAIL".Trim()
$line = "$env:CERTUM_OTPAUTH_URI".Trim()
Remove-Item -Path 'Env:CERTUM_EMAIL', 'Env:CERTUM_OTPAUTH_URI' -ErrorAction SilentlyContinue
if (-not $account -or -not $line) {
    throw 'CERTUM_EMAIL or CERTUM_OTPAUTH_URI is empty. Both are secrets of the desktop-release environment (runbook, "The signing login").'
}
# GitHub hides the two stored secrets by itself, but not a part of one, so the seed needs a mask of its
# own. The account and the line get one in the form this script uses.
Write-Host "::add-mask::$account"
Write-Host "::add-mask::$line"
# The client gets the account with no quotes around it.
if ($account -match '\s') { throw 'CERTUM_EMAIL has a space inside.' }
$login = Read-OtpAuthLine $line
Write-Host "::add-mask::$($login.Secret)"
$seed = ConvertFrom-Base32 $login.Secret

$certificate = $null
$lastCounter = -1
for ($attempt = 1; $attempt -le 3; $attempt++) {
    Stop-Client
    # Certum takes a code once, and checks it some seconds after it was made. So every attempt waits for
    # a new period with enough of it left.
    while ($true) {
        $seconds = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        $counter = [long] [Math]::Floor($seconds / $login.Period)
        $left = $login.Period - $seconds % $login.Period
        if ($counter -gt $lastCounter -and $left -ge 20) { break }
        Start-Sleep -Seconds ($left + 1)
    }
    $lastCounter = $counter
    $code = Get-OneTimeCode $seed $counter $login.Algorithm $login.Digits
    Write-Host "::add-mask::$code"

    Write-Host "Login attempt $attempt."
    # Certum does not document /autologin (ADR-0082). Both values show on the process's command line, on
    # a machine that only this job uses.
    $client = Start-Process -FilePath $env:SIMPLYSIGN_CLIENT -ArgumentList '/autologin', $account, $code -PassThru
    # Reading Handle right away keeps the exit code readable after the process ends.
    $null = $client.Handle
    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    while ($null -eq $certificate -and -not $client.HasExited -and (Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 2
        $certificate = Find-SigningCertificate
    }
    if ($null -ne $certificate) { break }
    if ($client.HasExited) {
        Write-Host "The client ended with $($client.ExitCode) and gave no certificate. Check the account and the QR code first."
    }
    else {
        Write-Host 'The client still runs but gave no certificate that is valid today. Check the certificate in the Certum panel first, then the account and the QR code.'
    }
}
if ($null -eq $certificate) { throw 'No login worked. The runbook says what to check ("The signing login").' }

"SIGNING_THUMBPRINT=$($certificate.Thumbprint)" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
Write-Host "Logged in. The certificate comes from $($certificate.Issuer) and ends on $($certificate.NotAfter.ToString('yyyy-MM-dd'))."
