set -eu
stage=$1
app=/opt/p2pmessenger
unit=/etc/systemd/system/p2pmessenger-bootstrap.service
service=p2pmessenger-bootstrap.service
exec 9>>/run/fuse-relay-install.lock
flock -w 15 9 || exit 43
if [ -e "$app" ] || [ -L "$app" ]; then
    # A retry may finish only a matching installation made by this installer.
    [ ! -L "$app" ] && [ -f "$app/.fuse-installer-v1" ] &&
        cmp -s "$stage/config.json" "$app/config.json" &&
        cmp -s "$stage/unit" "$app/unit" || exit 41
else
    for state in /var/lib/p2pm-bootstrap /var/lib/private/p2pm-bootstrap; do
        [ ! -e "$state" ] && [ ! -L "$state" ] || exit 41
    done
    [ ! -e "$unit" ] && [ ! -L "$unit" ] &&
        [ "$(systemctl show "$service" -p LoadState --value)" = not-found ] || exit 41
    fresh=$(mktemp -d /opt/.fuse-relay.XXXXXXXX)
    trap 'rm -f -- "$fresh/bootstrap-node" "$fresh/config.json" "$fresh/unit" "$fresh/.fuse-installer-v1"; rmdir "$fresh" 2>/dev/null || :' EXIT
    install -m 0755 "$stage/bootstrap-node" "$fresh/bootstrap-node"
    install -m 0644 "$stage/config.json" "$fresh/config.json"
    install -m 0644 "$stage/unit" "$fresh/unit"
    touch "$fresh/.fuse-installer-v1"
    chmod 0755 "$fresh"
    mv -T "$fresh" "$app"
    trap - EXIT
fi
if [ -e "$unit" ] || [ -L "$unit" ]; then
    [ ! -L "$unit" ] && cmp -s "$app/unit" "$unit" || exit 41
else
    tempunit=$(mktemp /etc/systemd/system/.fuse-relay.XXXXXXXX)
    trap 'rm -f -- "$tempunit"' EXIT
    install -m 0644 "$app/unit" "$tempunit"
    ln "$tempunit" "$unit"
    rm -f -- "$tempunit"
    trap - EXIT
fi
systemctl daemon-reload
systemctl enable --now "$service"
for i in $(seq 1 20); do
    invocation=$(systemctl show "$service" -p InvocationID --value)
    if [ -n "$invocation" ] && systemctl is-active --quiet "$service"; then
        peer=$(journalctl -u "$service" "_SYSTEMD_INVOCATION_ID=$invocation" -n 40 --no-pager -o cat |
            sed -n 's/.*"peer_id":"\([A-Za-z0-9]*\)".*/\1/p' | head -n 1)
        if [ -n "$peer" ]; then printf '%s\n' "$peer"; exit 0; fi
    fi
    sleep 1
done
exit 42
