#!/bin/bash
# Installs the hub as a service that starts on boot. Run it again after a git pull to update.
#   ./hub.sh           install or update
#   ./hub.sh remove    remove the service, keep the data
# Run it as yourself, not with sudo. It asks for sudo when it needs it.
set -euo pipefail
cd "$(dirname "$0")"
app=/opt/shadowai-hub
unit=/etc/systemd/system/shadowai-hub.service
data="${XDG_DATA_HOME:-$HOME/.local/share}/ShadowAIHub"

[ "$(id -u)" -ne 0 ] || { echo "Run this as your own user, without sudo."; exit 1; }

if [ "${1:-}" = remove ]; then
    sudo systemctl disable --now shadowai-hub || true
    sudo rm -rf "$unit" "$app"
    sudo systemctl daemon-reload
    echo "The hub is removed. Its data is still in $data"
    exit 0
fi

case "$(uname -m)" in
    x86_64) rid=linux-x64 ;;
    aarch64) rid=linux-arm64 ;;
    *) echo "This machine type is not supported: $(uname -m)"; exit 1 ;;
esac

settings=src/ShadowAI.Hub/appsettings.Local.json
[ -f "$settings" ] || echo '{ "AgentPort": 5443 }' > "$settings"

# Build everything first, so a failed build leaves the running hub alone.
build=$(mktemp -d)
trap 'rm -rf "$build"' EXIT
echo "Building the hub and both agents. This takes a few minutes."
dotnet publish src/ShadowAI.Hub -c Release -r "$rid" --self-contained -o "$build/hub" -v quiet --nologo
dotnet publish src/ShadowAI.Agent -c Release -r linux-x64 --self-contained -o "$build/hub/agent-build-linux" -v quiet --nologo
dotnet publish src/ShadowAI.Agent -c Release -r win-x64 --self-contained -o "$build/hub/agent-build" -v quiet --nologo
cp "$settings" "$build/hub/"

sudo systemctl stop shadowai-hub 2>/dev/null || true
if (exec 3<>/dev/tcp/127.0.0.1/5100) 2>/dev/null; then
    echo "Port 5100 is in use, most likely by a hub you started with dotnet run. Stop it with Ctrl+C and run this again."
    sudo systemctl start shadowai-hub 2>/dev/null || true
    exit 1
fi

mkdir -p "$data"
chmod 700 "$data"
sudo rm -rf "$app"
sudo mkdir -p "$app"
sudo cp -r "$build/hub/." "$app/"
sudo chown -R root:root "$app"
sudo chmod -R a+rX "$app"

sudo tee "$unit" > /dev/null <<UNIT
[Unit]
Description=ShadowAI Hub
After=network-online.target
Wants=network-online.target

[Service]
Type=notify
User=$(id -un)
WorkingDirectory=$app
ExecStart=$app/ShadowAI.Hub
Environment="DataDirectory=$data"
Environment="AgentDirectory=$app/agent-build"
Restart=always
RestartSec=5
# The hub can write to its data folder and nowhere else.
NoNewPrivileges=true
ProtectSystem=strict
PrivateTmp=true
ReadWritePaths="$data"

[Install]
WantedBy=multi-user.target
UNIT

sudo systemctl daemon-reload
sudo systemctl enable --now shadowai-hub
echo "The hub is running and starts on boot: http://localhost:5100"
