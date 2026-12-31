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
watcher_unit=/etc/systemd/system/naspool-watcherd.service

die() { echo "install: $*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || die "run as root: sudo bash $0"
[ "$(dpkg --print-architecture)" = armhf ] || die "this build is for 32-bit ARM (armhf) only"
[ -f "$here/app/naspool" ] && [ -f "$here/app/naspoold" ] && [ -f "$here/app/naspool-watcherd" ] || die "no build found in $here/app"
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
systemctl stop naspool-watcherd || true
if [ -f "$unit" ]; then systemctl stop naspool || true; fi
sh "$here/stop.sh"

id naspool >/dev/null 2>&1 || useradd --system --no-create-home --shell /usr/sbin/nologin naspool

install -d -m 755 "$app" "$app/deploy" "$drives"
cp -a --remove-destination "$here/app/." "$app/"
chown -R root:root "$app"
chmod -R u=rwX,go=rX "$app"
chmod 755 "$app/naspool" "$app/naspoold" "$app/naspool-watcherd"
install -m 755 "$here/stop.sh" "$app/deploy/stop.sh"

# Config and catalog. An existing config is never overwritten.
install -d -o naspool -g naspool -m 750 "$data"
if [ ! -f "$config" ]; then
    password=$(head -c 18 /dev/urandom | base64 | tr -dc 'A-Za-z0-9')
    cat > "$config" <<JSON
{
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

# NISP socket lives directly at /run/naspool.sock; let the naspool user create it in /run.
# Keep the /run/naspool directory used by older installs.
cat > /etc/tmpfiles.d/naspool.conf <<EOF
d /run/naspool 0750 naspool naspool -
m /run 0775 root naspool -
EOF
systemd-tmpfiles --create /etc/tmpfiles.d/naspool.conf

# udevadm monitor needs root. The watcher talks to naspoold over the NISP socket.
cat > "$watcher_unit" <<UNIT
[Unit]
Description=naspool storage watcher
After=naspool.service
Requires=naspool.service

[Service]
User=root
ExecStart=$app/naspool-watcherd
KillSignal=SIGINT
Restart=on-failure
RestartSec=5

[Install]
WantedBy=multi-user.target
UNIT

if [ "$use_ob" = yes ]; then
    echo "/etc/ob/start launches naspool, so no naspool.service is installed."
    grep -Eq '^[^#]*naspoold' /etc/ob/start || die "edit /etc/ob/start to launch $app/naspoold instead of $app/naspool, then run this again"
    grep -qs -- "$config" /etc/ob/start || echo "WARNING: /etc/ob/start does not mention $config. Check which config it uses."
    if [ -f "$unit" ]; then systemctl disable naspool; rm "$unit"; systemctl daemon-reload; fi
    systemctl restart ob
    systemctl daemon-reload
    systemctl enable naspool-watcherd
    systemctl restart naspool-watcherd
else
    cat > "$unit" <<UNIT
[Unit]
Description=naspool storage server
After=network-online.target local-fs.target
Wants=network-online.target

[Service]
User=naspool
AmbientCapabilities=CAP_NET_BIND_SERVICE
CapabilityBoundingSet=CAP_NET_BIND_SERVICE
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
    systemctl enable naspool-watcherd
    systemctl restart naspool-watcherd
fi

# A crash at startup can take a few seconds to show.
echo "Waiting for naspool to start..."
sleep 5
running=no
watching=no
for proc in /proc/[0-9]*; do
    exe=$(readlink "$proc/exe" 2>/dev/null) || continue
    if [ "$exe" = "$app/naspoold" ]; then running=yes; fi
    if [ "$exe" = "$app/naspool-watcherd" ]; then watching=yes; fi
done
restarts=0
if [ "$use_ob" = no ]; then restarts=$(systemctl show naspool -p NRestarts --value); fi
if [ "$running" = no ] || [ "$restarts" != 0 ]; then
    log=naspool
    if [ "$use_ob" = yes ]; then log=ob; fi
    journalctl -u "$log" -n 30 --no-pager >&2 || true
    die "naspoold did not stay running (log above)"
fi
if [ "$watching" = no ]; then
    journalctl -u naspool-watcherd -n 30 --no-pager >&2 || true
    die "naspool-watcherd did not stay running (log above)"
fi

echo "naspoold and naspool-watcherd are running."
echo "Add each mounted drive once:  chown naspool:naspool $drives/1 && sudo naspool device add $drives/1 --label disk1"
