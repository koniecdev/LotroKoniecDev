#Requires -Version 7.4
# Builds the desktop app's installer with Inno Setup and signs the exe, the uninstaller and the
# installer with one certificate (ADR-0082). The pull request leg of desktop-release.yml runs it with a
# throwaway certificate, and the owner's scripts/sign-desktop-installer.ps1 with his Certum certificate.
#
# In:      -PublishDir  the app as dotnet publish made it (the exe is signed there, in place)
#          -Version     X.Y.Z
#          -Stamp       the installer's product version text from Get-BuildStamp (desktop-release-shared.ps1),
#                       which the release workflow checks so a file signed for one run cannot pass in another
#          -Thumbprint  the certificate in Cert:\CurrentUser\My to sign with
#          -OutputDir, -RepoRoot
# Output:  <OutputDir>\LotroPoPolsku-Setup-<Version>.exe and its .sha256.
# Exit:    0 = built and signed, 1 = anything else.
#
# Windows-only, so it has no .sh twin. Its callers' self-test: scripts/tests/desktop-release-signing.tests.ps1.
param(
    [Parameter(Mandatory)] [string] $PublishDir,
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Stamp,
    [Parameter(Mandatory)] [string] $Thumbprint,
    [Parameter(Mandatory)] [string] $OutputDir,
    [Parameter(Mandatory)] [string] $RepoRoot
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') { throw "The version '$Version' is not X.Y.Z." }
if ($Stamp -cnotmatch "^$([regex]::Escape($Version))\+[0-9a-f]{12}\.[1-9][0-9]*$") { throw "The stamp '$Stamp' is not $Version+<12 digits of the commit>.<run id>." }
# Inno Setup cuts a longer product version text, and the cut one would match no run.
if ($Stamp.Length -gt 50) { throw "The stamp '$Stamp' is longer than the 50 characters Inno Setup keeps." }
if ($Thumbprint -cnotmatch '^[0-9A-F]{40}$') { throw 'No certificate to sign with.' }

# Inno Setup 6 by its real path: on the runner the ISCC on PATH is a Chocolatey shim. Each major installs
# into its own folder, so a missing 'Inno Setup 6' folder stops the build before a new major changes the
# compiler under us. An install for one user only lands elsewhere, and this stops there too. ISCC.exe
# carries no version number of its own, so the version is printed from the compiler DLL.
$iscc = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
if (-not (Test-Path -LiteralPath $iscc)) { throw "Inno Setup 6 is not at $iscc. Install it for all users." }
$compiler = Join-Path (Split-Path $iscc) 'ISCmplr.dll'
if (Test-Path -LiteralPath $compiler) { Write-Host "Inno Setup compiler $((Get-Item -LiteralPath $compiler).VersionInfo.FileVersion)" }

$signTool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\signtool.exe" -ErrorAction SilentlyContinue |
    Sort-Object { [version] $_.Directory.Parent.Name } | Select-Object -Last 1
if (-not $signTool) { throw 'No signtool.exe: install the Signing Tools of the Windows SDK.' }
Write-Host "signtool $($signTool.Directory.Parent.Name)"

# Inno Setup turns $q into a quote and $f into the file to sign, so PowerShell must not expand them:
# single quotes. No /Q, so a failed signing shows signtool's own message.
$signCommand = '$q{0}$q sign /sha1 {1} /fd sha256 /td sha256 /tr http://time.certum.pl /d $qLOTRO po Polsku$q $f' -f `
    $signTool.FullName, $Thumbprint
& $iscc "/Scertum=$signCommand" `
    /DSignToolName=certum `
    "/DAppVersion=$Version" `
    "/DBuildStamp=$Stamp" `
    "/DPublishDir=$PublishDir" `
    "/DRepoRoot=$RepoRoot" `
    "/O$OutputDir" `
    (Join-Path $RepoRoot 'installer\LotroPoPolsku.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with $LASTEXITCODE." }

$name = "LotroPoPolsku-Setup-$Version.exe"
$installer = Join-Path $OutputDir $name
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $installer).Hash.ToLowerInvariant()
# sha256sum format, ASCII, LF, no byte order mark (spec 0016).
[System.IO.File]::WriteAllText("$installer.sha256", "$hash  $name`n", [System.Text.Encoding]::ASCII)
Write-Host "SHA-256 $hash"
