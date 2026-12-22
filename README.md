# ShadowAI Hub

One place to list AI tools, decide what is allowed, and see who reaches them.

## Run

Needs the .NET 10 SDK.

    cd src/ShadowAI.Hub
    dotnet run

Open http://localhost:5100 and set the admin password (12 characters or more).

## What works now

- AI tool list with Review, Approved and Blocked
- Windows agent: blocks Blocked tools' domains in Edge and Chrome, reports watched apps that are running
- Devices page: download the agent, see activity, remove a device
- 5 device limit
- Admin sign in

Not covered yet: Firefox and other browsers, blocking installs, tools run through Node or Python,
DNS log import, departments, licenses, agent updates.

## Connect agents

Run these on the hub computer, in Windows (not WSL, so other machines can reach it).

1. Create `src/ShadowAI.Hub/appsettings.Local.json`:

        { "AgentPort": 5443 }

2. Build the agent, from the repo folder:

        dotnet publish src/ShadowAI.Agent -c Release -r win-x64 --self-contained -o agent-build

3. Allow the port, in an administrator PowerShell:

        New-NetFirewallRule -DisplayName "ShadowAI agents" -Direction Inbound -Protocol TCP -LocalPort 5443 -Action Allow

4. Start the hub, open Devices, and download the agent. The download works for 24 hours.

On each device, unzip it and run in an administrator PowerShell, from that folder:

    powershell -ExecutionPolicy Bypass -File .\install.ps1

Then delete the download. To remove: `powershell -ExecutionPolicy Bypass -File "C:\Program Files\ShadowAI Agent\uninstall.ps1"`

Agents find the hub by its computer name. Set `AgentHost` in `appsettings.Local.json` to use another name.
The exe is not code signed yet, so Windows or antivirus may warn about it.

## Network

The admin pages listen on localhost only. The agent port answers agents and nothing else, over HTTPS.
Agents accept only the hub's own certificate. Each device has its own key.

## Data

JSON files in your local app data folder, under `ShadowAIHub`. Set `DataDirectory` to move it.
To reset the password, stop the hub and delete `admin.json`.

## Tests

    dotnet run --project tests/ShadowAI.Tests

## Next

1. DNS log file import
2. Departments, users, per-department status and logging exemptions
3. Block app installs (AppLocker or App Control)
4. Code signing and agent updates
5. Signed license file
6. Linux agent
