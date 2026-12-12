#!/usr/bin/env bash
# Mesh VPN uçtan uca testi, gerçek ikili dosyalarla (Docker veya yönetici
# yetkisi gerekmez): control plane + DERP (istemci doğrulamalı) + iki meshd.
#
#   1. İki meshd kendini kaydeder, mesh adresi alır, birbirini eş olarak görür.
#   2. A'dan B'ye ping (WireGuard tüneli üzerinden).
#   3. Panel yöneticisi ACL'yi "yalnız tcp/22" yapar: ping artık düşer
#      (B'nin paket filtresi), politika geri alınınca yeniden geçer.
#   4. DERP, control plane'in tanımadığı bir anahtarı reddeder.
#
# Kullanım: apps/meshd/scripts/e2e-control.sh   (depo kökünden ya da herhangi bir yerden)
set -euo pipefail

ROOT=$(cd "$(dirname "$0")/../../.." && pwd)
WORK=$(mktemp -d)
PIDS=()
cleanup() {
  for p in "${PIDS[@]}"; do kill "$p" 2>/dev/null || true; done
  wait 2>/dev/null || true
  if [ "${KEEP:-0}" != 1 ]; then rm -rf "$WORK"; else echo "loglar: $WORK"; fi
}
trap cleanup EXIT
fail() {
  echo "HATA: $*" >&2
  for f in "$WORK"/*.log; do echo "--- $f"; tail -40 "$f"; done >&2
  exit 1
}

CP_PORT=${CP_PORT:-18080}
DERP_PORT=${DERP_PORT:-18081}
STUN_PORT=${STUN_PORT:-13478}
A_API=127.0.0.1:18181
B_API=127.0.0.1:18182
ADMIN_EMAIL=e2e@uzak-ekran.local
ADMIN_PASSWORD=$(openssl rand -hex 12)
VERIFY_KEY=$(openssl rand -hex 24)
ENROLL_KEY=$(openssl rand -hex 12)

echo "== derleme"
(cd "$ROOT/apps/control-plane" && go build -o "$WORK/control-plane" .)
(cd "$ROOT/apps/derp" && go build -o "$WORK/derp" .)
(cd "$ROOT/apps/meshd" && go build -o "$WORK/meshd" ./cmd/meshd)

cat > "$WORK/cp.yaml" <<YAML
server:
  grpc_addr: "127.0.0.1:0"
  http_addr: "127.0.0.1:${CP_PORT}"
auth:
  token_expiry: "15m"
  refresh_expiry: "168h"
derp:
  default_region: "e2e"
  stun_servers: []
  regions:
    - region_id: 7
      region_code: "e2e"
      region_name: "E2E"
      nodes:
        - name: "e2e-1"
          url: "ws://127.0.0.1:${DERP_PORT}/derp"
          stun: "127.0.0.1:${STUN_PORT}"
policy:
  default_acl:
    - action: "accept"
      src: ["*"]
      dst: ["*"]
mesh:
  state_file: "${WORK}/mesh-state.json"
telemetry:
  enabled: false
YAML

cat > "$WORK/derp.yaml" <<YAML
server:
  http_addr: "127.0.0.1:${DERP_PORT}"
region:
  id: 7
  code: "e2e"
  name: "E2E"
tls:
  mode: "off"
stun: "127.0.0.1:${STUN_PORT}"
private_key_file: "${WORK}/derp.key"
control_url: "http://127.0.0.1:${CP_PORT}"
YAML

for n in a b; do
  api=$A_API; [ $n = b ] && api=$B_API
  cat > "$WORK/$n.json" <<JSON
{
  "state_dir": "${WORK}/state-$n",
  "hostname": "e2e-$n",
  "control_url": "http://127.0.0.1:${CP_PORT}",
  "status_addr": "$api"
}
JSON
done

echo "== başlatma"
UZEK_JWT_SECRET=$(openssl rand -hex 32) UZEK_ENROLLMENT_KEY=$ENROLL_KEY UZEK_DERP_VERIFY_KEY=$VERIFY_KEY \
  UZEK_ADMIN_EMAIL=$ADMIN_EMAIL UZEK_ADMIN_PASSWORD=$ADMIN_PASSWORD \
  "$WORK/control-plane" -config "$WORK/cp.yaml" >"$WORK/control-plane.log" 2>&1 &
PIDS+=($!)
UZEK_DERP_VERIFY_KEY=$VERIFY_KEY "$WORK/derp" -config "$WORK/derp.yaml" >"$WORK/derp.log" 2>&1 &
PIDS+=($!)
for _ in $(seq 50); do curl -fsS "http://127.0.0.1:${CP_PORT}/healthz" >/dev/null 2>&1 && break; sleep 0.2; done
for n in a b; do
  UZEK_ENROLLMENT_KEY=$ENROLL_KEY "$WORK/meshd" -config "$WORK/$n.json" >"$WORK/meshd-$n.log" 2>&1 &
  PIDS+=($!)
done

jqf() { python3 -c "import json,sys; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
status() { curl -s "http://$1/status"; }

echo "== iki düğüm birbirini görmeli"
for _ in $(seq 100); do
  pa=$(status $A_API | jqf "len(d.get('peers') or [])" 2>/dev/null || echo 0)
  pb=$(status $B_API | jqf "len(d.get('peers') or [])" 2>/dev/null || echo 0)
  [ "$pa" = 1 ] && [ "$pb" = 1 ] && break
  sleep 0.2
done
[ "$pa" = 1 ] && [ "$pb" = 1 ] || fail "eşler görünmedi (a=$pa b=$pb)"
B_IP=$(status $B_API | jqf "d['addresses'][0].split('/')[0]")
A_IP=$(status $A_API | jqf "d['addresses'][0].split('/')[0]")
echo "a=$A_IP b=$B_IP"
[ "$A_IP" != "$B_IP" ] || fail "iki düğüme aynı adres verildi"

ping_ok() { curl -s "http://$1/ping?ip=$2" | jqf "'rtt_ms' in d"; }

echo "== A -> B ping"
ok=False
for _ in $(seq 20); do ok=$(ping_ok $A_API "$B_IP"); [ "$ok" = True ] && break; sleep 0.5; done
[ "$ok" = True ] || fail "ping geçmedi"
curl -s "http://$A_API/ping?ip=$B_IP"; echo

echo "== ACL: yalnız tcp/22 -> ping düşmeli"
TOKEN=$(curl -fsS -X POST "http://127.0.0.1:${CP_PORT}/api/v1/auth/login" -H 'Content-Type: application/json' \
  -d "{\"email\":\"$ADMIN_EMAIL\",\"password\":\"$ADMIN_PASSWORD\"}" | jqf "d['access_token']")
policy() {
  curl -fsS -X POST "http://127.0.0.1:${CP_PORT}/api/v1/policy" -H "Authorization: Bearer $TOKEN" \
    -H 'Content-Type: application/json' -d "$1" >/dev/null
}
policy '{"rules":[{"action":"accept","src":["*"],"dst":["*"],"ports":["22"],"protocol":"tcp"}]}'
sleep 1.5
[ "$(ping_ok $A_API "$B_IP")" = False ] || fail "ACL ICMP'yi engellemedi"
dropped=$(status $B_API | jqf "d['filter']['dropped']")
[ "$dropped" -gt 0 ] || fail "B'nin filtresi düşen paket saymadı"
echo "B filtresi $dropped paket düşürdü"

echo "== Etiket ACL'si: yalnız tag:ops -> tag:server; A ops değil, B'yi görmemeli"
B_ID=$(status $B_API | jqf "d['control']['node_id']")
curl -fsS -X PUT "http://127.0.0.1:${CP_PORT}/api/v1/nodes/${B_ID}/tags" -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' -d '{"tags":["server"]}' >/dev/null
policy '{"rules":[{"action":"accept","src":["tag:ops"],"dst":["tag:server"]}]}'
pa=1
for _ in $(seq 30); do pa=$(status $A_API | jqf "len(d.get('peers') or [])"); [ "$pa" = 0 ] && break; sleep 0.2; done
[ "$pa" = 0 ] || fail "A, ACL dışındaki B'yi hâlâ görüyor"
# Düğüm adlarıyla kural kabul edilmez (düğüm adını kendisi seçer)
code=$(curl -s -o /dev/null -w '%{http_code}' -X POST "http://127.0.0.1:${CP_PORT}/api/v1/policy" -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' -d '{"rules":[{"action":"accept","src":["e2e-a"],"dst":["*"]}]}')
[ "$code" = 400 ] || fail "düğüm adıyla kural kabul edildi ($code)"

echo "== ACL geri alındı -> ping yeniden geçmeli"
policy '{"rules":[{"action":"accept","src":["*"],"dst":["*"]}]}'
ok=False
for _ in $(seq 20); do ok=$(ping_ok $A_API "$B_IP"); [ "$ok" = True ] && break; sleep 0.5; done
[ "$ok" = True ] || fail "politika geri alınınca ping geçmedi"

echo "== DERP tanımadığı anahtarı reddetmeli"
grep -q "Relaying only for nodes the control plane knows" "$WORK/derp.log" || fail "DERP doğrulaması açık değil"
code=$(curl -s -o /dev/null -w '%{http_code}' -X POST "http://127.0.0.1:${CP_PORT}/api/v1/mesh/derp/verify" \
  -H "Authorization: Bearer $VERIFY_KEY" -H 'Content-Type: application/json' \
  -d '{"node_key":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="}')
[ "$code" = 200 ] || fail "verify ucu $code döndü"
allowed=$(curl -s -X POST "http://127.0.0.1:${CP_PORT}/api/v1/mesh/derp/verify" \
  -H "Authorization: Bearer $VERIFY_KEY" -H 'Content-Type: application/json' \
  -d '{"node_key":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="}' | jqf "d['allowed']")
[ "$allowed" = False ] || fail "bilinmeyen anahtar kabul edildi"
derp_clients=$(curl -s "http://127.0.0.1:${DERP_PORT}/healthz" | jqf "d['clients']")
[ "$derp_clients" -ge 2 ] || fail "meshd'ler doğrulamalı DERP'e bağlanamadı ($derp_clients)"
echo "DERP'te $derp_clients doğrulanmış istemci"

echo "TAMAM: mesh uçtan uca testi geçti"
