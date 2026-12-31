#!/bin/sh
set -eu

# naspool is what older installs ran as the server.
server=/opt/naspool/naspoold
old=/opt/naspool/naspool
watcher=/opt/naspool/naspool-watcherd
timeout=30
pids=""

for proc in /proc/[0-9]*; do
    pid=${proc#/proc/}
    exe=$(readlink "$proc/exe" 2>/dev/null) || continue
    case "$exe" in
        "$server"|"$server (deleted)"|"$old"|"$old (deleted)"|"$watcher"|"$watcher (deleted)") pids="$pids $pid" ;;
    esac
done

if [ -z "$pids" ]; then
    echo "naspool is not running"
    exit 0
fi

for pid in $pids; do
    if kill -0 "$pid" 2>/dev/null; then
        echo "Stopping naspool (pid $pid)"
        kill -TERM "$pid"
    fi
done

elapsed=0
while [ "$elapsed" -lt "$timeout" ]; do
    running=""
    for pid in $pids; do
        exe=$(readlink "/proc/$pid/exe" 2>/dev/null) || continue
        case "$exe" in
            "$server"|"$server (deleted)"|"$old"|"$old (deleted)"|"$watcher"|"$watcher (deleted)") running="$running $pid" ;;
        esac
    done
    if [ -z "$running" ]; then
        echo "naspool stopped"
        exit 0
    fi
    sleep 1
    elapsed=$((elapsed + 1))
done

echo "Timed out waiting for naspool to stop (pid(s):$running)" >&2
exit 1
