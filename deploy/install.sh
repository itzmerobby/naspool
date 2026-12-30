#!/bin/bash
# Installs or updates naspool on a 32-bit ARM Linux box. Safe to run again.
# deploy/linux-arm.ps1 uploads this next to app/ and stop.sh, then runs:  sudo bash install.sh
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
app=/opt/naspool
data=/var/lib/naspool
config=$data/naspool.json
drives=/mnt/naspool
unit=/etc/systemd/system/naspool.service

die() { echo "install: $*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || die "run as root: sudo bash $0"
[ "$(dpkg --print-architecture)" = armhf ] || die "this build is for 32-bit ARM (armhf) only"
[ -f "$here/app/naspool" ] && [ -f "$here/app/naspoold" ] || die "no build found in $here/app"
[ -f "$here/stop.sh" ] || die "stop.sh not found next to install.sh"

# .NET needs ICU.
if ! ldconfig -p | grep libicuuc >/dev/null; then   # not grep -q: with pipefail it can fail spuriously
    apt-get update
    apt-get install -y libicu-dev
fi

# If /etc/ob/start already launches naspool or naspoold, ob owns the process; a second service would fight over the port.
use_ob=no
if grep -Eqs '^[^#]*naspool' /etc/ob/start; then use_ob=yes; fi

# Stop whatever is running before replacing the program.
if [ -f "$unit" ]; then systemctl stop naspool || true; fi
sh "$here/stop.sh"

id naspool >/dev/null 2>&1 || useradd --system --no-create-home --shell /usr/sbin/nologin naspool

install -d -m 755 "$app" "$app/deploy" "$drives"
cp -a --remove-destination "$here/app/." "$app/"
chown -R root:root "$app"
chmod -R u=rwX,go=rX "$app"
chmod 755 "$app/naspool" "$app/naspoold"
install -m 755 "$here/stop.sh" "$app/deploy/stop.sh"

# Config and catalog. An existing config is never overwritten.
install -d -o naspool -g naspool -m 750 "$data"
if [ ! -f "$config" ]; then
    password=$(head -c 18 /dev/urandom | base64 | tr -dc 'A-Za-z0-9')
    cat > "$config" <<JSON
{
  "ScanPaths": [ "$drives/*" ],
  "Listen": "http://0.0.0.0:8080",
  "Username": "nas",
  "Password": "$password",
  "AllowSpillover": true
}
JSON
    echo
    echo "Created $config"
    echo "  username: nas"
    echo "  password: $password"
    echo
fi
chown -R naspool:naspool "$data"
chmod 600 "$config"

# After a reinstall the naspool user may have a new ID: give it back its own folder on each drive.
for dir in "$drives"/*/.naspool; do
    if [ -d "$dir" ]; then chown -R naspool:naspool "$dir"; fi
done

# The client. It replaces the wrapper script that older installs put here.
ln -sfn "$app/naspool" /usr/local/bin/naspool

# Folder for the command socket, recreated at every boot.
echo "d /run/naspool 0750 naspool naspool -" > /etc/tmpfiles.d/naspool.conf
systemd-tmpfiles --create /etc/tmpfiles.d/naspool.conf

if [ "$use_ob" = yes ]; then
    echo "/etc/ob/start launches naspool, so no naspool.service is installed."
    grep -Eq '^[^#]*naspoold' /etc/ob/start || die "edit /etc/ob/start to launch $app/naspoold instead of $app/naspool, then run this again"
    grep -qs -- "$config" /etc/ob/start || echo "WARNING: /etc/ob/start does not mention $config. Check which config it uses."
    if [ -f "$unit" ]; then systemctl disable naspool; rm "$unit"; systemctl daemon-reload; fi
    systemctl restart ob
else
    cat > "$unit" <<UNIT
[Unit]
Description=naspool storage server
After=network-online.target local-fs.target
Wants=network-online.target

[Service]
User=naspool
ExecStart=$app/naspoold --config $config
KillSignal=SIGINT
Restart=on-failure
RestartSec=5

[Install]
WantedBy=multi-user.target
UNIT
    systemctl daemon-reload
    systemctl enable naspool
    systemctl restart naspool
fi

# A crash at startup can take a few seconds to show.
echo "Waiting for naspool to start..."
sleep 5
running=no
for proc in /proc/[0-9]*; do
    if [ "$(readlink "$proc/exe" 2>/dev/null)" = "$app/naspoold" ]; then running=yes; fi
done
restarts=0
if [ "$use_ob" = no ]; then restarts=$(systemctl show naspool -p NRestarts --value); fi
if [ "$running" = no ] || [ "$restarts" != 0 ]; then
    log=naspool
    if [ "$use_ob" = yes ]; then log=ob; fi
    journalctl -u "$log" -n 30 --no-pager >&2 || true
    die "naspoold did not stay running (log above)"
fi

echo "naspoold is running."
echo "Add each mounted drive once:  chown naspool:naspool $drives/1 && sudo naspool device add $drives/1 --label disk1"
