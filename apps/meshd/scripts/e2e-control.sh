#!/usr/bin/env bash
# Mesh VPN uçtan uca testi, gerçek ikili dosyalarla (Docker veya yönetici
# yetkisi gerekmez): control plane + DERP (istemci doğrulamalı) + iki meshd.
#
#   1. İki meshd kendini kaydeder, mesh adresi alır ama onaylanana kadar eş
#      görmez (motor kapalı); panel yöneticisi ikisini onaylayınca birbirini
#      eş olarak görür.
#   2. A'dan B'ye ping (WireGuard tüneli üzerinden).
#   3. Panel yöneticisi ACL'yi "yalnız tcp/22" yapar: ping artık düşer
#      (B'nin paket filtresi), politika geri alınınca yeniden geçer. Panel
#      API'si (/mesh/paths) meshd raporundan A'nın B'ye giden yolunu gösterir.
#      Boş ACL hiçbir şeye izin vermez; B'nin onayı geri alınınca A onu görmez.
#   4. DERP, control plane'in tanımadığı bir anahtarı reddeder.
#   5. Tek kullanımlık kayıt anahtarı (ADR-006): panelden üretilen anahtarla
#      bir meshd kaydolur, anahtarsız yeniden başlar; aynı anahtar ikinci
#      düğümü kaydetmez. Panelden silinen düğüm ortak anahtarla da dönemez,
#      engeli kalkınca döner.
#   6. (Linux, parolasız sudo varsa) Üçüncü meshd sistem TUN aygıtıyla çalışır:
#      çekirdeğin kendi ping'i tünelden B'ye gider, B de C'nin adresine ulaşır.
#      E2E_TUN=1 bu adımı zorunlu, E2E_TUN=0 kapalı yapar.
#      Aynı adımdan önce telefon (ADR-012): "meshctl telefon ekle" çıktısıyla
#      düz WireGuard istemcisi A üzerinden mesh'e girer; onaysızken, onayı geri
#      alınınca ve silinince giremez.
#   7. (E2E_SYSTEMD=1 ve E2E_PAKET=<uzakmesh-*-linux-amd64.tar.gz>) Paketlenmiş
#      meshd kur.sh ile systemd servisi olarak kurulur (uzakmesh.service'in
#      kısıtlamalarıyla); çekirdek ping'i tünelden B'ye gider, sonra kaldırılır.
#      Makinede uzakmesh zaten kuruluysa adım durur. Yalnız CI gibi atılacak
#      makinelerde açın: /etc/uzakmesh ve /var/lib/uzakmesh'i silip temizler.
#
# Kullanım: apps/meshd/scripts/e2e-control.sh   (depo kökünden ya da herhangi bir yerden)
set -euo pipefail

ROOT=$(cd "$(dirname "$0")/../../.." && pwd)
WORK=$(mktemp -d)
PIDS=()
TUN_NAME=uzake2e0
cleanup() {
  if [ -f "$WORK/systemd-kuruldu" ]; then
    sudo -n "$(cat "$WORK/systemd-kuruldu")/kur.sh" kaldir >/dev/null 2>&1 || true
    sudo -n rm -rf /etc/uzakmesh /var/lib/uzakmesh 2>/dev/null || true
  fi
  if [ -f "$WORK/c.pid" ]; then sudo -n kill "$(cat "$WORK/c.pid")" 2>/dev/null || true; sleep 0.5; fi
  for p in "${PIDS[@]}"; do kill "$p" 2>/dev/null || true; done
  wait 2>/dev/null || true
  [ -d "$WORK/state-c" ] && sudo -n rm -rf "$WORK/state-c" 2>/dev/null
  if [ "${KEEP:-0}" != 1 ]; then rm -rf "$WORK"; else echo "loglar: $WORK"; fi
}
trap cleanup EXIT
fail() {
  echo "HATA: $*" >&2
  for f in "$WORK"/*.log; do echo "--- $f"; tail -40 "$f"; done >&2
  exit 1
}

# Girdide $1 geçiyor mu. "| grep -q" ilk eşleşmede çıkar; yazan komut o sırada
# SIGPIPE ile ölürse pipefail doğru sonucu hata sayar (yük altında ~%2).
has() {
  local in
  in=$(cat)
  grep -q -- "$1" <<<"$in"
}

CP_PORT=${CP_PORT:-18080}
DERP_PORT=${DERP_PORT:-18081}
STUN_PORT=${STUN_PORT:-13478}
PHONE_PORT=${PHONE_PORT:-15182}
A_API=127.0.0.1:18181
B_API=127.0.0.1:18182
ADMIN_EMAIL=e2e@uzak-ekran.local
ADMIN_PASSWORD=$(openssl rand -hex 12)
VERIFY_KEY=$(openssl rand -hex 24)
ENROLL_KEY=$(openssl rand -hex 12)

echo "== derleme"
(cd "$ROOT/apps/control-plane" && go build -o "$WORK/control-plane" .)
(cd "$ROOT/apps/derp" && go build -o "$WORK/derp" .)
(cd "$ROOT/apps/meshd" && go build -o "$WORK/meshd" ./cmd/meshd && go build -o "$WORK/meshctl" ./cmd/meshctl &&
  go build -o "$WORK/telefontaklidi" ./scripts/telefontaklidi)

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
storage:
  path: "${WORK}/uzek.db"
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
  "phone_port": ${PHONE_PORT},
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
  [ $n = a ] && A_PID=$!
done

jqf() { python3 -c "import json,sys; d=json.load(sys.stdin); print(eval(sys.argv[1]))" "$1"; }
status() { curl -s "http://$1/status"; }
CP="http://127.0.0.1:${CP_PORT}"
TOKEN=$(curl -fsS -X POST "$CP/api/v1/auth/login" -H 'Content-Type: application/json' \
  -d "{\"email\":\"$ADMIN_EMAIL\",\"password\":\"$ADMIN_PASSWORD\"}" | jqf "d['access_token']")
# Düğüm onay beklemeye geçince kimliğini yazar (status API'si, $1).
pending_id() {
  local id=""
  for _ in $(seq 100); do
    id=$(status "$1" | jqf "d['control']['node_id'] if (d.get('control') or {}).get('pending_approval') else ''" 2>/dev/null || true)
    [ -n "$id" ] && break
    sleep 0.2
  done
  [ -n "$id" ] || fail "$1 onay beklemeye geçmedi"
  echo "$id"
}
mesh_approve() {
  curl -fsS -X POST "$CP/api/v1/mesh/nodes/$1/$2" -H "Authorization: Bearer $TOKEN" >/dev/null || fail "$1: $2 başarısız"
}

echo "== yeni düğümler onay beklemeli, eş görmemeli"
A_ID=$(pending_id $A_API)
B_ID=$(pending_id $B_API)
sleep 1
for api in $A_API $B_API; do
  [ "$(status $api | jqf "len(d.get('peers') or [])")" = 0 ] || fail "$api onaylanmadan eş gördü"
done
pending=$(curl -fsS "$CP/api/v1/mesh/nodes" -H "Authorization: Bearer $TOKEN" | \
  jqf "sorted(n['node_id'] for n in d['nodes'] if not n['approved']) if d['require_approval'] else 'onay kapalı'")
[ "$pending" = "$(python3 -c "import sys; print(sorted(sys.argv[1:]))" "$A_ID" "$B_ID")" ] || fail "onay bekleyen listesi yanlış: $pending"
grep -q "waiting for approval" "$WORK/meshd-a.log" || fail "meshd onay beklediğini yazmadı"
"$WORK/meshctl" -addr "$A_API" status | has "ONAY BEKLİYOR" || fail "meshctl onay beklediğini göstermedi"
curl -fsS "http://$A_API/metrics" | has '^uzakmesh_pending_approval 1$' || fail "/metrics onay beklediğini vermedi"
# Düğüm token'ı kendini onaylayamaz (yalnız panel kullanıcısı)
NOAUTH_CODE=$(curl -s -o /dev/null -w '%{http_code}' -X POST "$CP/api/v1/mesh/nodes/$A_ID/approve")
[ "$NOAUTH_CODE" = 401 ] || fail "token'sız onay $NOAUTH_CODE döndü"
mesh_approve "$A_ID" approve
mesh_approve "$B_ID" approve

echo "== onaylanan iki düğüm birbirini görmeli"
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

echo "== meshctl ve /metrics"
"$WORK/meshctl" -addr "$A_API" status | tee "$WORK/meshctl-status.txt"
grep -q "$B_IP" "$WORK/meshctl-status.txt" || fail "meshctl status B'yi göstermedi"
"$WORK/meshctl" -addr "$A_API" ping "$B_IP" || fail "meshctl ping geçmedi"
curl -fsS "http://$A_API/metrics" > "$WORK/metrics.txt"
grep -q '^uzakmesh_peers 1$' "$WORK/metrics.txt" || fail "/metrics eş sayısını vermedi"
grep -q '^uzakmesh_control_connected 1$' "$WORK/metrics.txt" || fail "/metrics control bağlantısını vermedi"

echo "== ACL: yalnız tcp/22 -> ping düşmeli"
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

echo "== Boş ACL hiçbir şeye izin vermemeli"
policy '{"rules":[]}'
pa=1
for _ in $(seq 30); do pa=$(status $A_API | jqf "len(d.get('peers') or [])"); [ "$pa" = 0 ] && break; sleep 0.2; done
[ "$pa" = 0 ] || fail "boş ACL'de A hâlâ B'yi görüyor"

echo "== ACL geri alındı -> ping yeniden geçmeli"
policy '{"rules":[{"action":"accept","src":["*"],"dst":["*"]}]}'
ok=False
for _ in $(seq 20); do ok=$(ping_ok $A_API "$B_IP"); [ "$ok" = True ] && break; sleep 0.5; done
[ "$ok" = True ] || fail "politika geri alınınca ping geçmedi"

echo "== Panel API: /mesh/paths A'nın B'ye giden yolunu göstermeli"
A_ID=$(status $A_API | jqf "d['control']['node_id']")
path=none
for _ in $(seq 40); do
  path=$(curl -fsS "http://127.0.0.1:${CP_PORT}/api/v1/mesh/paths" -H "Authorization: Bearer $TOKEN" |
    jqf "next((p['path'] for n in d['nodes'] if n['node_id']=='$A_ID' for p in n['peers'] if p['node_id']=='$B_ID'), 'none')")
  [ "$path" != none ] && break
  sleep 0.5
done
[ "$path" != none ] || fail "control plane A'nın B'ye yolunu bilmiyor (meshd rapor göndermedi)"
echo "A -> B yolu (control plane'e göre): $path"
code=$(curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:${CP_PORT}/api/v1/mesh/paths")
[ "$code" = 401 ] || fail "/mesh/paths kimliksiz $code döndü"

echo "== B'nin onayı geri alındı -> A B'yi görmemeli, yeniden onayla ping geçmeli"
mesh_approve "$B_ID" revoke
pa=1
for _ in $(seq 30); do pa=$(status $A_API | jqf "len(d.get('peers') or [])"); [ "$pa" = 0 ] && break; sleep 0.2; done
[ "$pa" = 0 ] || fail "onayı geri alınan B hâlâ A'nın eşi"
pending_id $B_API >/dev/null
mesh_approve "$B_ID" approve
ok=False
for _ in $(seq 30); do ok=$(ping_ok $A_API "$B_IP"); [ "$ok" = True ] && break; sleep 0.5; done
[ "$ok" = True ] || fail "yeniden onaydan sonra ping geçmedi"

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

echo "== Tek kullanımlık kayıt anahtarı: bir düğüm kaydeder, ikinciyi kaydetmez"
AUTHZ="Authorization: Bearer $TOKEN"
T_API=127.0.0.1:18185
for n in t u; do
  api=$T_API; [ $n = u ] && api=127.0.0.1:18186
  cat > "$WORK/$n.json" <<JSON
{
  "state_dir": "${WORK}/state-$n",
  "hostname": "e2e-$n",
  "control_url": "$CP",
  "status_addr": "$api"
}
JSON
done
# $1: düğüm, $2: kayıt anahtarı (boş olabilir). Kimliği LAST_PID'e yazar.
start_meshd() {
  UZEK_ENROLLMENT_KEY=$2 "$WORK/meshd" -config "$WORK/$1.json" >"$WORK/meshd-$1.log" 2>&1 &
  LAST_PID=$!
  PIDS+=("$LAST_PID")
}
wait_log() { # $1: düğüm, $2: aranan metin
  for _ in $(seq 100); do grep -q "$2" "$WORK/meshd-$1.log" && return 0; sleep 0.2; done
  fail "meshd-$1 günlüğünde \"$2\" yok"
}
one_time=$(curl -fsS -X POST "$CP/api/v1/enrollment-keys" -H "$AUTHZ" -H 'Content-Type: application/json' \
  -d '{"label":"e2e-t","expires_in":600}' | jqf "d['key']") || fail "tek kullanımlık anahtar üretilemedi"
start_meshd t "$one_time"; T_PID=$LAST_PID
T_ID=$(pending_id $T_API)
start_meshd u "$one_time"; U_PID=$LAST_PID
wait_log u "create a new one-time key"
kill "$U_PID"; wait "$U_PID" 2>/dev/null || true
used_by=$(curl -fsS "$CP/api/v1/enrollment-keys" -H "$AUTHZ" | jqf "[k['used_by'] for k in d['keys'] if k['label']=='e2e-t'][0]")
[ "$used_by" = "$T_ID" ] || fail "anahtarı kullanan düğüm yanlış: $used_by"
curl -fsS "$CP/api/v1/enrollment-keys" -H "$AUTHZ" | has "$one_time" && fail "anahtar listesi anahtarın kendisini gösteriyor"
kill "$T_PID"; wait "$T_PID" 2>/dev/null || true
start_meshd t ""; T_PID=$LAST_PID
[ "$(pending_id $T_API)" = "$T_ID" ] || fail "kayıtlı düğüm anahtarsız yeniden kaydolamadı"

echo "== Panelden silinen düğüm ortak anahtarla da dönememeli, engeli kalkınca dönmeli"
curl -fsS -X DELETE "$CP/api/v1/nodes/$T_ID" -H "$AUTHZ" >/dev/null || fail "düğüm silinemedi"
kill "$T_PID"; wait "$T_PID" 2>/dev/null || true
start_meshd t "$ENROLL_KEY"; T_PID=$LAST_PID
wait_log t "unblock it"
curl -fsS "$CP/api/v1/nodes" -H "$AUTHZ" | has "$T_ID" && fail "silinen düğüm kendini geri kaydetti"
block=$(curl -fsS "$CP/api/v1/blocked-nodes" -H "$AUTHZ" | jqf "[b['id'] for b in d['nodes'] if b['node_id']=='$T_ID'][0]")
curl -fsS -X DELETE "$CP/api/v1/blocked-nodes/$block" -H "$AUTHZ" >/dev/null || fail "engel kaldırılamadı"
[ "$(pending_id $T_API)" = "$T_ID" ] || fail "engeli kalkan düğüm geri dönmedi"
kill "$T_PID"; wait "$T_PID" 2>/dev/null || true
start_meshd t "$one_time"; T_PID=$LAST_PID
[ "$(pending_id $T_API)" = "$T_ID" ] || fail "engeli kalkan düğüm kullanılmış anahtarla dönemedi"
kill "$T_PID"; wait "$T_PID" 2>/dev/null || true
curl -fsS -X DELETE "$CP/api/v1/nodes/$T_ID" -H "$AUTHZ" >/dev/null || fail "düğüm silinemedi"
echo "tek kullanımlık anahtar, anahtarsız yeniden kayıt, engelleme ve geri alma tamam"

echo "== Telefon: düz WireGuard istemcisi A üzerinden mesh'e girer (ADR-012)"
telefon() { "$WORK/meshctl" -addr "$A_API" telefon "$@"; }
phone_ping() { "$WORK/telefontaklidi" -endpoint "127.0.0.1:$PHONE_PORT" -timeout "$2" "$WORK/telefon.conf" "$1"; }
phone_port_open() { python3 - "$PHONE_PORT" <<'PY'
import socket, sys
s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
try:
    s.bind(("0.0.0.0", int(sys.argv[1])))
    print("kapalı")
except OSError:
    print("açık")
PY
}
[ "$(phone_port_open)" = kapalı ] || fail "telefon yokken $PHONE_PORT/udp açık"
telefon ekle "Ayşe iPhone" -state "$WORK/state-a" -anahtar yanlis -adres ev.example.com >"$WORK/telefon-hata.txt" 2>&1 && fail "yanlış anahtarla telefon eklendi"
grep -q "kayıt anahtarı kabul edilmedi" "$WORK/telefon-hata.txt" || fail "yanlış anahtar hatası: $(cat "$WORK/telefon-hata.txt")"
[ "$(phone_port_open)" = kapalı ] || fail "telefon eklenemeyince $PHONE_PORT/udp açık kaldı"
code=$(curl -s -o /dev/null -w '%{http_code}' -X POST "http://$A_API/phones" -d '{"name":"x"}')
[ "$code" = 403 ] || fail "yönetici belirteci olmadan telefon ekleme $code döndü"
phone_key=$(curl -fsS -X POST "$CP/api/v1/enrollment-keys" -H "$AUTHZ" -H 'Content-Type: application/json' \
  -d '{"label":"telefon","expires_in":600}' | jqf "d['key']")
telefon ekle "Ayşe iPhone" -state "$WORK/state-a" -anahtar "$phone_key" -adres "ev.example.com:$PHONE_PORT" -metin >"$WORK/telefon.conf" ||
  fail "telefon eklenemedi: $(cat "$WORK/telefon.conf")"
grep -q "^Endpoint = ev.example.com:$PHONE_PORT$" "$WORK/telefon.conf" || fail "telefon ayarında dış adres yok"
grep -rqF "$(sed -n 's/^PrivateKey = //p' "$WORK/telefon.conf")" "$WORK/state-a" && fail "telefonun gizli anahtarı diskte kaldı"
P_ID=$(curl -fsS "http://$A_API/phones" | jqf "d['phones'][0]['node_id']")
p_os=$(curl -fsS "$CP/api/v1/nodes" -H "$AUTHZ" | jqf "[n['os'] for n in d['nodes'] if n['id'] == '$P_ID'][0]")
[ "$p_os" = telefon ] || fail "telefon panelde bilgisayar görünüyor (os=$p_os)"
phone_ping "$B_IP" 2s >/dev/null 2>&1 && fail "onaylanmamış telefon mesh'e girdi"
mesh_approve "$P_ID" approve
phone_ping "$B_IP" 20s || fail "telefon -> B ping geçmedi"
phone_ping "$A_IP" 10s || fail "telefon -> A (geçidin kendisi) ping geçmedi"
kill "$A_PID"; wait "$A_PID" 2>/dev/null || true
"$WORK/meshd" -config "$WORK/a.json" >>"$WORK/meshd-a.log" 2>&1 &
A_PID=$!; PIDS+=("$A_PID")
phone_ping "$B_IP" 20s || fail "geçit yeniden başlayınca telefon bağlanamadı"
telefon | tee "$WORK/telefon-liste.txt" | has "Ayşe iPhone .*hazır" || fail "telefon listesi: $(cat "$WORK/telefon-liste.txt")"
mesh_approve "$P_ID" revoke
sleep 1
phone_ping "$B_IP" 2s >/dev/null 2>&1 && fail "onayı geri alınan telefon mesh'e girdi"
mesh_approve "$P_ID" approve
phone_ping "$B_IP" 20s >/dev/null || fail "yeniden onaylanan telefon bağlanamadı"
telefon sil "ayşe iphone" -state "$WORK/state-a" || fail "telefon silinemedi"
phone_ping "$B_IP" 2s >/dev/null 2>&1 && fail "silinen telefon mesh'e girdi"
[ "$(phone_port_open)" = kapalı ] || fail "son telefon silinince $PHONE_PORT/udp açık kaldı"
[ -z "$(ls -d "$WORK"/state-a/phones/*/ 2>/dev/null)" ] || fail "silinen telefonun klasörü duruyor"
curl -fsS -X DELETE "$CP/api/v1/nodes/$P_ID" -H "$AUTHZ" >/dev/null || fail "telefon panelden silinemedi"
echo "telefon: ekleme, onay, ping, yeniden başlatma, onayı geri alma, silme tamam"

tun_possible() { [ "$(uname)" = Linux ] && [ -c /dev/net/tun ] && command -v ip >/dev/null && command -v ping >/dev/null && sudo -n true 2>/dev/null; }
if [ "${E2E_TUN:-auto}" = 0 ]; then
  echo "== TUN adımı atlandı (E2E_TUN=0)"
elif ! tun_possible; then
  [ "${E2E_TUN:-auto}" = 1 ] && fail "TUN adımı için Linux, /dev/net/tun, ip, ping ve parolasız sudo gerekir"
  echo "== TUN adımı atlandı (Linux + parolasız sudo + ip gerekir)"
else
  echo "== C: sistem TUN aygıtı ($TUN_NAME), çekirdek ping'i tünelden geçmeli"
  cat > "$WORK/c.json" <<JSON
{
  "state_dir": "${WORK}/state-c",
  "hostname": "e2e-c",
  "control_url": "http://127.0.0.1:${CP_PORT}",
  "status_addr": "127.0.0.1:18183",
  "tun": "${TUN_NAME}"
}
JSON
  sudo -n sh -c 'echo $$ > "$1"; exec env UZEK_ENROLLMENT_KEY="$2" "$3" -config "$4" >"$5" 2>&1' sh \
    "$WORK/c.pid" "$ENROLL_KEY" "$WORK/meshd" "$WORK/c.json" "$WORK/meshd-c.log" &
  C_API=127.0.0.1:18183
  mesh_approve "$(pending_id $C_API)" approve
  pc=0
  for _ in $(seq 100); do
    pc=$(status $C_API | jqf "len(d.get('peers') or [])" 2>/dev/null || echo 0)
    [ "$pc" = 2 ] && break
    sleep 0.2
  done
  [ "$pc" = 2 ] || fail "C eşlerini görmedi ($pc)"
  C_IP=$(status $C_API | jqf "d['addresses'][0].split('/')[0]")
  [ "$(status $C_API | jqf "d['tun']")" = "$TUN_NAME" ] || fail "C TUN kipinde değil"
  ip -4 addr show dev "$TUN_NAME" | has "inet $C_IP/32" || fail "$TUN_NAME üzerinde $C_IP/32 yok"
  for dst in "$A_IP" "$B_IP"; do
    ip route show dev "$TUN_NAME" | has "^$dst " || fail "$dst için $TUN_NAME rotası yok"
  done
  ip route show dev "$TUN_NAME" | has "100.64.0.0/10" && fail "tüm mesh aralığı TUN'a yönlendirilmiş (yalnız eşler olmalı)"
  ping -c 3 -W 2 "$B_IP" >"$WORK/ping-c-b.txt" 2>&1 || fail "çekirdek ping'i C -> B geçmedi: $(cat "$WORK/ping-c-b.txt")"
  tail -1 "$WORK/ping-c-b.txt"
  ok=False
  for _ in $(seq 20); do ok=$(ping_ok $B_API "$C_IP"); [ "$ok" = True ] && break; sleep 0.5; done
  [ "$ok" = True ] || fail "B -> C ping geçmedi (çekirdek yanıt vermedi)"
  "$WORK/meshctl" -addr "$C_API" ping "$B_IP" >/dev/null || fail "meshctl ping TUN kipinde sistem ping'ine geçmedi"
  hiz=$("$WORK/meshctl" -addr "$C_API" hiz "$B_IP" -json 2>&1) || fail "meshctl hiz C -> B: $hiz"
  [ "$(echo "$hiz" | jqf "d['down']['mbps'] > 20 and d['up']['mbps'] > 20")" = True ] || fail "tek makinede hız 20 Mbit/s'nin altında: $hiz"
  echo "hız C (TUN) <-> B: $(echo "$hiz" | jqf "'indirme %.0f, yükleme %.0f Mbit/s' % (d['down']['mbps'], d['up']['mbps'])")"
  sudo -n kill "$(cat "$WORK/c.pid")"; rm -f "$WORK/c.pid" 2>/dev/null || sudo -n rm -f "$WORK/c.pid"
  for _ in $(seq 30); do ip link show "$TUN_NAME" >/dev/null 2>&1 || break; sleep 0.2; done
  ip link show "$TUN_NAME" >/dev/null 2>&1 && fail "meshd kapanınca $TUN_NAME kaldırılmadı"
  echo "TUN kipi: adres, yalnız eş rotaları, iki yönde ping, kapanışta temizlik tamam"
fi

if [ "${E2E_SYSTEMD:-0}" = 1 ]; then
  echo "== D: paketlenmiş meshd, systemd servisi (kur.sh + uzakmesh.service)"
  [ -d /run/systemd/system ] && tun_possible || fail "systemd adımı için systemd, /dev/net/tun, ip ve parolasız sudo gerekir"
  [ -n "${E2E_PAKET:-}" ] && [ -f "$E2E_PAKET" ] || fail "E2E_PAKET: uzakmesh-*-linux-amd64.tar.gz yolu verilmeli"
  if [ -e /etc/uzakmesh ] || [ -e /etc/systemd/system/uzakmesh.service ]; then
    fail "bu makinede uzakmesh zaten kurulu; systemd adımı ona dokunmaz"
  fi
  mkdir "$WORK/paket"
  tar -C "$WORK/paket" -xzf "$E2E_PAKET"
  pdir=$(echo "$WORK"/paket/uzakmesh-*)
  echo "$pdir" > "$WORK/systemd-kuruldu"
  sudo -n "$pdir/kur.sh" >"$WORK/kur.log" 2>&1 || fail "kur.sh başarısız: $(cat "$WORK/kur.log")"
  [ "$(sudo -n stat -c %a /etc/uzakmesh/meshd.json)" = 600 ] || fail "meshd.json 0600 değil"
  D_API=127.0.0.1:18184
  sudo -n tee /etc/uzakmesh/meshd.json >/dev/null <<JSON
{
  "control_url": "http://127.0.0.1:${CP_PORT}",
  "enrollment_key": "${ENROLL_KEY}",
  "state_dir": "/var/lib/uzakmesh",
  "tun": "uzakmesh0",
  "status_addr": "${D_API}",
  "hostname": "e2e-d"
}
JSON
  sudo -n systemctl start uzakmesh
  mesh_approve "$(pending_id $D_API)" approve
  pc=0
  for _ in $(seq 100); do
    pc=$(status $D_API | jqf "len(d.get('peers') or [])" 2>/dev/null || echo 0)
    [ "$pc" -ge 2 ] && break
    sleep 0.2
  done
  if [ "$pc" -lt 2 ]; then
    sudo -n journalctl -u uzakmesh --no-pager -n 40 >"$WORK/journal-d.log" 2>&1 || true
    fail "systemd servisindeki meshd eşlerini görmedi ($pc)"
  fi
  D_IP=$(status $D_API | jqf "d['addresses'][0].split('/')[0]")
  ip -4 addr show dev uzakmesh0 | has "inet $D_IP/32" || fail "uzakmesh0 üzerinde $D_IP/32 yok"
  ping -c 3 -W 2 "$B_IP" >"$WORK/ping-d-b.txt" 2>&1 || fail "systemd: çekirdek ping'i D -> B geçmedi: $(cat "$WORK/ping-d-b.txt")"
  tail -1 "$WORK/ping-d-b.txt"
  /usr/local/bin/meshctl -addr "$D_API" status | has "$B_IP" || fail "meshctl status B'yi göstermedi"
  [ "$(sudo -n stat -c %a /var/lib/uzakmesh)" = 700 ] || fail "/var/lib/uzakmesh 0700 değil"
  [ "$(systemctl show -p NoNewPrivileges --value uzakmesh)" = yes ] || fail "servis kısıtlamaları uygulanmamış"
  sudo -n "$pdir/kur.sh" kaldir >>"$WORK/kur.log" 2>&1 || fail "kur.sh kaldir başarısız"
  systemctl cat uzakmesh >/dev/null 2>&1 && fail "uzakmesh servisi kaldırılmadı"
  for _ in $(seq 30); do ip link show uzakmesh0 >/dev/null 2>&1 || break; sleep 0.2; done
  ip link show uzakmesh0 >/dev/null 2>&1 && fail "servis durunca uzakmesh0 kaldırılmadı"
  sudo -n rm -rf /etc/uzakmesh /var/lib/uzakmesh
  rm -f "$WORK/systemd-kuruldu"
  echo "systemd servisi: kurulum, kısıtlamalarla çalışma, ping, kaldırma tamam"
fi

echo "TAMAM: mesh uçtan uca testi geçti"
