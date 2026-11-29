param(
    [string]$InstallDirectory,
    [string]$StartMenuDirectory,
    [switch]$Preview,
    [switch]$ChooseDirectory
)
$ErrorActionPreference = 'Stop'
$appName = if ($Preview) { 'Markdown Sticky Notes - Tasks Preview' } else { 'Markdown Sticky Notes' }
$appFolder = if ($Preview) { 'MarkdownStickyNotes-TasksPreview' } else { 'MarkdownStickyNotes' }
if (-not $InstallDirectory) { $InstallDirectory = Join-Path $env:LOCALAPPDATA "Programs/$appFolder" }
if (-not $StartMenuDirectory) { $StartMenuDirectory = Join-Path ([Environment]::GetFolderPath('Programs')) $appName }
$sourceDirectory = [IO.Path]::GetFullPath($PSScriptRoot)
$sourceExe = Join-Path $sourceDirectory 'StickyNotes.exe'
if (-not (Test-Path -LiteralPath $sourceExe)) { throw 'Extract the complete ZIP before running Install.cmd.' }
$shell = New-Object -ComObject WScript.Shell
$shortcutPath = Join-Path $StartMenuDirectory "$appName.lnk"
if ($ChooseDirectory) {
    Add-Type -AssemblyName System.Windows.Forms
    $picker = New-Object System.Windows.Forms.FolderBrowserDialog
    try {
        $picker.Description = "Choose an empty folder for $appName, or select its existing installation to update it."
        if (Test-Path -LiteralPath $shortcutPath -PathType Leaf) {
            $previousExe = $shell.CreateShortcut($shortcutPath).TargetPath
            if ($previousExe -and (Test-Path -LiteralPath $previousExe -PathType Leaf)) {
                $InstallDirectory = Split-Path -LiteralPath $previousExe
            }
        }
        if (Test-Path -LiteralPath $InstallDirectory -PathType Container) {
            $picker.SelectedPath = $InstallDirectory
        }
        if ($picker.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { return }
        $InstallDirectory = $picker.SelectedPath
    } finally {
        $picker.Dispose()
    }
}
$targetDirectory = [IO.Path]::GetFullPath($InstallDirectory)
$sourcePrefix = $sourceDirectory.TrimEnd('\') + '\'
$targetPrefix = $targetDirectory.TrimEnd('\') + '\'
if ($sourcePrefix -ne $targetPrefix -and (
    $targetPrefix.StartsWith($sourcePrefix, [StringComparison]::OrdinalIgnoreCase) -or
    $sourcePrefix.StartsWith($targetPrefix, [StringComparison]::OrdinalIgnoreCase))) {
    throw 'Choose an installation folder separate from the extracted package.'
}
$targetExe = Join-Path $targetDirectory 'StickyNotes.exe'
if ((Test-Path -LiteralPath $targetDirectory -PathType Container) -and
    (-not (Test-Path -LiteralPath $targetExe -PathType Leaf) -or
     -not (Test-Path -LiteralPath (Join-Path $targetDirectory 'StickyNotes.dll') -PathType Leaf)) -and
    (Get-ChildItem -LiteralPath $targetDirectory -Force | Select-Object -First 1)) {
    throw 'Choose an empty folder or an existing Sticky Notes installation.'
}
$running = Get-Process StickyNotes -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $targetExe }
if ($running) { throw 'Exit Sticky Notes from the notification area, then run Install.cmd again.' }
New-Item -ItemType Directory -Path $targetDirectory -Force | Out-Null
if ($sourceDirectory.TrimEnd('\') -ne $targetDirectory.TrimEnd('\')) {
    Get-ChildItem -LiteralPath $sourceDirectory | Copy-Item -Destination $targetDirectory -Recurse -Force
}
New-Item -ItemType Directory -Path $StartMenuDirectory -Force | Out-Null
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $targetExe
$shortcut.WorkingDirectory = $targetDirectory
$shortcut.IconLocation = "$targetExe,0"
$shortcut.Save()
Write-Host "Installed. Open $appName from the Start menu."
Write-Host "Location: $targetDirectory"
