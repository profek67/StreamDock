# Run in an interactive Windows desktop after building the WPF executable.
param(
    [string]$Executable = (Join-Path $PSScriptRoot '..\StreamDock.exe'),
    [string]$Python,
    [string]$CaptureDirectory = (Join-Path $PSScriptRoot '..\dist\native-smoke')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class NativeSmoke {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr processId);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint first, uint second, bool attach);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
}
'@
[void][NativeSmoke]::SetProcessDPIAware()
$uia = [Windows.Automation.AutomationElement]
$tree = [Windows.Automation.TreeScope]
$desktop = $uia::RootElement

function Wait-Until($Description, [scriptblock]$Probe) {
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        if ($process.HasExited) { throw "StreamDock exited while waiting for $Description." }
        try { $value = & $Probe } catch [Windows.Automation.ElementNotAvailableException] { $value = $null }
        if ($value) { return $value }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    $diagnostic = ''
    $process.Refresh()
    if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
        $surface = $uia::FromHandle($process.MainWindowHandle)
        $labels = $surface.FindAll($tree::Descendants, [Windows.Automation.PropertyCondition]::new(
            $uia::ControlTypeProperty, [Windows.Automation.ControlType]::Text))
        $diagnostic = ($labels | Select-Object -First 8 | ForEach-Object { $_.Current.Name }) -join ' | '
    }
    throw "Timed out waiting for $Description. Window text: $diagnostic"
}

function Find-Control($Parent, $Property, $Value) {
    $condition = [Windows.Automation.PropertyCondition]::new($Property, $Value)
    $Parent.FindFirst($tree::Descendants, $condition)
}

function Control($Parent, $Id) {
    Wait-Until $Id { Find-Control $Parent $uia::AutomationIdProperty $Id }
}

function Invoke-Control($Element) {
    $Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Enter-Text($Element, $Value) {
    $Element.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Value)
}

function Choose-Option($ComboBox, $Name) {
    $popup = $ComboBox.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $popup.Expand()
    $item = Wait-Until "option $Name" { Find-Control $ComboBox $uia::NameProperty $Name }
    $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    if ($popup.Current.ExpandCollapseState -eq [Windows.Automation.ExpandCollapseState]::Expanded) { $popup.Collapse() }
}

function Send-Shortcut($Window, $Keys) {
    $handle = [IntPtr]$Window.Current.NativeWindowHandle
    [void](Wait-Until 'keyboard focus on the test window' {
        if ([NativeSmoke]::GetForegroundWindow() -eq $handle) { return $true }
        $Window.SetFocus()
        $currentThread = [NativeSmoke]::GetCurrentThreadId()
        $foregroundThread = [NativeSmoke]::GetWindowThreadProcessId([NativeSmoke]::GetForegroundWindow(), [IntPtr]::Zero)
        $attached = $foregroundThread -ne $currentThread -and [NativeSmoke]::AttachThreadInput($currentThread, $foregroundThread, $true)
        try { [void][NativeSmoke]::SetForegroundWindow($handle) }
        finally { if ($attached) { [void][NativeSmoke]::AttachThreadInput($currentThread, $foregroundThread, $false) } }
        return [NativeSmoke]::GetForegroundWindow() -eq $handle
    })
    [Windows.Forms.SendKeys]::SendWait($Keys)
}

function Capture($Window, $Name) {
    Start-Sleep -Milliseconds 350
    $rect = $Window.Current.BoundingRectangle
    $bitmap = [Drawing.Bitmap]::new([int]$rect.Width, [int]$rect.Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $dc = $graphics.GetHdc()
        try {
            if (![NativeSmoke]::PrintWindow([IntPtr]$Window.Current.NativeWindowHandle, $dc, 2)) {
                throw "Could not capture $Name."
            }
        } finally { $graphics.ReleaseHdc($dc) }
        $bitmap.Save((Join-Path $CaptureDirectory "$Name.png"), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}

function Get-Sheet($Title) {
    Wait-Until $Title { Find-Control $main $uia::NameProperty $Title | Where-Object { $_.Current.ControlType -eq [Windows.Automation.ControlType]::Window } }
}

function Dismiss($Window) {
    $handle = [IntPtr]$Window.Current.NativeWindowHandle
    Invoke-Control (Control $Window 'CancelButton')
    [void](Wait-Until 'sheet dismissal' { ![NativeSmoke]::IsWindow($handle) })
}

$CaptureDirectory = [IO.Directory]::CreateDirectory($CaptureDirectory).FullName
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$data = Join-Path $tempRoot ('streamdock-native-smoke-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($data)
$process = $null
try {
    foreach ($state in 'Paused', 'Completed', 'Failed') {
        $id = [Guid]::NewGuid().ToString('N')
        $fileName = @{Paused='project-archive.zip'; Completed='release-notes.pdf'; Failed='installer.exe'}[$state]
        $source = @{Paused='downloads.example.invalid'; Completed='docs.example.invalid'; Failed='releases.example.invalid'}[$state]
        $record = @{
            id=$id; url="https://$source/$fileName"; folder=$data; filename=$fileName
            state=$state; method='segmented'; total=8000000; downloaded=3400000
        }
        if ($state -eq 'Completed') {
            $record.downloaded = $record.total
            $record.final_path = Join-Path $data $fileName
            [IO.File]::WriteAllText($record.final_path, 'Native smoke fixture.')
        }
        if ($state -eq 'Failed') { $record.error = 'Connection timed out.' }
        [IO.File]::WriteAllText((Join-Path $data "$id.json"), ($record | ConvertTo-Json))
    }
    $launchArgs = "--data-dir `"$data`""
    if ($Python) { $launchArgs += " --python `"$Python`"" }
    $process = Start-Process -FilePath (Resolve-Path $Executable) -ArgumentList $launchArgs -PassThru
    $main = Wait-Until 'dashboard' {
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { $uia::FromHandle($process.MainWindowHandle) }
    }
    $add = Control $main 'AddButton'
    [void](Wait-Until 'download engine connection' { $add.Current.IsEnabled })
    $search = Control $main 'SearchInput'
    Send-Shortcut $main '^f'
    [void](Wait-Until 'Ctrl+F focusing search' { $search.Current.HasKeyboardFocus })
    Enter-Text $search 'no-matching-fixture'
    [void](Wait-Until 'filtered empty queue' { !(Control $main 'EmptyTitle').Current.IsOffscreen })
    Capture $main 'search-empty'
    Invoke-Control (Control $main 'EmptyAction')
    [void](Wait-Until 'search cleared from empty state' {
        $search.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq ''
    })
    Enter-Text $search 'docs.example.invalid'
    [void](Wait-Until 'source host search' { (Control $main 'DetailFile').Current.Name -eq 'release-notes.pdf' })
    Enter-Text $search ''
    $type = Control $main 'TypeFilter'
    Choose-Option $type 'Archives'
    [void](Wait-Until 'file type filter' { (Control $main 'DetailFile').Current.Name -eq 'project-archive.zip' })
    Choose-Option $type 'All types'
    $sort = Control $main 'SortOrder'
    Choose-Option $sort ('Name A' + [char]0x2013 + 'Z')
    $grid = Control $main 'TransferGrid'
    [void](Wait-Until 'alphabetical file order' {
        $first = Find-Control $grid $uia::NameProperty 'installer.exe'
        $second = Find-Control $grid $uia::NameProperty 'project-archive.zip'
        $last = Find-Control $grid $uia::NameProperty 'release-notes.pdf'
        $first -and $second -and $last -and $first.Current.BoundingRectangle.Y -lt $second.Current.BoundingRectangle.Y -and
            $second.Current.BoundingRectangle.Y -lt $last.Current.BoundingRectangle.Y
    })
    Choose-Option $sort 'Queue order'
    (Control $main 'ScheduledNav').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    [void](Wait-Until 'scheduled queue empty state' { (Control $main 'EmptyTitle').Current.Name -eq 'No scheduled downloads' })
    $paused = Control $main 'PausedNav'
    $paused.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    [void](Wait-Until 'paused transfer details' { (Control $main 'DetailFile').Current.Name -eq 'project-archive.zip' })
    (Control $main 'AllNav').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Capture $main 'dashboard'

    Send-Shortcut $main '^n'
    $dialog = Get-Sheet 'New download'
    $edit = [Windows.Automation.PropertyCondition]::new($uia::ControlTypeProperty, [Windows.Automation.ControlType]::Edit)
    $linkName = [Windows.Automation.PropertyCondition]::new($uia::NameProperty, 'Download link')
    $url = $dialog.FindFirst($tree::Descendants, [Windows.Automation.AndCondition]::new($edit, $linkName))
    Enter-Text $url 'https://example.invalid/report.pdf'
    Capture $dialog 'new-download'
    $sheetHandle = [IntPtr]$dialog.Current.NativeWindowHandle
    Send-Shortcut $dialog '{ESC}'
    [void](Wait-Until 'Escape closing the download dialog' { ![NativeSmoke]::IsWindow($sheetHandle) })
    Invoke-Control (Control $main 'BatchButton')
    $dialog = Get-Sheet 'Batch download'
    Capture $dialog 'batch'
    Dismiss $dialog
    Invoke-Control (Control $main 'SettingsButton')
    $dialog = Get-Sheet 'Transfer settings'
    Capture $dialog 'settings'
    Dismiss $dialog

    (Control $main 'CompletedNav').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $queue = Control $main 'QueueButton'
    Invoke-Control $queue
    $verify = Wait-Until 'Verify file queue command' {
        $condition = [Windows.Automation.PropertyCondition]::new($uia::ProcessIdProperty, $process.Id)
        foreach ($surface in $desktop.FindAll($tree::Children, $condition)) {
            $entries = $surface.FindAll($tree::Descendants, [Windows.Automation.PropertyCondition]::new($uia::ControlTypeProperty, [Windows.Automation.ControlType]::MenuItem))
            foreach ($entry in $entries) { if ($entry.Current.Name -like 'Verify file*') { return $entry } }
        }
    }
    Invoke-Control $verify
    $dialog = Get-Sheet 'Verify file'
    Capture $dialog 'verify'
    Dismiss $dialog
    (Control $main 'AllNav').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()

    $handle = [IntPtr]$main.Current.NativeWindowHandle
    $dpi = [NativeSmoke]::GetDpiForWindow($handle) / 96.0
    [xml]$view = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\desktop\Views\Dashboard.xaml') -Raw -Encoding UTF8
    $width = [int][Math]::Ceiling([double]$view.DocumentElement.GetAttribute('MinWidth') * $dpi)
    $height = [int][Math]::Ceiling([double]$view.DocumentElement.GetAttribute('MinHeight') * $dpi)
    if ($width -lt 400 -or $height -lt 300) { throw "Invalid minimum bounds: ${width}x${height} at DPI scale $dpi." }
    if (![NativeSmoke]::SetWindowPos($handle, [IntPtr]::Zero, 0, 0, $width, $height, 6)) { throw 'Window resize failed.' }
    Capture $main 'dashboard-minimum'
    $bounds = $main.Current.BoundingRectangle
    foreach ($id in 'AddButton','QueueButton','SearchInput','SettingsButton') {
        $rect = (Control $main $id).Current.BoundingRectangle
        if ($rect.IsEmpty -or !$bounds.Contains($rect)) { throw "$id bounds $rect extend outside window $bounds at ${width}x${height}." }
    }
    Send-Shortcut $main '^i'
    [void](Wait-Until 'transfer details on demand at minimum width' {
        $details = Find-Control $main $uia::AutomationIdProperty 'OpenFolder'
        $details -and !$details.Current.IsOffscreen
    })
    Capture $main 'dashboard-minimum-details'
    [void]$process.CloseMainWindow()
    if (!$process.WaitForExit(8000) -or $process.ExitCode -ne 0) { throw 'StreamDock did not exit cleanly.' }
    Write-Output "Native smoke passed. Screenshots in $CaptureDirectory"
} finally {
    if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $resolved = (Resolve-Path -LiteralPath $data).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq $tempRoot.TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved) -match '^streamdock-native-smoke-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
