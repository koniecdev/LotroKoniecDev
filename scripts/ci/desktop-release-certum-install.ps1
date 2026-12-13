# Installs Certum's own client, SimplySign Desktop, on the throwaway Windows runner that signs a
# desktop release (ADR-0082). It sees no secret: the login is desktop-release-certum-login.ps1.
#
# The client decides whether our name goes on a file, so it is checked twice before it runs: the
# SHA-256 of one pinned version, and the publisher that signed it. To move to a newer version, change
# both constants and compare the hash with a second source (winget: Certum.SmartSignSimplySignDesktop).
#
# Env:     RUNNER_TEMP, GITHUB_ENV
# Output:  SIMPLYSIGN_CLIENT (the client's path) in GITHUB_ENV.
# Exit:    0 = installed and set up, 1 = anything else.
#
# CI-only and Windows-only, so it has no .sh twin.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# The progress bar makes a 280 MB download many times slower.
$ProgressPreference = 'SilentlyContinue'

$version = '9.4.5.95'
$sha256 = '6309E8B46F1F4E786288E777AEF515A2C30D885165B71A21191E9941BADEBD6B'
$address = "https://files.certum.eu/software/SimplySignDesktop/Windows/$version/SimplySignDesktop-$version-64-bit-en.msi"
$package = Join-Path $env:RUNNER_TEMP "SimplySignDesktop-$version.msi"
$client = Join-Path $env:ProgramFiles 'Certum\SimplySign Desktop\SimplySignDesktop.exe'

Invoke-WebRequest -Uri $address -OutFile $package -MaximumRetryCount 3 -RetryIntervalSec 10
$actualSha256 = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
if ($actualSha256 -ne $sha256) { throw "The SimplySign Desktop package has the SHA-256 $actualSha256, not $sha256." }
$signature = Get-AuthenticodeSignature -LiteralPath $package
if ($signature.Status -ne 'Valid') { throw "The signature of the SimplySign Desktop package is $($signature.Status), not Valid." }
if ($signature.SignerCertificate.Subject -notmatch '(^|, )O=Asseco Data Systems S\.A\.(,|$)') {
    throw "The SimplySign Desktop package is signed by someone else: $($signature.SignerCertificate.Subject)."
}

$setup = Start-Process -FilePath 'msiexec.exe' -ArgumentList '/i', "`"$package`"", '/quiet', '/norestart' -Wait -PassThru
# 3010: installed, and Windows would like a restart. Signing works without one.
if ($setup.ExitCode -notin 0, 3010) { throw "The install of SimplySign Desktop ended with $($setup.ExitCode)." }
if (-not (Test-Path -LiteralPath $client)) { throw "SimplySign Desktop is not at $client after its install." }

# Nobody can answer a window on the runner, so the client must never open one: no login window at its
# start or when signtool asks for the key, and no PIN window after the login. A lost session then
# fails the signing instead of hanging the job.
$settings = 'HKCU:\Software\Certum\SimplySign'
if (-not (Test-Path -Path $settings)) { New-Item -Path $settings -Force | Out-Null }
New-ItemProperty -Path $settings -Name 'ShowLoginDialogOnStart' -Value 0 -PropertyType DWord -Force | Out-Null
New-ItemProperty -Path $settings -Name 'ShowLoginDialogOnAppRequest' -Value 0 -PropertyType DWord -Force | Out-Null
New-ItemProperty -Path $settings -Name 'RememberPINinCSP' -Value 1 -PropertyType DWord -Force | Out-Null
New-ItemProperty -Path $settings -Name 'Autostart' -Value 0 -PropertyType DWord -Force | Out-Null

"SIMPLYSIGN_CLIENT=$client" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
Write-Host "SimplySign Desktop $version is installed."
