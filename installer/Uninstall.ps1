$ErrorActionPreference = 'Stop'
$appData = [Environment]::GetFolderPath('LocalApplicationData')
$installRoot = [IO.Path]::GetFullPath((Join-Path $appData 'Programs\StreamDock'))
$sourceRoot = [IO.Path]::GetFullPath($PSScriptRoot)
if ($sourceRoot -ne $installRoot) {
    throw 'Run the uninstaller from the Windows Installed apps list.'
}
$sessionPath = Join-Path $appData 'StreamDock\session.lock'
$guard = [IO.File]::Open($sessionPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::ReadWrite)
try {
    try { $guard.Lock(0, 1) }
    catch { throw 'Close StreamDock before uninstalling.' }

    $manifest = Join-Path $installRoot 'com.streamdock.browser.json'
    foreach ($browser in 'Google\Chrome', 'Microsoft\Edge') {
        $key = 'Software\' + $browser + '\NativeMessagingHosts\com.streamdock.browser'
        $registration = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($key)
        if ($registration) {
            $registeredPath = $registration.GetValue('')
            $registration.Dispose()
            if ($registeredPath -eq $manifest) {
                [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($key, $false)
            }
        }
    }
    $shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'StreamDock.lnk'
    [IO.File]::Delete($shortcut)

    $files = 'StreamDock.exe', 'StreamDockBrowserHost.exe', 'README.md', 'python-path.txt', 'com.streamdock.browser.json',
        'streamdock\__init__.py', 'streamdock\__main__.py', 'streamdock\browser.py', 'streamdock\desktop_service.py', 'streamdock\engine.py',
        'streamdock\files.py', 'streamdock\limits.py', 'streamdock\manager.py', 'streamdock\ui.py',
        'browser\manifest.json', 'browser\background.js', 'docs\architecture.md'
    foreach ($file in $files) {
        [IO.File]::Delete((Join-Path $installRoot $file))
    }
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey(
        'Software\Microsoft\Windows\CurrentVersion\Uninstall\StreamDock', $false)
    [IO.File]::Delete($PSCommandPath)

    foreach ($relative in 'streamdock', 'browser', 'docs', '.') {
        $folder = [IO.Path]::GetFullPath((Join-Path $installRoot $relative))
        if ([IO.Directory]::Exists($folder) -and [IO.Directory]::GetFileSystemEntries($folder).Length -eq 0) {
            [IO.Directory]::Delete($folder)
        }
    }
}
finally {
    $guard.Dispose()
}
