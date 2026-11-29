#!/usr/bin/env bash
# Removes TaskHawk Server. Your data in /var/lib/taskhawk-server is kept unless you add --delete-data.
#   sudo taskhawk-server-uninstall  (or sudo ./uninstall.sh from the download)
#   sudo ./uninstall.sh                 remove the server, keep the data
#   sudo ./uninstall.sh --delete-data   remove the server and every account and synced record on it
set -euo pipefail
if [ "$(id -u)" -ne 0 ]; then echo "Run this with sudo: sudo ./uninstall.sh"; exit 1; fi
purge=false
[ "${1:-}" = "--delete-data" ] && purge=true
systemctl disable --now taskhawk-server 2>/dev/null || true
rm -f /etc/systemd/system/taskhawk-server.service
systemctl daemon-reload
rm -rf /opt/taskhawk-server
rm -f /usr/local/sbin/taskhawk-server-uninstall
if $purge; then
  rm -rf /var/lib/taskhawk-server
  userdel taskhawk 2>/dev/null || true
  echo "TaskHawk Server and its data were removed."
else
  echo "TaskHawk Server removed. Data kept in /var/lib/taskhawk-server (run with --delete-data to remove it too)."
fi
