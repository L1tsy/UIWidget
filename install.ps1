param(
    [switch]$Uninstall
)

$AppName = "OneUIWidget"
$InstallDir = Join-Path $env:LOCALAPPDATA "Programs\$AppName"
$ExeSource = Join-Path $PSScriptRoot "publish\OneUIWidget.exe"
$ExeTarget = Join-Path $InstallDir "OneUIWidget.exe"
$StartMenuShortcut = Join-Path ([Environment]::GetFolderPath("StartMenu")) "Programs\OneUI Widget.lnk"
$RunKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"

if ($Uninstall) {
    Get-Process -Name "OneUIWidget" -ErrorAction SilentlyContinue | Stop-Process -Force
    Remove-ItemProperty -Path $RunKey -Name $AppName -ErrorAction SilentlyContinue
    Remove-Item -Path $StartMenuShortcut -Force -ErrorAction SilentlyContinue
    if (Test-Path $InstallDir) {
        Remove-Item -Path $InstallDir -Recurse -Force
    }
    Write-Host "OneUI Widget удалён." -ForegroundColor Yellow
    exit 0
}

if (-not (Test-Path $ExeSource)) {
    Write-Error "Не найден файл $ExeSource. Сначала выполните dotnet publish."
    exit 1
}

Get-Process -Name "OneUIWidget" -ErrorAction SilentlyContinue | Stop-Process -Force
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
Copy-Item -Path $ExeSource -Destination $ExeTarget -Force

$WshShell = New-Object -ComObject WScript.Shell
$Shortcut = $WshShell.CreateShortcut($StartMenuShortcut)
$Shortcut.TargetPath = $ExeTarget
$Shortcut.WorkingDirectory = $InstallDir
$Shortcut.Description = "OneUI Desktop Widget"
$Shortcut.Save()

Start-Process -FilePath $ExeTarget -WorkingDirectory $InstallDir
Write-Host "OneUI Widget установлен в $InstallDir и запущен!" -ForegroundColor Green
