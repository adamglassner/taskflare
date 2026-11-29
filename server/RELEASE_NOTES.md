Your own sync server for TaskHawk: keeps your tasks and lists the same on every PC you use, with an account for each person and a web panel to run it. Data is end-to-end encrypted: devices lock it with your password before sending, so the server can't read it. See [server/README.md](https://github.com/adamglassner/taskflare/blob/main/server/README.md) for setup.

**Downloads**

- **TaskHawkServer-<version>-Setup.exe**: Windows installer. Installs a Windows service, can open the firewall for your home network, and opens the web panel.
- **TaskHawkServer-<version>-win-x64.zip**: Windows without installing. Run `Start-TaskHawk-Server.cmd`.
- **TaskHawkServer-<version>-linux-x64.tar.gz** / **linux-arm64.tar.gz**: Linux and Raspberry Pi. `sudo ./install.sh` sets up a systemd service.
- **Docker**: `docker run -d --name taskhawk --restart unless-stopped -p 8585:8585 -v taskhawk-data:/data ghcr.io/adamglassner/taskhawk-server:latest`

Then open `http://<server>:8585` to create the admin account, and make an invite for each person (or turn on open sign-up).

**What's new in 1.0.0**

- First release. Accounts with invites or open sign-up, end-to-end encrypted sync of tasks and lists, recovery keys, a web panel (overview, users, devices, invites, settings, logs, backup, stop and restart), Windows service, Linux systemd service and Docker image for x64 and ARM64. Needs TaskHawk 1.2.0 or later.
