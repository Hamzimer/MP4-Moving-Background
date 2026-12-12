$ErrorActionPreference = 'Stop'
$msi = (Resolve-Path 'dist/Moving-Background-Windows-x64.msi').Path
$installFolder = Join-Path $env:LOCALAPPDATA 'Moving Background'
$exe = Join-Path $installFolder 'MovingBackground.exe'
$startMenu = [Environment]::GetFolderPath('Programs')
$shortcut = Join-Path $startMenu 'Moving Background\Moving Background.lnk'

function Invoke-Installer([string] $Operation) {
    $log = Join-Path $env:RUNNER_TEMP "moving-background-$Operation.log"
    $result = Start-Process "$env:SystemRoot\System32\msiexec.exe" -Wait -PassThru -ArgumentList @(
        "/$Operation", ('"{0}"' -f $msi), '/qn', '/norestart', '/L*v', ('"{0}"' -f $log)
    )
    if ($result.ExitCode -ne 0) {
        Get-Content -LiteralPath $log -Tail 100
        throw "Windows Installer exited with $($result.ExitCode)."
    }
}

Invoke-Installer 'i'
try {
    if (!(Test-Path -LiteralPath $exe) -or !(Test-Path -LiteralPath $shortcut)) {
        throw 'The application or its Start menu shortcut was not installed.'
    }
    if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -notlike '1.4.7*') {
        throw 'The installed executable is not the expected build.'
    }
    Add-Type -AssemblyName System.Drawing
    Add-Type -AssemblyName PresentationFramework
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
    $coverage = $assembly.GetType('WallpaperSurface', $true).GetMethod('IsCovered', ([Reflection.BindingFlags]::Static -bor [Reflection.BindingFlags]::NonPublic))
    $main = [Drawing.Rectangle]::new(0, 0, 1920, 1040)
    $second = [Drawing.Rectangle]::new(-1920, 0, 1920, 1080)
    $left = [Drawing.Rectangle]::new(0, 0, 960, 1040)
    $right = [Drawing.Rectangle]::new(960, 0, 960, 1040)
    function Test-Coverage($Screen, [Drawing.Rectangle[]] $Windows) {
        $arguments = [object[]]::new(2)
        $arguments[0] = $Screen
        $arguments[1] = $Windows
        return $coverage.Invoke($null, $arguments)
    }
    if ((Test-Coverage $main @($left)) -or !(Test-Coverage $main @($left, $right)) -or
        (Test-Coverage $second @($left, $right)) -or !(Test-Coverage $second @($second))) {
        throw 'Desktop coverage must preserve visible wallpaper and evaluate each display separately.'
    }

    Add-Type -AssemblyName System.Windows.Forms
    $parentWindow = [Windows.Forms.Form]::new()
    try {
        $parentWindow.Show()
        $surfaceType = $assembly.GetType('WallpaperSurface', $true)
        $ctor = $surfaceType.GetConstructors(
            ([Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic))[0]
        $nativeBounds = [Drawing.Rectangle]::new(10, 10, 120, 80)
        $testFile = Join-Path $env:RUNNER_TEMP 'desktop-surface-smoke-test.mp4'
        $arguments = [object[]]::new(5)
        $arguments[0] = $parentWindow.Handle
        $arguments[1] = [IntPtr]::Zero
        $arguments[2] = $nativeBounds
        $arguments[3] = $testFile.PSObject.BaseObject
        $arguments[4] = [Action] {}
        $surface = $ctor.Invoke($arguments)
        try {
            $alive = $surfaceType.GetProperty('IsAlive', ([Reflection.BindingFlags]::Instance -bor [Reflection.BindingFlags]::NonPublic))
            if (!$alive.GetValue($surface)) { throw 'The native wallpaper host did not create a live child window.' }
        } finally {
            $surface.Dispose()
        }
    } finally {
        $parentWindow.Dispose()
    }

    $sizeMethod = $assembly.GetType('VideoCache', $true).GetMethod('PreviewSize',
        ([Reflection.BindingFlags]::Static -bor [Reflection.BindingFlags]::NonPublic))
    $landscape = $sizeMethod.Invoke($null, [object[]] @([uint32] 3840, [uint32] 2160))
    $portrait = $sizeMethod.Invoke($null, [object[]] @([uint32] 1080, [uint32] 1920))
    if ($landscape.Item1 -ne 640 -or $landscape.Item2 -ne 360 -or
        $portrait.Item1 -ne 202 -or $portrait.Item2 -ne 360) {
        throw 'Low-CPU dimensions must be even and preserve the source aspect ratio.'
    }

    $shortcutTarget = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut).TargetPath
    if ($shortcutTarget -ne $exe) { throw 'The Start menu shortcut points to the wrong file.' }

    function Wait-ForSettings($Process, [bool] $Visible) {
        for ($attempt = 0; $attempt -lt 60; $attempt++) {
            $Process.Refresh()
            if ($Process.HasExited) { throw "The application exited (code $($Process.ExitCode))." }
            if ($Visible -and $Process.MainWindowTitle -eq 'Moving Background') { return }
            if (!$Visible -and $Process.MainWindowHandle -eq [IntPtr]::Zero) { return }
            Start-Sleep -Milliseconds 250
        }
        throw "The settings window did not reach the expected visibility ($Visible)."
    }

    $app = Start-Process -FilePath $shortcutTarget -PassThru
    try {
        Wait-ForSettings $app $true
        $channel = "Local\MovingBackground.Playback.Test.$([Guid]::NewGuid().ToString('N'))"
        $play = [Threading.EventWaitHandle]::new($true, 'ManualReset', "$channel.Play")
        $ready = [Threading.EventWaitHandle]::new($false, 'ManualReset', "$channel.Ready")
        $heartbeat = [Threading.EventWaitHandle]::new($false, 'AutoReset', "$channel.Heartbeat")
        try {
            $missing = Join-Path $env:RUNNER_TEMP "missing-$([Guid]::NewGuid()).mp4"
            $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($missing))
            $child = Start-Process -FilePath $exe -ArgumentList @(
                '--playback', $channel, $app.Id, '0', '0', '1920', '1080', $encoded
            ) -PassThru
            if (!$child.WaitForExit(8000)) {
                Stop-Process -Id $child.Id
                throw 'Playback worker hung on an unavailable file.'
            }
            if ($child.ExitCode -ne 2 -or $ready.WaitOne(0)) {
                throw 'Playback worker did not report the unavailable file independently.'
            }
        } finally {
            $play.Dispose()
            $ready.Dispose()
            $heartbeat.Dispose()
        }
        if (!$app.CloseMainWindow()) { throw 'The settings window could not be closed.' }
        Wait-ForSettings $app $false

        $reopen = Start-Process -FilePath $shortcutTarget -PassThru
        if (!$reopen.WaitForExit(5000) -or $reopen.ExitCode -ne 0) {
            Stop-Process -Id $reopen.Id -ErrorAction SilentlyContinue
            throw 'A second launch failed to hand off to the running instance.'
        }
        Wait-ForSettings $app $true
    } finally {
        if (!$app.HasExited) {
            Stop-Process -Id $app.Id
            $app.WaitForExit()
        }
    }
} finally {
    Invoke-Installer 'x'
}
if ((Test-Path -LiteralPath $exe) -or (Test-Path -LiteralPath $shortcut)) {
    throw 'Uninstall left the executable or Start menu shortcut behind.'
}
