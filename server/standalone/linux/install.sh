#!/usr/bin/env bash
# Installs TaskHawk Server as a systemd service:  sudo ./install.sh
# Program: /opt/taskhawk-server   Data: /var/lib/taskhawk-server   Port: 8585
set -euo pipefail
if [ "$(id -u)" -ne 0 ]; then echo "Run this with sudo: sudo ./install.sh"; exit 1; fi
here="$(cd "$(dirname "$0")" && pwd)"

id taskhawk >/dev/null 2>&1 || useradd --system --home /var/lib/taskhawk-server --shell /usr/sbin/nologin taskhawk
mkdir -p /opt/taskhawk-server /var/lib/taskhawk-server
systemctl stop taskhawk-server 2>/dev/null || true
cp -r "$here/TaskHawkServer" "$here/wwwroot" /opt/taskhawk-server/
[ -f /opt/taskhawk-server/appsettings.json ] || cp "$here/appsettings.json" /opt/taskhawk-server/
chmod +x /opt/taskhawk-server/TaskHawkServer
chown -R taskhawk:taskhawk /var/lib/taskhawk-server
cp "$here/taskhawk-server.service" /etc/systemd/system/
install -m 755 "$here/uninstall.sh" /usr/local/sbin/taskhawk-server-uninstall
systemctl daemon-reload
systemctl enable --now taskhawk-server

ip=$(hostname -I 2>/dev/null | awk '{print $1}')
echo
echo "TaskHawk Server is running."
echo "  Web panel:  http://${ip:-localhost}:8585"
echo "  Status:     systemctl status taskhawk-server"
echo "  Logs:       journalctl -u taskhawk-server -f"
echo "  Uninstall:  sudo taskhawk-server-uninstall   (add --delete-data to remove the data too)"
echo "If a firewall is on, allow port 8585 (for example: sudo ufw allow 8585/tcp)."
