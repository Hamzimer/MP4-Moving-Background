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
    if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -notlike '1.4.4*') {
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
