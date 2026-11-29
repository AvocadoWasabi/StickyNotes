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
    [System.Windows.Forms.Application]::EnableVisualStyles()
    $ui = switch ([Globalization.CultureInfo]::CurrentUICulture.TwoLetterISOLanguageName) {
        'ja' { @{
            Title='セットアップ'; Folder='アプリを置くフォルダ'; Guide='初めての方は、そのまま「インストール」を押してください。「+」で別の場所を選べます。付箋の保存場所は後で設定します。'
            Manual='簡易設定だけ開く'; ManualHelp='すでにお使いの方は「簡易設定だけ開く」で、インストールせずにObsidianとの接続を確認・変更できます。'
            Install='インストール'; Cancel='キャンセル'; Browse='インストール先を選んでください。更新する場合は今お使いのフォルダを選びます。'
            Invalid='ドライブ名から始まるフォルダの場所を入力してください。例：D:\Apps\StickyNotes'
            Done='インストール完了'; Next='スタートメニューから付箋を起動できます。Obsidianと連携する方は「簡易設定」へ進んでください。あとでこのインストーラからも開けます。'
            Setup='簡易設定'; Later='閉じる'; Settings='現在の詳細設定'; Failed='設定画面を開けませんでした。'
        } }
        'zh' { @{
            Title='安装向导'; Folder='应用安装目录'; Guide='首次使用时，直接点击“安装”即可。点击“+”可选择其他目录。便签的保存位置稍后设置。'
            Manual='仅打开简易设置'; ManualHelp='已在使用？点击“仅打开简易设置”即可查看或更改 Obsidian 连接，无需重新安装。'
            Install='安装'; Cancel='取消'; Browse='选择安装目录。更新时请选择原来的安装目录。'; Invalid='请输入完整目录路径，例如 D:\Apps\StickyNotes。'
            Done='安装完成'; Next='可从开始菜单启动应用。点击“简易设置”连接 Obsidian，也可以稍后从安装程序打开。'
            Setup='简易设置'; Later='关闭'; Settings='当前详细设置'; Failed='无法打开设置。'
        } }
        default { @{
            Title='Setup'; Folder='Application folder'; Guide='For a first installation, click Install to use the suggested folder. Use + for another location. You will choose where to save your notes later.'
            Manual='Open quick setup only'; ManualHelp='Already using Sticky Notes? Open quick setup to check or change your Obsidian connection without reinstalling.'
            Install='Install'; Cancel='Cancel'; Browse='Choose an installation folder. For an update, select the folder you already use.'; Invalid='Enter a full folder path, such as D:\Apps\StickyNotes.'
            Done='Installation complete'; Next='Open Sticky Notes from the Start menu. Choose Quick setup to connect Obsidian now, or open this installer again later.'
            Setup='Quick setup'; Later='Close'; Settings='Advanced settings'; Failed='Could not open settings.'
        } }
    }
    if (Test-Path -LiteralPath $shortcutPath -PathType Leaf) {
        $previousExe = $shell.CreateShortcut($shortcutPath).TargetPath
        if ($previousExe -and (Test-Path -LiteralPath $previousExe -PathType Leaf)) {
            $InstallDirectory = Split-Path -LiteralPath $previousExe
        }
    }

    $form = New-Object System.Windows.Forms.Form
    try {
        $form.Text = "$appName - $($ui.Title)"
        $form.FormBorderStyle = 'FixedDialog'
        $form.StartPosition = 'CenterScreen'
        $form.MinimizeBox = $false
        $form.MaximizeBox = $false
        $form.Font = [Drawing.SystemFonts]::MessageBoxFont
        $form.ClientSize = [Drawing.Size]::new(580, 235)
        $form.AutoScaleMode = 'Font'

        $label = New-Object System.Windows.Forms.Label
        $label.Text = $ui.Folder
        $label.AutoSize = $true
        $label.Location = [Drawing.Point]::new(12, 65)

        $pathBox = New-Object System.Windows.Forms.TextBox
        $pathBox.AccessibleName = $ui.Folder
        $pathBox.SetBounds(12, 90, 508, 24)
        $pathBox.Text = $InstallDirectory

        $browse = New-Object System.Windows.Forms.Button
        $browse.Text = '+'
        $browse.AccessibleName = $ui.Browse
        $browse.SetBounds(528, 88, 40, 26)
        $browse.Add_Click({
            $picker = New-Object System.Windows.Forms.FolderBrowserDialog
            try {
                $picker.Description = $ui.Browse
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
        $install.Text = $ui.Install
        $install.SetBounds(314, 182, 138, 34)
        $install.Add_Click({
            $typed = $pathBox.Text.Trim().Trim('"')
            try {
                $fullPath = [IO.Path]::GetFullPath($typed)
            } catch {
                $fullPath = $null
            }
            if (-not $fullPath -or $typed -notmatch '^(?:[A-Za-z]:[\\/]|\\\\[^\\/]+\\[^\\/]+)' -or
                $fullPath.StartsWith('\\.\') -or $fullPath.StartsWith('\\?\') -or $typed -match '[?*]') {
                [void][System.Windows.Forms.MessageBox]::Show($form, $ui.Invalid)
                [void]$pathBox.Focus()
                return
            }
            $pathBox.Text = $fullPath
            $form.DialogResult = 'OK'
        })
        $cancel = New-Object System.Windows.Forms.Button
        $cancel.Text = $ui.Cancel
        $cancel.DialogResult = 'Cancel'
        $cancel.SetBounds(460, 182, 108, 34)
        $guide = New-Object System.Windows.Forms.Label
        $guide.Text = $ui.Guide
        $guide.SetBounds(12, 12, 556, 48)
        $manualHelp = New-Object System.Windows.Forms.Label
        $manualHelp.Text = $ui.ManualHelp
        $manualHelp.SetBounds(12, 131, 556, 46)
        $manual = New-Object System.Windows.Forms.Button
        $manual.Text = $ui.Manual
        $manual.DialogResult = 'Yes'
        $manual.SetBounds(12, 182, 200, 34)
        $form.Controls.AddRange(@($guide, $label, $pathBox, $browse, $manualHelp, $manual, $install, $cancel))
        $form.AcceptButton = $install
        $form.CancelButton = $cancel
        $form.ActiveControl = $pathBox
        $choice = $form.ShowDialog()
        if ($choice -eq [System.Windows.Forms.DialogResult]::Yes) {
            try {
                Start-Process -FilePath $sourceExe -WorkingDirectory $sourceDirectory -ArgumentList '--setup-obsidian'
            } catch {
                [void][System.Windows.Forms.MessageBox]::Show($ui.Failed + [Environment]::NewLine + $_.Exception.Message)
            }
            return
        }
        if ($choice -ne [System.Windows.Forms.DialogResult]::OK) { return }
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
        $done.Text = "$appName - $($ui.Done)"
        $done.FormBorderStyle = 'FixedDialog'
        $done.StartPosition = 'CenterScreen'
        $done.MaximizeBox = $false
        $done.MinimizeBox = $false
        $done.Font = [Drawing.SystemFonts]::MessageBoxFont
        $done.ClientSize = [Drawing.Size]::new(560, 138)
        $label = New-Object System.Windows.Forms.Label
        $label.Text = $ui.Next
        $label.SetBounds(12, 14, 536, 65)
        $open = New-Object System.Windows.Forms.Button
        $open.Text = $ui.Setup
        $open.DialogResult = 'OK'
        $open.SetBounds(200, 86, 160, 34)
        $later = New-Object System.Windows.Forms.Button
        $later.Text = $ui.Later
        $later.DialogResult = 'Cancel'
        $later.SetBounds(376, 86, 172, 34)
        $done.Controls.AddRange(@($label, $open, $later))
        $done.AcceptButton = $open
        $done.CancelButton = $later
        if ($settingsExist) {
            $advanced = New-Object System.Windows.Forms.Button
            $advanced.Text = $ui.Settings
            $advanced.DialogResult = 'Yes'
            $advanced.SetBounds(12, 86, 172, 34)
            $done.Controls.Add($advanced)
        }
        $choice = $done.ShowDialog()
        if ($choice -in 'OK','Yes') {
            $arguments = if ($choice -eq 'Yes') { '--command settings' } else { '--setup-obsidian' }
            try {
                Start-Process -FilePath $targetExe -WorkingDirectory $targetDirectory -ArgumentList $arguments
            } catch {
                [void][System.Windows.Forms.MessageBox]::Show($ui.Failed + [Environment]::NewLine + $_.Exception.Message)
            }
        }
    } finally { $done.Dispose() }
}
