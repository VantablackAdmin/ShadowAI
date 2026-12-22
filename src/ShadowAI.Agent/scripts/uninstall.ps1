#Requires -RunAsAdministrator
$name = 'ShadowAIAgent'
$app = Join-Path $env:ProgramFiles 'ShadowAI Agent'
Stop-Service $name -Force -ErrorAction SilentlyContinue
& "$app\ShadowAI.Agent.exe" --remove-policy | Out-Default
sc.exe delete $name | Out-Null
Set-Location $env:TEMP
Remove-Item $app, (Join-Path $env:ProgramData 'ShadowAI Agent') -Recurse -Force
Write-Host 'ShadowAI Agent is removed. Remove the device in the hub to free its slot.'
