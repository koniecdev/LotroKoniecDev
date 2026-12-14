#Requires -Version 7.4
# Functions that scripts/ci/desktop-release-take-signed.ps1 and scripts/sign-desktop-installer.ps1 share
# (ADR-0082, amendment of 2026-12-14). Both dot-source this file. It runs nothing on its own.
#
# Windows-only, so it has no .sh twin. Its callers' self-test: scripts/tests/desktop-release-signing.tests.ps1.

# The draft release that carries the installer the owner signed to one release run. Its tag never starts
# with desktop-v: the hardware-key script and the clean-up script look a release up by its desktop-v tag,
# and gh finds a draft by its pending tag too.
function Get-TransportTag([string] $RunId) {
    if ($RunId -notmatch '^[1-9][0-9]*$') { throw "The run id '$RunId' is not a number." }
    return "signed-installer-run-$RunId"
}

# Every release of the repository, drafts included, which GitHub lists only to a token that may push.
function Get-AllReleases([string] $Repo, [string] $Gh) {
    $json = (& $Gh api --paginate --slurp "repos/$Repo/releases?per_page=100") -join "`n"
    if ($LASTEXITCODE -ne 0) { throw "Could not list the releases of $Repo." }
    # --slurp wraps the pages in one array: one level to take apart.
    return @(($json | ConvertFrom-Json) | ForEach-Object { $_ })
}

# Checks a file the way a player's Windows sees it, and returns the certificate that signed it. A
# Windows that never met the issuer may show an unknown publisher when the issuer's certificate is not
# inside the file (ADR-0082 §3).
function Assert-CodeSignature([string] $Path, [string] $ExpectedStatus, [string] $IssuerPattern) {
    $file = Split-Path -Path $Path -Leaf
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne $ExpectedStatus) { throw "The signature of $file is $($signature.Status), not ${ExpectedStatus}: $($signature.StatusMessage)" }
    if ($null -eq $signature.TimeStamperCertificate) { throw "The signature of $file has no timestamp, so it ends with its certificate." }
    $signer = $signature.SignerCertificate
    $embedded = [System.Security.Cryptography.X509Certificates.X509Certificate2Collection]::new()
    $embedded.Import($Path)
    if ($embedded.Subject -notcontains $signer.Issuer) { throw "The signature of $file does not hold the certificate of its issuer." }
    if ($signer.Issuer -notmatch $IssuerPattern) { throw "The signature of $file comes from $($signer.Issuer), not from Certum." }
    return $signer
}

# A thumbprint as people copy it: the Windows certificate window gives lower case with spaces, and often an
# invisible left-to-right mark in front.
function ConvertTo-Thumbprint([string] $Value) {
    return ($Value -replace "[\s$([char] 0x200E)$([char] 0x200F)]", '').ToUpperInvariant()
}

# The product version text that the build script writes into the installer. The run id ties the file to one
# run, and so to one commit. Inno Setup keeps only 50 characters of the text, so the commit is cut to 12.
function Get-BuildStamp([string] $Version, [string] $Commit, [string] $RunId) {
    if ($Commit -cnotmatch '^[0-9a-f]{40}$') { throw "'$Commit' is not a commit." }
    return "$Version+$($Commit.Substring(0, 12)).$RunId"
}

# Inno Setup pads the text with spaces to its 50 characters.
function Get-ProductVersionText([string] $Path) {
    return "$((Get-Item -LiteralPath $Path).VersionInfo.ProductVersion)".TrimEnd()
}
