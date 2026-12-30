<#
.SYNOPSIS
    Builds the Reminders for Windows .exe installer with Inno Setup.

.DESCRIPTION
    Produces dist-installer\Reminders-for-Windows-<arch>-Setup.exe from the
    portable publish output. Unlike the MSIX, an unsigned .exe installer is
    installable: SmartScreen warns and the user can proceed. An unsigned MSIX
    is refused outright, with the Install button disabled.

    Signing is optional and off by default. Pass -CertificateThumbprint to sign
    with a certificate from the current user's store. No certificate is
    generated or committed by this repository.

    Setup includes Microsoft's Evergreen WebView2 Bootstrapper. To build
    offline, pass -WebView2Bootstrapper with a previously downloaded copy.

.EXAMPLE
    .\scripts\build-installer.ps1
    Builds the app and then the x64 installer.

.EXAMPLE
    .\scripts\build-installer.ps1 -SkipBuild -CertificateThumbprint ABC123...
    Packages the existing publish output and signs the installer.
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')]
    [string]$Architecture = 'x64',
    [string]$CertificateThumbprint,
    [string]$WebView2Bootstrapper,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$portableOutput = if ($Architecture -eq 'ARM64') { Join-Path $repository 'dist-windows-arm64' } else { Join-Path $repository 'dist-windows' }
$installerOutput = Join-Path $repository 'dist-installer'
$project = Join-Path $repository 'src\Reminders.WinUI\Reminders.WinUI.csproj'
$script = Join-Path $PSScriptRoot 'installer\reminders.iss'
$icon = Join-Path $repository 'src\Reminders.WinUI\Assets\icon-v2.ico'

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'build-windows.ps1') -Architecture $Architecture
    if ($LASTEXITCODE -ne 0) { throw "The $Architecture production build failed." }
}
foreach ($required in @('Reminders.exe', 'Reminders.Core.dll', 'Reminders.pri')) {
    if (-not (Test-Path -LiteralPath (Join-Path $portableOutput $required))) {
        throw "$required is missing from $portableOutput. Run .\scripts\build-windows.ps1 -Architecture $Architecture first."
    }
}
if (-not (Test-Path -LiteralPath $icon)) { throw "The application icon is missing: $icon" }

# ISCC is on PATH in some environments and only in Program Files in others.
$iscc = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $iscc) {
    $iscc = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}
$sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$makePri = Get-ChildItem $sdkRoot -Recurse -Filter makepri.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\x64\\makepri\.exe$' } |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if (-not $makePri) { throw 'MakePri.exe was not found in the installed Windows SDK.' }
if (-not $iscc) {
    throw 'Inno Setup 6 was not found. Install it with "winget install JRSoftware.InnoSetup" or "choco install innosetup".'
}

# The csproj version is the single source of truth; CI checks it against the
# MSIX manifest version on every build.
[xml]$projectXml = Get-Content -Raw $project
$version = ($projectXml.Project.PropertyGroup.Version | Where-Object { $_ }).ToString().Trim()
if (-not $version) { throw 'Could not read <Version> from the WinUI project.' }
$arch = if ($Architecture -eq 'ARM64') { 'arm64' } else { 'x64' }

New-Item -ItemType Directory -Force -Path $installerOutput | Out-Null

$languageDir = Join-Path ([IO.Path]::GetTempPath()) "reminders-installer-languages-$([guid]::NewGuid().ToString('N'))"
try {
    New-Item -ItemType Directory -Path $languageDir | Out-Null
    & (Join-Path $PSScriptRoot 'installer\new-language-indexes.ps1') -MakePri $makePri.FullName `
        -SourceIndex (Join-Path $portableOutput 'Reminders.pri') `
        -Manifest (Join-Path $repository 'src\Reminders.Package\Package.appxmanifest') -OutputDir $languageDir

    # Stage only in Setup. The portable archive and Store package share the
    # publish directory and must not include a separate installer.
    $bootstrapper = Join-Path $languageDir 'MicrosoftEdgeWebview2Setup.exe'
    if ($WebView2Bootstrapper) {
        Copy-Item -LiteralPath $WebView2Bootstrapper -Destination $bootstrapper
    }
    else {
        Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $bootstrapper -TimeoutSec 90
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $bootstrapper
    if ($signature.Status -ne 'Valid' -or
        $signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false) -ne 'Microsoft Corporation') {
        throw 'The WebView2 Bootstrapper does not have a valid Microsoft signature.'
    }

    & $iscc `
        "/DAppVersion=$version" `
        "/DArch=$arch" `
        "/DSourceDir=$([IO.Path]::GetFullPath($portableOutput).TrimEnd('\'))" `
        "/DOutputDir=$([IO.Path]::GetFullPath($installerOutput).TrimEnd('\'))" `
        "/DIconFile=$([IO.Path]::GetFullPath($icon))" `
        "/DLanguageDir=$languageDir" `
        $script
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed to build the installer.' }
}
finally {
    if (Test-Path -LiteralPath $languageDir) { Remove-Item -LiteralPath $languageDir -Recurse -Force }
}

$installer = Join-Path $installerOutput "Reminders-for-Windows-$arch-Setup.exe"
if (-not (Test-Path -LiteralPath $installer)) { throw "Inno Setup reported success but $installer is missing." }

if ($CertificateThumbprint) {
    $signTool = Get-ChildItem $sdkRoot -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
    if (-not $signTool) { throw 'SignTool.exe was not found in the installed Windows SDK.' }
    & $signTool.FullName sign /sha1 $CertificateThumbprint /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $installer
    if ($LASTEXITCODE -ne 0) { throw 'SignTool failed to sign the installer.' }
    Write-Host 'Installer signed.' -ForegroundColor Green
}
else {
    Write-Warning 'The installer is unsigned. SmartScreen will warn on first run; users can continue via "More info" then "Run anyway".'
}

Write-Host "Installer: $installer" -ForegroundColor Green
