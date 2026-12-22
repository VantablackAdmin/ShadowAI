#!/bin/sh
set -u
[ "$(id -u)" -eq 0 ] || { echo "Run with sudo."; exit 1; }
systemctl disable --now shadowai-agent 2>/dev/null
# Lifts the blocks before the program goes away.
/opt/shadowai-agent/ShadowAI.Agent --remove-policy
rm -f /etc/systemd/system/shadowai-agent.service
systemctl daemon-reload
rm -rf /opt/shadowai-agent /var/lib/shadowai-agent
echo "ShadowAI Agent is removed. Remove the device in the hub to free its slot."
