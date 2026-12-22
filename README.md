# ShadowAI Hub

One place to list AI tools, block their sites on company devices, and see which AI apps are running.

## Run

Needs the .NET 10 SDK.

    cd src/ShadowAI.Hub
    dotnet run

Open http://localhost:5100 and set the admin password (12 characters or more).

## What works now

- Overview of what needs a decision, and a board to move tools between Needs review, Approved and Blocked
- Windows and Linux agents: block Blocked tools' domains in Edge, Chrome and Firefox (and Chromium on Linux), report watched apps that are running
- Devices page: download the agent, see which devices are online, remove a device
- Activity page: visits to listed AI sites and AI apps found running, with the user and the device
- Users page: block or allow a tool for one person (Windows)
- 5 device limit
- Admin sign in

Not covered yet: attempts to open a blocked site, private windows, stopping apps (they are reported only), other browsers, blocking installs, tools run through Node or Python, DNS log import, departments, licenses, agent updates.

## Connect agents

Run these on the hub computer. On Windows use PowerShell, not WSL, so other machines can reach it.
A Linux hub works too: do steps 1 and 4, build the agents you need, and open TCP port 5443 if it has a firewall.

1. Create `src/ShadowAI.Hub/appsettings.Local.json`:

        { "AgentPort": 5443 }

2. Build the agent, from the repo folder:

        dotnet publish src/ShadowAI.Agent -c Release -r win-x64 --self-contained -o agent-build

3. Allow the port, in an administrator PowerShell:

        New-NetFirewallRule -DisplayName "ShadowAI agents" -Direction Inbound -Protocol TCP -LocalPort 5443 -Profile Domain,Private -Action Allow

4. Start the hub, open Devices, and download the agent. The download works for 24 hours.

On each device, unzip it and run in an administrator PowerShell, from that folder:

    powershell -ExecutionPolicy Bypass -File .\install.ps1

Then delete the download. To remove: `powershell -ExecutionPolicy Bypass -File "C:\Program Files\ShadowAI Agent\uninstall.ps1"`

| Task | Command (administrator PowerShell) |
| --- | --- |
| Status | `Get-Service ShadowAIAgent` |
| Stop, start | `Stop-Service ShadowAIAgent`, `Start-Service ShadowAIAgent` |
| Logs | Event Viewer, Windows Logs, Application |

Stopping the service leaves the current blocks in place. Uninstalling lifts them.

To check it works: the device appears under Devices within a minute. Mark ChatGPT Blocked, wait 2 minutes,
restart Edge and open chatgpt.com.

A `git pull` updates the hub only. To update agents, build again, download again and rerun the install script.

Agents find the hub by its computer name. Set `AgentHost` in `appsettings.Local.json` to use another name.
The exe is not code signed yet, so Windows or antivirus may warn about it.

## Linux devices

Build once, in the repo folder, then download **for Linux** from Devices:

    dotnet publish src/ShadowAI.Agent -c Release -r linux-x64 --self-contained -o agent-build-linux

Needs a 64-bit Intel or AMD machine with systemd. On the device:

    unzip ShadowAI-Agent-Linux.zip -d shadowai-agent
    sudo sh shadowai-agent/install.sh

| Task | Command |
| --- | --- |
| Status | `systemctl status shadowai-agent` |
| Logs | `journalctl -u shadowai-agent` |
| Stop, start | `sudo systemctl stop shadowai-agent`, `sudo systemctl start shadowai-agent` |
| Remove | `sudo sh /opt/shadowai-agent/uninstall.sh` |

The agent writes `shadowai.json` into each browser's managed policy folder. If another policy file
also sets `URLBlocklist`, the browser uses only one of the two lists. For Firefox it adds to
`/etc/firefox/policies/policies.json` and keeps what is already there. That file hides any `policies.json` in
Firefox's own install folder. Snap or Flatpak browsers may not read these folders.
Firefox reads its policy only when it starts, so until a restart only the hosts file applies there. If the device cannot resolve the hub's computer
name, set `AgentHost` to the hub's IP address and download again.

## How blocking works

Two layers, both set by the agent and checked every minute:

1. **Browser policy** in Edge, Chrome and Firefox. Covers a site and all its subdomains.
2. **The hosts file.** Covers every other browser and app, without a restart. It has no wildcards, so it blocks
   only the exact sites on the list and their `www` names. Add subdomains such as `api.example.com` to the tool.

Both need root or administrator rights to change. If someone changes them anyway, the agent puts them back
within a minute, also while the hub is off, and lists it under Activity as "Block put back".

What still gets around it:

- **Someone with sudo or administrator rights** can stop or uninstall the agent. The device then shows as Offline.
  Do not give staff those rights on devices you want to enforce.
- **A VPN or proxy** in a browser the policy does not cover.
- **Another device**, such as a phone. Block the same sites on the firewall for that.

With user rules on a Windows device, the hosts file holds only what is blocked for everyone there.
Some antivirus programs warn when the hosts file changes.

## Website visits

The agent reads browser history (Edge, Chrome, Brave, Chromium, Firefox) once a minute and reports only visits to
sites on the tool list: the listed domain, the browser, the user and the time. Page addresses, other sites
and anything from before the agent was installed stay on the device. Visits synced from a person's other
devices are skipped, except in Firefox, which does not mark them. Browsers keep no history for private windows or blocked pages, so those are not seen.

Tell staff that AI use is logged by user name before you turn this on. Some states require notice.

## User rules

A rule under Users overrides the company status for one person. It applies in Edge, Chrome and Firefox on
Windows, within a minute or two while that person is signed in. Firefox needs a restart. The first time someone signs in to a device with
user rules, sites are open until that first check.

If Group Policy sets `URLBlocklist` (or `WebsiteFilter` for Firefox) for the computer, browsers ignore lists for single users. The agent then
applies the company setting to everyone and says so under Devices. Linux works the same way, since its
browsers take one list for the whole device.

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
2. Departments, per-department status and logging exemptions
3. Block app installs (AppLocker or App Control)
4. Code signing and agent updates
5. Signed license file
