# Installs TaskHawk Server as a Windows service that starts with Windows.
# Right-click → Run with PowerShell (it asks for administrator rights). Data: C:\ProgramData\TaskHawk Server
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell -Verb RunAs -ArgumentList "-ExecutionPolicy Bypass -File `"$PSCommandPath`""
    exit
}
$dest = Join-Path $env:ProgramFiles 'TaskHawk Server'
$data = Join-Path $env:ProgramData 'TaskHawk Server'
New-Item -ItemType Directory -Force $dest, $data | Out-Null
if (Get-Service TaskHawkServer -ErrorAction SilentlyContinue) { Stop-Service TaskHawkServer -Force; Start-Sleep 2 }
Copy-Item (Join-Path $PSScriptRoot 'TaskHawkServer.exe') $dest -Force
Copy-Item (Join-Path $PSScriptRoot 'wwwroot') $dest -Recurse -Force
$settings = Join-Path $dest 'appsettings.json'
if (-not (Test-Path $settings)) {
    @{ TaskHawk = @{ Port = 8585; DataFolder = $data } } | ConvertTo-Json | Set-Content $settings -Encoding UTF8
}
if (-not (Get-Service TaskHawkServer -ErrorAction SilentlyContinue)) {
    sc.exe create TaskHawkServer binPath= "`"$dest\TaskHawkServer.exe`"" start= delayed-auto DisplayName= "TaskHawk Server" | Out-Null
    sc.exe description TaskHawkServer "Sync server for the TaskHawk to-do list (web panel on port 8585)." | Out-Null
}
# Restart it if it stops unexpectedly (and when restarted from the web panel)
sc.exe failure TaskHawkServer reset= 86400 actions= restart/3000/restart/3000/restart/10000 | Out-Null
sc.exe failureflag TaskHawkServer 1 | Out-Null
if (-not (Get-NetFirewallRule -DisplayName 'TaskHawk Server' -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName 'TaskHawk Server' -Direction Inbound -Protocol TCP -LocalPort 8585 -Action Allow -Profile Private,Domain | Out-Null
}
Start-Service TaskHawkServer
Write-Host "TaskHawk Server is installed and running. Opening the web panel..."
Start-Process 'http://localhost:8585'
