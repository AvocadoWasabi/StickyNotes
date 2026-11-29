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
    Add-Type -AssemblyName System.Drawing
    if (Test-Path -LiteralPath $shortcutPath -PathType Leaf) {
        $previousExe = $shell.CreateShortcut($shortcutPath).TargetPath
        if ($previousExe -and (Test-Path -LiteralPath $previousExe -PathType Leaf)) {
            $InstallDirectory = Split-Path -LiteralPath $previousExe
        }
    }

    $form = New-Object System.Windows.Forms.Form
    try {
        $form.Text = "$appName - Setup"
        $form.FormBorderStyle = 'FixedDialog'
        $form.StartPosition = 'CenterScreen'
        $form.MinimizeBox = $false
        $form.MaximizeBox = $false
        $form.ClientSize = [Drawing.Size]::new(550, 126)
        $form.AutoScaleMode = 'Font'

        $label = New-Object System.Windows.Forms.Label
        $label.Text = 'Installation folder (enter a full path or browse with +)'
        $label.AutoSize = $true
        $label.Location = [Drawing.Point]::new(12, 15)

        $pathBox = New-Object System.Windows.Forms.TextBox
        $pathBox.AccessibleName = 'Installation folder'
        $pathBox.SetBounds(12, 42, 482, 24)
        $pathBox.Text = $InstallDirectory

        $browse = New-Object System.Windows.Forms.Button
        $browse.Text = '+'
        $browse.AccessibleName = 'Browse for folder'
        $browse.SetBounds(502, 40, 36, 25)
        $browse.Add_Click({
            $picker = New-Object System.Windows.Forms.FolderBrowserDialog
            try {
                $picker.Description = "Select the installation folder for $appName."
                $typed = $pathBox.Text.Trim().Trim('"')
                if ([IO.Directory]::Exists($typed)) { $picker.SelectedPath = $typed }
                if ($picker.ShowDialog($form) -eq [System.Windows.Forms.DialogResult]::OK) {
                    $pathBox.Text = $picker.SelectedPath
                }
            } finally {
                $picker.Dispose()
            }
        })

        $install = New-Object System.Windows.Forms.Button
        $install.Text = 'Install'
        $install.SetBounds(374, 86, 78, 28)
        $install.Add_Click({
            $typed = $pathBox.Text.Trim().Trim('"')
            try {
                $fullPath = [IO.Path]::GetFullPath($typed)
            } catch {
                $fullPath = $null
            }
            if (-not $fullPath -or $typed -notmatch '^(?:[A-Za-z]:[\\/]|\\\\[^\\/]+\\[^\\/]+)' -or
                $fullPath.StartsWith('\\.\') -or $fullPath.StartsWith('\\?\') -or $typed -match '[?*]') {
                [void][System.Windows.Forms.MessageBox]::Show($form, 'Enter a full folder path, such as D:\Apps\StickyNotes.')
                [void]$pathBox.Focus()
                return
            }
            $pathBox.Text = $fullPath
            $form.DialogResult = 'OK'
        })
        $cancel = New-Object System.Windows.Forms.Button
        $cancel.Text = 'Cancel'
        $cancel.DialogResult = 'Cancel'
        $cancel.SetBounds(460, 86, 78, 28)
        $form.Controls.AddRange(@($label, $pathBox, $browse, $install, $cancel))
        $form.AcceptButton = $install
        $form.CancelButton = $cancel
        $form.ActiveControl = $pathBox
        if ($form.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { return }
        $InstallDirectory = $pathBox.Text
    } finally {
        $form.Dispose()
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
while (Get-Process StickyNotes -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $targetExe }) {
    if (-not $ChooseDirectory) { throw 'Save your edits and close all open sticky notes. Exit Sticky Notes from the notification area, then retry the installation.' }
    $message = switch ([Globalization.CultureInfo]::CurrentUICulture.TwoLetterISOLanguageName) {
        'ja' { '開いている付箋をすべて閉じてください。編集中の付箋は先に保存してください。

次に、タスクバーの通知領域で Sticky Notes アイコンを右クリックし、「終了」を選んでから「再試行」を押してください。' }
        'zh' { '请关闭所有打开的便签。如有正在编辑的内容，请先保存。

然后右键点击任务栏通知区域的 Sticky Notes 图标，退出应用后点击“重试”。' }
        default { 'Please close all open sticky notes. Save any edits before closing them.

Then right-click the Sticky Notes icon in the taskbar notification area, choose Exit and click Retry.' }
    }
    $answer = [System.Windows.Forms.MessageBox]::Show(
        "$message`r`n`r`n$targetDirectory", $appName, 'RetryCancel', 'Information')
    if ($answer -ne [System.Windows.Forms.DialogResult]::Retry) { return }
}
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
if ($ChooseDirectory) {
    $profileFolder = if ($Preview) { 'StickyNotes-TasksPreview' } else { 'StickyNotes' }
    $settingsExist = Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA "$profileFolder/settings.json")
    $done = New-Object System.Windows.Forms.Form
    try {
        $done.Text = "$appName - Installation complete"
        $done.FormBorderStyle = 'FixedDialog'
        $done.StartPosition = 'CenterScreen'
        $done.MaximizeBox = $false
        $done.MinimizeBox = $false
        $done.ClientSize = [Drawing.Size]::new(430, 100)
        $label = New-Object System.Windows.Forms.Label
        $label.Text = if ($settingsExist) { 'Installed. Your existing settings have been kept.' } else { 'Installed. You can now configure your Obsidian vault.' }
        $label.SetBounds(12, 12, 406, 30)
        $open = New-Object System.Windows.Forms.Button
        $open.Text = if ($settingsExist) { 'Open current settings' } else { 'Set up Obsidian' }
        $open.DialogResult = 'OK'
        $open.SetBounds(110, 54, 160, 32)
        $later = New-Object System.Windows.Forms.Button
        $later.Text = if ($settingsExist) { 'Close' } else { 'Set up later' }
        $later.DialogResult = 'Cancel'
        $later.SetBounds(278, 54, 140, 32)
        $done.Controls.AddRange(@($label, $open, $later))
        $done.AcceptButton = $open
        $done.CancelButton = $later
        if ($done.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
            try {
                Start-Process -FilePath $targetExe -WorkingDirectory $targetDirectory -ArgumentList '--setup-obsidian'
            } catch {
                [void][System.Windows.Forms.MessageBox]::Show("Installation completed. Could not open settings: " + $_.Exception.Message)
            }
        }
    } finally { $done.Dispose() }
}
