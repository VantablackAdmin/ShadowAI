#!/bin/sh
# Run from the unzipped folder: sudo sh install.sh
set -eu
[ "$(id -u)" -eq 0 ] || { echo "Run with sudo."; exit 1; }
here=$(cd "$(dirname "$0")" && pwd)
app=/opt/shadowai-agent
data=/var/lib/shadowai-agent

systemctl stop shadowai-agent 2>/dev/null || true
install -d -m 755 "$app"
# Only root may read the settings and the device key.
install -d -m 700 "$data"
install -m 755 "$here/ShadowAI.Agent" "$here/uninstall.sh" "$app/"
install -m 644 "$here/libe_sqlite3.so" "$app/"
install -m 600 "$here/agent.json" "$data/"
# A new package means enroll again, which keeps this machine's slot.
if [ -f "$data/state.json" ]; then
    sed -i 's/"DeviceId":"[^"]*"/"DeviceId":""/; s/"DeviceKey":"[^"]*"/"DeviceKey":""/' "$data/state.json"
fi

cat > /etc/systemd/system/shadowai-agent.service <<UNIT
[Unit]
Description=ShadowAI Agent
After=network-online.target
Wants=network-online.target

[Service]
Type=notify
ExecStart=$app/ShadowAI.Agent
Environment=DOTNET_BUNDLE_EXTRACT_BASE_DIR=$data/bundle
Restart=always
RestartSec=60

[Install]
WantedBy=multi-user.target
UNIT

systemctl daemon-reload
systemctl enable --now shadowai-agent
echo "ShadowAI Agent is installed and running."
