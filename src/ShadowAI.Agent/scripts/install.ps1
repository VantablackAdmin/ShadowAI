# Run from the unzipped folder in an administrator PowerShell window.
#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$name = 'ShadowAIAgent'
$app = Join-Path $env:ProgramFiles 'ShadowAI Agent'
$data = Join-Path $env:ProgramData 'ShadowAI Agent'

if (Get-Service $name -ErrorAction SilentlyContinue) { Stop-Service $name -Force }

New-Item -ItemType Directory -Force $app, $data | Out-Null
# Only Windows itself and administrators may read the settings and the device key.
icacls $data /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'ShadowAI.Agent.exe'), (Join-Path $PSScriptRoot 'uninstall.ps1'), (Join-Path $PSScriptRoot 'e_sqlite3.dll') $app -Force
Copy-Item (Join-Path $PSScriptRoot 'agent.json') $data -Force
# A new package means enroll again, which keeps this machine's slot.
Remove-Item (Join-Path $data 'state.json.tmp') -ErrorAction SilentlyContinue
$state = Join-Path $data 'state.json'
if (Test-Path $state) {
    # Changed as plain text. Going through ConvertTo-Json can cut nested lists short and damage names with accents.
    $text = [IO.File]::ReadAllText($state)
    $text = $text -replace '"DeviceId":"[^"]*"', '"DeviceId":""' -replace '"DeviceKey":"[^"]*"', '"DeviceKey":""'
    [IO.File]::WriteAllText($state, $text)
}

if (-not (Get-Service $name -ErrorAction SilentlyContinue)) {
    New-Service -Name $name -DisplayName 'ShadowAI Agent' -StartupType Automatic `
        -BinaryPathName "`"$app\ShadowAI.Agent.exe`"" | Out-Null
}
# Starts it again after a crash or an update.
sc.exe failure $name reset= 86400 actions= restart/5000 | Out-Null
Start-Service $name
Write-Host 'ShadowAI Agent is installed and running.'
