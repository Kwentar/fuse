#!/bin/bash
set -euo pipefail

# Interactive macOS helper. SSH passwords and sudo passwords are entered only
# in Terminal. This script never receives, stores, logs, or shares them.
HOST="" USER_NAME="" PORT="4001" SSH_PORT="22" IDENTITY=""
while [[ $# -gt 0 ]]; do
    case "$1" in
        --host) HOST="${2:-}"; shift 2 ;;
        --user) USER_NAME="${2:-}"; shift 2 ;;
        --port) PORT="${2:-}"; shift 2 ;;
        --ssh-port) SSH_PORT="${2:-}"; shift 2 ;;
        --identity-file) IDENTITY="${2:-}"; shift 2 ;;
        *) printf 'Unknown argument: %s\n' "$1" >&2; exit 2 ;;
    esac
done
[[ "$HOST" =~ ^[A-Za-z0-9._-]+$ ]] || { printf 'Invalid host.\n' >&2; exit 2; }
[[ "$USER_NAME" =~ ^[A-Za-z0-9._-]+$ ]] || { printf 'Invalid SSH user.\n' >&2; exit 2; }
[[ "$PORT" =~ ^[0-9]+$ && "$PORT" -ge 1 && "$PORT" -le 65535 ]] || { printf 'Invalid relay port.\n' >&2; exit 2; }
[[ "$SSH_PORT" =~ ^[0-9]+$ && "$SSH_PORT" -ge 1 && "$SSH_PORT" -le 65535 ]] || { printf 'Invalid SSH port.\n' >&2; exit 2; }
HERE="$(cd "$(dirname "$0")" && pwd)"
BINARY="${FUSE_RELAY_BINARY:-$HERE/bootstrap-node-linux-amd64}"
UNIT_FILE="$HERE/bootstrap-node.service"
[[ -f "$BINARY" && -f "$UNIT_FILE" ]] || { printf 'Bundled Linux relay binary or unit is missing.\n' >&2; exit 1; }
if [[ -n "$IDENTITY" ]]; then [[ -f "$IDENTITY" ]] || { printf 'SSH identity file not found.\n' >&2; exit 2; }; fi

TARGET="$USER_NAME@$HOST"
SSH_OPTS=(-p "$SSH_PORT" -o ConnectTimeout=15 -o BatchMode=no -o StrictHostKeyChecking=ask)
SCP_OPTS=(-P "$SSH_PORT" -o ConnectTimeout=15 -o BatchMode=no -o StrictHostKeyChecking=ask)
if [[ -n "$IDENTITY" ]]; then
    SSH_OPTS+=(-i "$IDENTITY" -o IdentitiesOnly=yes)
    SCP_OPTS+=(-i "$IDENTITY" -o IdentitiesOnly=yes)
fi
REMOTE_BINARY="" REMOTE_UNIT=""
cleanup() {
    if [[ -n "$REMOTE_BINARY" || -n "$REMOTE_UNIT" ]]; then
        ssh "${SSH_OPTS[@]}" "$TARGET" "rm -f -- '$REMOTE_BINARY' '$REMOTE_UNIT'" >/dev/null 2>&1 || true
    fi
}
trap cleanup EXIT

printf '\nFuse: установка нового relay на %s.\n' "$TARGET"
printf 'Проверьте fingerprint сервера при первом SSH-подключении. Пароли вводятся только в этом окне.\n'
printf 'Существующие /opt/p2pmessenger и p2pmessenger-bootstrap.service не перезаписываются.\n\n'
ssh "${SSH_OPTS[@]}" "$TARGET" 'set -eu; test "$(uname -s)" = Linux; test "$(uname -m)" = x86_64; command -v systemctl >/dev/null; test ! -e /opt/p2pmessenger; test ! -e /etc/systemd/system/p2pmessenger-bootstrap.service'
REMOTE_BINARY="$(ssh "${SSH_OPTS[@]}" "$TARGET" 'mktemp /tmp/fuse-relay-binary.XXXXXX')"
REMOTE_UNIT="$(ssh "${SSH_OPTS[@]}" "$TARGET" 'mktemp /tmp/fuse-relay-unit.XXXXXX')"
[[ "$REMOTE_BINARY" =~ ^/tmp/fuse-relay-binary\.[A-Za-z0-9]+$ && "$REMOTE_UNIT" =~ ^/tmp/fuse-relay-unit\.[A-Za-z0-9]+$ ]] || { printf 'Unsafe remote temporary path.\n' >&2; exit 1; }
scp "${SCP_OPTS[@]}" "$BINARY" "$TARGET:$REMOTE_BINARY"
scp "${SCP_OPTS[@]}" "$UNIT_FILE" "$TARGET:$REMOTE_UNIT"

# shellcheck disable=SC2087
ssh "${SSH_OPTS[@]}" "$TARGET" "bash -s -- '$REMOTE_BINARY' '$REMOTE_UNIT' '$PORT'" <<'REMOTE_SCRIPT'
set -euo pipefail
BINARY="$1" UNIT_FILE="$2" PORT="$3"
SUDO=(sudo)
if [[ "$(id -u)" -eq 0 ]]; then SUDO=(); fi
"${SUDO[@]}" mkdir -p /opt/p2pmessenger
"${SUDO[@]}" install -m 0755 "$BINARY" /opt/p2pmessenger/bootstrap-node
"${SUDO[@]}" install -m 0644 "$UNIT_FILE" /etc/systemd/system/p2pmessenger-bootstrap.service
printf '%s\n' '{' '  "config_version": 1,' '  "data_dir": "/var/lib/p2pm-bootstrap/data",' "  \"listen_addrs\": [\"/ip4/0.0.0.0/tcp/$PORT\"]," '  "announce_addrs": [],' '  "bootstrap_nodes": [],' '  "allow_private_addresses": false,' '  "dht_prefix": "/p2pm",' '  "max_record_age": "36h",' '  "relay": {' '    "reservation_ttl": "1h",' '    "circuit_duration": "1h",' '    "circuit_bytes_per_direction": 16777216,' '    "max_reservations": 64,' '    "max_reservations_per_peer": 1,' '    "max_reservations_per_ip": 32,' '    "max_reservations_per_asn": 64,' '    "max_circuits_per_peer": 4' '  },' '  "max_connections": 256,' '  "max_streams": 1024' '}' | "${SUDO[@]}" tee /opt/p2pmessenger/config.json >/dev/null
"${SUDO[@]}" systemctl daemon-reload
"${SUDO[@]}" systemctl enable --now p2pmessenger-bootstrap.service
"${SUDO[@]}" systemctl is-active --quiet p2pmessenger-bootstrap.service
PEER_ID=""
for _ in $(seq 1 20); do
    PEER_ID="$("${SUDO[@]}" journalctl -u p2pmessenger-bootstrap.service -n 40 --no-pager -o cat | sed -n 's/.*"peer_id":"\([^"]*\)".*/\1/p' | head -n 1)"
    [[ -n "$PEER_ID" ]] && break
    sleep 1
done
[[ "$PEER_ID" =~ ^[A-Za-z0-9]+$ ]] || { printf 'Relay started without a readable Peer ID; check journalctl.\n' >&2; exit 1; }
printf '%s\n' "$PEER_ID"
REMOTE_SCRIPT
PEER_ID="$(ssh "${SSH_OPTS[@]}" "$TARGET" 'if [ "$(id -u)" -eq 0 ]; then SUDO=""; else SUDO=sudo; fi; $SUDO journalctl -u p2pmessenger-bootstrap.service -n 50 --no-pager -o cat' | sed -n 's/.*"peer_id":"\([^"]*\)".*/\1/p' | head -n 1)"
[[ "$PEER_ID" =~ ^[A-Za-z0-9]+$ ]] || { printf 'Could not read the new Peer ID.\n' >&2; exit 1; }
ADDRESS="/ip4/$HOST/tcp/$PORT/p2p/$PEER_ID"
if [[ "$HOST" =~ [A-Za-z] && ! "$HOST" =~ ^[0-9.]+$ ]]; then ADDRESS="/dns4/$HOST/tcp/$PORT/p2p/$PEER_ID"; fi
printf '\nГотово. Откройте TCP-порт %s в cloud/firewall, если он ещё закрыт.\n' "$PORT"
printf 'FUSE_RELAY=%s\n' "$ADDRESS"
if command -v pbcopy >/dev/null; then printf '%s' "$ADDRESS" | pbcopy; printf 'Адрес скопирован в буфер обмена. Вставьте его в Fuse и нажмите «Добавить».\n'; fi
printf '\nНажмите Return, чтобы закрыть это окно. '
read -r _ || true
trap - EXIT
cleanup
