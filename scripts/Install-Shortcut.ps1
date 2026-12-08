param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\src\RazerBattery.Tray\bin\Release\net10.0-windows\RazerBattery.Tray.exe')
)

# Creates Start Menu and Desktop shortcuts so the tray app can be launched on demand.
if (-not (Test-Path $Exe)) {
    throw "Exe not found: $Exe. Build first: dotnet build src\RazerBattery.Tray -c Release (or pass -Exe <path>)."
}
$Exe = (Resolve-Path $Exe).Path
$shell = New-Object -ComObject WScript.Shell
$targets = @(
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'Razer Battery Tray.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Razer Battery Tray.lnk')
)
foreach ($path in $targets) {
    $s = $shell.CreateShortcut($path)
    $s.TargetPath = $Exe
    $s.WorkingDirectory = Split-Path $Exe
    $s.Description = 'Razer Viper V4 Pro battery tray'
    $s.Save()
    Write-Host "Created $path"
}
