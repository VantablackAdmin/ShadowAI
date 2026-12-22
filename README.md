# ShadowAI Hub

One place to list AI tools, block their sites on company devices, and see which AI apps are running.

## Run

Needs the .NET 10 SDK.

    cd src/ShadowAI.Hub
    dotnet run

Open http://localhost:5100 and set the admin password (12 characters or more).

### As a service on Linux

    ./hub.sh

Builds the hub and both agents, installs the hub in `/opt/shadowai-hub` and starts it on every boot. Run it as your
own user, without sudo. It uses the same data as `dotnet run`, so your devices stay connected. It turns the agent
port on if you have no `appsettings.Local.json` yet.

| Task | Command |
| --- | --- |
| Update | `git pull && ./hub.sh`, then **Update agent** on the Devices page |
| Status, logs | `systemctl status shadowai-hub`, `journalctl -u shadowai-hub` |
| Stop, start | `sudo systemctl stop shadowai-hub`, `sudo systemctl start shadowai-hub` |
| Remove, keep data | `./hub.sh remove` |

Stop a hub you started with `dotnet run` first. A Windows service is not made yet.

## What works now

- Overview of what needs a decision, and a board to move tools between Needs review, Approved and Blocked
- Finds AI tools nobody listed, and puts them in Needs review
- Windows and Linux agents: block Blocked tools' domains in Edge, Chrome and Firefox (and Chromium on Linux), report watched apps that are running
- Devices page: download the agent, update it from the hub, see which devices are online, remove a device
- Activity page: a log for each person with visits to listed AI sites and AI apps found running, exported as CSV
- Admin log: who approved, blocked, exported or removed what, exported as CSV
- Users page: block or allow a tool for one person (Windows)
- 5 device limit
- Daily backups, an encrypted copy to keep elsewhere, and restore
- Admin sign in

Not covered yet: attempts to open a blocked site, private windows, stopping apps (they are reported only), other browsers, blocking installs, DNS log import, departments, licenses.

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

See "Update agents" for new versions.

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

## Finding new AI tools

The first time someone uses an AI tool that is not on your list, it joins Needs review on its own.

- **New** is one of about 100 tools in the built-in catalog, `src/ShadowAI.Hub/Data/catalog.json`. Add to that file
  to know more of them. Agents pick it up from the hub, so they need no update.
- **Looks like AI** is a site on no list whose address points to AI: it ends in `.ai`, or has a word such as `gpt`,
  `llm`, `chatbot` or `copilot`. This is a guess and will sometimes be wrong.

Press **Ignore** for anything that does not matter. Removing a tool does the same. Ignored ones are at the bottom
of Tools, where you can watch them again.

An AI tool with an ordinary name that is not in the catalog is not found, and neither are AI features inside
other products, such as an assistant in an office suite.

Command line tools that run inside Node or Python, such as Codex, Gemini CLI or Aider, are found by the script or
package folder they start from. The agent reads the command line on the device to find that script and sends only
the script's path. The rest can hold prompts and keys, so it is never kept or sent. `packages` in the catalog
lists the npm and Python packages.

## Admin log

Activity has an **Admin log** with sign ins, failed sign ins, every change to a tool, rule or device, opened and
exported logs, agent downloads, backups and restores. Opening the same person's log is noted once an hour. There
is one admin account, so it shows the address a person came from and not their name.

It is `audit.jsonl` in the data folder. The hub only adds to it, and a restore keeps the entries of both. Someone
who can open that folder can still change the file, so export it regularly if you need it as evidence.

## Update agents

1. `git pull`, then run the `dotnet publish` line for each system you use.
2. Restart the hub, open Devices and press **Update agent** or **Update all**.

Each agent downloads the new build from the hub over its pinned connection and checks its hash. The new build
then has to start, open its files and reach the hub before it replaces the old one. If it fails, the old agent
keeps running and Devices shows why. Devices that are off update when they come back.

Agents from before this feature need one last install by hand. The service file and install script are not
part of an update.

## Logs and exports

Everyone gets a log of their own under Activity the first time AI use shows up. **Export** saves one person's
log as a CSV file, and a person's page can limit it to a range of dates. Reports about a device itself, such as
a block that was put back, are under "Device reports".

People are told apart by account name, so `PC1\ann` and `CORP\ann` are two logs. The hub keeps the latest
100,000 entries. Exports name people and what they used, so store them accordingly.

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
AI sites (your list, the catalog and addresses that look like AI): the domain, the browser, the user and the time. Page addresses, other sites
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

## Backup

The hub makes a backup every day in `backups/` in the data folder and keeps the last 14. Set `BackupDirectory` to
put them elsewhere. As a service the hub may write only to its data folder, so also add the other folder to
`ReadWritePaths` in the service with `sudo systemctl edit shadowai-hub`. Automatic backups are not encrypted.

**Download backup** on the Backup page gives one encrypted file (AES-GCM, key from your passphrase). Keep it on
another machine. To move the hub or recover it: install it, set any password, restore the file, and sign in with
the password from the backup. Agents reconnect if the hub has the same name and port as before.

A restore goes in when the hub restarts. The files it replaces stay in `before-restore-...` in the data folder.

## Tests

    dotnet run --project tests/ShadowAI.Tests

## Next

1. DNS log file import
2. Departments, per-department status and logging exemptions
3. Block app installs (AppLocker or App Control)
4. Code signing
5. Signed license file
