# ShadowAI Hub

One place to list AI tools, decide what is allowed, and (next) see who reaches them.

## Run

Needs the .NET 10 SDK.

    cd src/ShadowAI.Hub
    dotnet run

Open http://localhost:5100 and set the admin password (12 characters or more).

## What works now

- AI tool list: add, edit, remove
- Status per tool: Review (default), Approved, Blocked
- Domains and install signatures per tool
- Admin sign in

Nothing is detected or blocked yet.

## Network

The hub listens on localhost only. Requests from other machines are refused unless they use HTTPS.
Do not expose it until agents have their own keys.

## Data

`tools.json` and `admin.json` in your local app data folder, under `ShadowAIHub`.
Set `DataDirectory` to move it. To reset the password, stop the hub and delete `admin.json`.

## Tests

    dotnet run --project tests/ShadowAI.Tests

## Next

1. Event store and DNS log file import (`ToolStore.Match` already maps a host to a tool)
2. Departments, users, per-department status and logging exemptions
3. Automated network collector
4. Windows agent, then Linux, with per-device keys
5. Signed license file and the 5 device limit
