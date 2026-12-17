param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][string]$FullIndexPath,
    [switch]$TestX86Launch
)

$ErrorActionPreference = 'Stop'
$installer = (Resolve-Path -LiteralPath $InstallerPath).Path
$fullIndex = Get-Item -LiteralPath $FullIndexPath
$sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$makePri = Get-ChildItem $sdkRoot -Recurse -Filter makepri.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\x64\\makepri\.exe$' } |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if (-not $makePri) { throw 'MakePri.exe was not found in the installed Windows SDK.' }

$uninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7C4E1E2A-9F3B-4D5C-8A61-2B0E7F9C4A13}_is1'
if (Test-Path "HKCU:\$uninstallKey" -PathType Container) {
    throw 'Reminders is already installed. Run this check in a clean Windows user or VM.'
}

$temp = Join-Path ([IO.Path]::GetTempPath()) "reminders-installer-test-$([guid]::NewGuid().ToString('N'))"
$install = Join-Path $temp 'app'
$marker = Join-Path $install 'installed-language.txt'
$index = Join-Path $install 'Reminders.pri'
$dump = Join-Path $temp 'installed.pri.xml'
$log = Join-Path $temp 'installer.log'
$commonArgs = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', "/DIR=`"$install`"", "/LOG=`"$log`"")
function Install([string[]]$extra) {
    $setup = Start-Process -FilePath $installer -ArgumentList ($commonArgs + $extra) -PassThru -Wait
    if ($setup.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 60 | Write-Host }
        throw "Setup exited with code $($setup.ExitCode)."
    }
}

function Assert-InstalledLanguage([string]$tag) {
    if ((Get-Content -LiteralPath $marker -Raw) -ne $tag) { throw "Setup did not select $tag." }
    if ((Get-Item -LiteralPath $index).Length -ge $fullIndex.Length) {
        throw "The $tag install did not reduce the index size."
    }
    $result = @(& $makePri.FullName dump /if $index /of $dump /dt detailed /o 2>&1)
    if ($LASTEXITCODE -ne 0) { $result | Write-Host; throw 'Could not inspect the installed index.' }
    [xml]$resources = Get-Content -LiteralPath $dump -Raw
    $map = $resources.SelectSingleNode('//ResourceMap[@primary="true"]')
    $appStrings = $map.SelectSingleNode("ResourceMapSubtree[@name='Resources']")
    $languages = @($appStrings.SelectNodes(".//Candidate/QualifierSet/Qualifier[@name='Language']") |
        ForEach-Object { $_.GetAttribute('value') } | Sort-Object -Unique)
    $expected = @('en-us', $tag) | Sort-Object
    if (($languages -join ',') -ne ($expected -join ',')) {
        throw "Expected $($expected -join ', ') app strings. Found: $($languages -join ', ')."
    }
    foreach ($file in @('App.xbf', 'MainWindow.xbf')) {
        if (-not $map.SelectSingleNode("ResourceMapSubtree[@name='Files']/NamedResource[@name='$file']/Candidate")) {
            throw "The selected installer index is missing $file."
        }
    }
}

try {
    New-Item -ItemType Directory -Path $temp | Out-Null
    Install @('/APPLANGUAGE=de-DE')
    Assert-InstalledLanguage 'de-de'
    $slimSize = (Get-Item -LiteralPath $index).Length

    Install @()
    if ((Get-Content -LiteralPath $marker -Raw) -ne 'de-de' -or (Get-Item -LiteralPath $index).Length -ne $slimSize) {
        throw 'Silent upgrade did not retain the German installation.'
    }

    Install @('/APPLANGUAGE=zh-CN')
    Assert-InstalledLanguage 'zh-cn'

    Install @('/APPLANGUAGE=all')
    if ((Get-Content -LiteralPath $marker -Raw) -ne 'all' -or
        (Get-FileHash -LiteralPath $index).Hash -ne (Get-FileHash -LiteralPath $fullIndex.FullName).Hash) {
        throw 'All languages did not restore the full index.'
    }
    if ($TestX86Launch) {
        $exe = Join-Path $install 'Reminders.exe'
        $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($exe))
        try {
            $reader.BaseStream.Position = 0x3c
            $reader.BaseStream.Position = $reader.ReadInt32()
            if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x014c) {
                throw 'Installed Reminders.exe is not an x86 executable.'
            }
        } finally { $reader.Dispose() }

        $app = Start-Process -FilePath $exe -WorkingDirectory $install -PassThru
        try {
            $deadline = [DateTime]::UtcNow.AddSeconds(25)
            do {
                Start-Sleep -Milliseconds 250
                $app.Refresh()
            } until ($app.HasExited -or $app.MainWindowHandle -ne [IntPtr]::Zero -or [DateTime]::UtcNow -ge $deadline)
            if ($app.HasExited -or $app.MainWindowHandle -eq [IntPtr]::Zero) {
                throw 'Installed x86 app did not open a window.'
            }
            Start-Sleep -Seconds 3
            if ($app.HasExited) { throw 'Installed x86 app exited after launch.' }
            Write-Host 'Installed x86 executable opened its window and stayed running.'
        } finally {
            if (!$app.HasExited) { Stop-Process -Id $app.Id -Force }
            $app.Dispose()
        }
    }
    Write-Host "German app resources save $($fullIndex.Length - $slimSize) bytes. Chinese, upgrade, and full install checks passed."
}
finally {
    $uninstaller = Join-Path $install 'unins000.exe'
    if (Test-Path -LiteralPath $uninstaller) {
        Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait
    }
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
