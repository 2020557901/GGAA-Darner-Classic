param(
    [string]$DarnerFolder,
    [switch]$Restore
)

$ErrorActionPreference = 'Stop'
if (!$DarnerFolder) {
    Add-Type -AssemblyName System.Windows.Forms
    $picker = New-Object Windows.Forms.FolderBrowserDialog
    try {
        $picker.Description = 'Select the folder containing darner.exe and GTA_VI_Launcher.cmd.'
        $picker.ShowNewFolderButton = $false
        if ($picker.ShowDialog() -ne [Windows.Forms.DialogResult]::OK) { exit 0 }
        $DarnerFolder = $picker.SelectedPath
    } finally {
        $picker.Dispose()
    }
}

$root = (Resolve-Path -LiteralPath $DarnerFolder).Path.TrimEnd('\')
$base = Join-Path $root 'darner.exe'
$launcher = Join-Path $root 'GTA_VI_Launcher.cmd'
if (!(Test-Path -LiteralPath $base -PathType Leaf) -or !(Test-Path -LiteralPath $launcher -PathType Leaf)) {
    throw 'Select an existing Darner portable folder containing darner.exe and GTA_VI_Launcher.cmd.'
}
$allowedBase = @(
    '10694A993AB9BA7813ECB976CBC2C44CE095D77F1102E3F8291F5AFE32B9793A',
    'CA50A8A46E9B14F771F0910FA518626E5ADD302E3A45B8BDDD98634A5C977792',
    'F171AE0FD93B5DE7CE77CC2313E48C1DF3BDD2CDECEFCB440C79B180DD00EA62'
)
if ((Get-FileHash -LiteralPath $base).Hash -notin $allowedBase) {
    throw 'The selected Darner EXE is from a different build. Use the full GGAA bundle in its own folder.'
}
$running = Get-Process -Name darner,darner-input,darner-input-classic -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and [IO.Path]::GetDirectoryName($_.Path) -ieq $root }
if ($running) { throw 'Close the game from this Darner folder before applying or restoring the patch.' }

$payload = Join-Path $PSScriptRoot 'payload'
$backup = Join-Path $root '.ggaa-classic-backup'
$record = Join-Path $backup 'original-files.json'
$settingsFile = Join-Path $root 'darner-settings.txt'
$settingsEncoding = [Text.UTF8Encoding]::new($false, $true)
$profilePattern = [regex]'(?m)^[\t \uFEFF]*DARNER_MENU_INPUT_PROFILE[\t ]*=[\t ]*(?<mode>[^\r\n]*)'
$files = @(
    'darner-input.exe',
    'GTA_VI_Launcher.cmd',
    'GTA_VI_Launcher.ps1',
    'KeyBindingsPanel.ps1',
    'pc-controls.ini',
    'ui\ConsoleTui.cs',
    'ui\Tui-Bridge.ps1',
    'ui\launcher-menu.json',
    'downloads\active-build.json'
)

function Read-InputProfile {
    if (!(Test-Path -LiteralPath $settingsFile -PathType Leaf)) { return }
    $content = $settingsEncoding.GetString([IO.File]::ReadAllBytes($settingsFile))
    $matches = $profilePattern.Matches($content)
    if ($matches.Count) {
        return @{ Content = $content; Mode = $matches[$matches.Count - 1].Groups['mode'] }
    }
}

function Save-InputProfile($Profile, [string]$Mode) {
    $start = $Profile.Mode.Index
    $end = $start + $Profile.Mode.Length
    $content = $Profile.Content.Substring(0, $start) + $Mode + $Profile.Content.Substring($end)
    $temporary = Join-Path $backup ('input-profile-' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllText($temporary, $content, $settingsEncoding)
        [IO.File]::Replace($temporary, $settingsFile, "$temporary.bak")
    } finally {
        if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary }
    }
}

function Restore-Files($Original, [switch]$KeepBindings) {
    foreach ($name in $files) {
        $to = Join-Path $root $name
        if ($name -eq 'pc-controls.ini' -and $KeepBindings) { continue }
        if ($Original -contains $name) {
            Copy-Item -LiteralPath (Join-Path $backup $name) -Destination $to -Force
        } elseif (Test-Path -LiteralPath $to -PathType Leaf) {
            Remove-Item -LiteralPath $to
        }
    }
}

if ($Restore) {
    if (!(Test-Path -LiteralPath $record -PathType Leaf)) { throw 'There is no patch backup in this folder.' }
    $saved = Get-Content -LiteralPath $record -Raw | ConvertFrom-Json
    $original = [string[]]$saved.Files
    if ($original -notcontains 'GTA_VI_Launcher.cmd') { throw 'The patch backup has an invalid manifest.' }
    foreach ($name in $original) {
        if ($name -notin $files -or !(Test-Path -LiteralPath (Join-Path $backup $name) -PathType Leaf)) {
            throw "The patch backup is missing $name."
        }
    }
    Restore-Files $original -KeepBindings
    if ($null -ne $saved.OriginalInputProfile) {
        $profile = Read-InputProfile
        if ($profile -and $profile.Mode.Value.Trim() -ceq 'pc-native') {
            Save-InputProfile $profile $saved.OriginalInputProfile
        }
    }
    $restored = Move-Item -LiteralPath $backup -Destination ($backup + '-restored-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) -PassThru
    Write-Output "Restored the original launcher and runtime files. Backup retained at $($restored.FullName)"
    exit 0
}

if (Test-Path -LiteralPath $backup) { throw 'A patch backup already exists. Restore it before reinstalling.' }
foreach ($name in $files) {
    if (!(Test-Path -LiteralPath (Join-Path $payload $name) -PathType Leaf)) { throw "Missing patch file $name" }
}
$manifest = Get-Content -LiteralPath (Join-Path $payload 'downloads\active-build.json') -Raw | ConvertFrom-Json
if ((Get-FileHash -LiteralPath (Join-Path $payload 'darner-input.exe')).Hash -ine $manifest.sha256) {
    throw 'The patch executable failed its SHA-256 check.'
}

$original = @($files | Where-Object { Test-Path -LiteralPath (Join-Path $root $_) -PathType Leaf })
$profile = Read-InputProfile
$originalMode = $null
if ($profile -and $profile.Mode.Value.Trim() -cne 'pc-native') {
    $originalMode = $profile.Mode.Value
}
New-Item -ItemType Directory -Path $backup | Out-Null
foreach ($name in $original) {
    $to = Join-Path $backup $name
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to)) | Out-Null
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination $to
}
@{Files = [string[]]$original; OriginalInputProfile = $originalMode} |
    ConvertTo-Json | Set-Content -LiteralPath $record -Encoding UTF8

try {
    foreach ($name in $files) {
        $to = Join-Path $root $name
        if ($name -eq 'pc-controls.ini' -and $original -contains $name) { continue }
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to)) | Out-Null
        Copy-Item -LiteralPath (Join-Path $payload $name) -Destination $to -Force
    }
    if ($null -ne $originalMode) { Save-InputProfile $profile 'pc-native' }
} catch {
    Restore-Files $original
    throw
}
Write-Output 'GGAA Classic patch installed. Start with GTA_VI_Launcher.cmd.'
