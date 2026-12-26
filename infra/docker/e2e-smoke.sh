#!/usr/bin/env bash
# docker compose ile ayağa kalkan control-plane + DERP + panel için uçtan uca
# duman testi. CI'daki "Docker Build Test" işi bunu çalıştırır; yerelde de olur:
#
#   cd infra/docker
#   docker compose up -d --build control-plane derp panel   # toplantılar için: livekit
#   UZEK_ADMIN_EMAIL=... UZEK_ADMIN_PASSWORD=... UZEK_ENROLLMENT_KEY=... ./e2e-smoke.sh
#
# Değişkenler compose'a verilenlerle aynı olmalı. Adresler farklıysa
# CP_URL / DERP_URL / PANEL_URL ile değiştirilebilir.
set -uo pipefail

CP_URL=${CP_URL:-http://localhost:8080}
DERP_URL=${DERP_URL:-https://localhost:8081}
PANEL_URL=${PANEL_URL:-http://localhost:3000}
: "${UZEK_ADMIN_EMAIL:?UZEK_ADMIN_EMAIL gerekli}"
: "${UZEK_ADMIN_PASSWORD:?UZEK_ADMIN_PASSWORD gerekli}"
: "${UZEK_ENROLLMENT_KEY:?UZEK_ENROLLMENT_KEY gerekli}"

body=$(mktemp)
trap 'rm -f "$body"' EXIT
failures=0

# HTTP durum kodunu yazar, gövdeyi $body'ye koyar.
http() { curl -sk -o "$body" -w '%{http_code}' --max-time 15 "$@"; }

check() {
  local name=$1 expected=$2 actual=$3
  if [ "$actual" = "$expected" ]; then
    echo "ok    $name ($actual)"
  else
    echo "HATA  $name: beklenen $expected, gelen $actual"
    head -c 300 "$body"; echo
    failures=$((failures + 1))
  fi
}

json_field() { grep -o "\"$1\":\"[^\"]*\"" "$body" | head -1 | cut -d'"' -f4; }

wait_for() {
  local url=$1
  for _ in $(seq 1 60); do
    [ "$(http "$url")" = "200" ] && return 0
    sleep 2
  done
  echo "HATA  $url 2 dakikada hazır olmadı"
  return 1
}

wait_for "$CP_URL/healthz" || exit 1
wait_for "$PANEL_URL/api/healthz" || exit 1

check "control-plane /healthz" 200 "$(http "$CP_URL/healthz")"
# Kayıt anahtarı verildiyse control plane kaydı anahtarla açmış olmalı
# ("closed" ise anahtar container'a ulaşmamış demektir).
if grep -q '"enrollment":"key"' "$body"; then
  echo "ok    kayıt modu: key"
else
  echo "HATA  /healthz kayıt modu \"key\" değil: $(cat "$body")"
  failures=$((failures + 1))
fi
check "control-plane /metrics" 200 "$(http "$CP_URL/metrics")"
check "derp /healthz" 200 "$(http "$DERP_URL/healthz")"
check "panel /api/healthz" 200 "$(http "$PANEL_URL/api/healthz")"
check "panel ana sayfa" 200 "$(http "$PANEL_URL/")"

login() {
  http -X POST -H 'Content-Type: application/json' \
    -d "{\"email\":\"$UZEK_ADMIN_EMAIL\",\"password\":\"$1\"}" "$2"
}

check "giriş, yanlış şifre" 401 "$(login "yanlis-sifre-$RANDOM" "$CP_URL/api/v1/auth/login")"
check "giriş, control-plane'e doğrudan" 200 "$(login "$UZEK_ADMIN_PASSWORD" "$CP_URL/api/v1/auth/login")"

# Panelin /api/control-plane/* yönlendirmesi compose ağındaki control-plane'e gitmeli
check "giriş, panel üzerinden" 200 "$(login "$UZEK_ADMIN_PASSWORD" "$PANEL_URL/api/control-plane/auth/login")"
token=$(json_field access_token)
if [ -z "$token" ]; then
  echo "HATA  panel girişinden access_token gelmedi"
  failures=$((failures + 1))
fi

check "/auth/me, panel üzerinden" 200 "$(http -H "Authorization: Bearer $token" "$PANEL_URL/api/control-plane/auth/me")"
check "/auth/me, token'sız" 401 "$(http "$CP_URL/api/v1/auth/me")"

node_id="e2e-node-$RANDOM"
register() {
  http -X POST -H 'Content-Type: application/json' "$@" \
    -d "{\"node_id\":\"$node_id\",\"public_key\":\"e2e-test-key\",\"hostname\":\"e2e\"}" \
    "$CP_URL/api/v1/register"
}
check "ajan kaydı, anahtarsız" 401 "$(register)"
check "ajan kaydı, yanlış anahtar" 401 "$(register -H "X-Enrollment-Key: yanlis-anahtar-$RANDOM")"
check "ajan kaydı, kayıt anahtarıyla" 200 "$(register -H "X-Enrollment-Key: $UZEK_ENROLLMENT_KEY")"

check "düğüm listesi, panel üzerinden" 200 "$(http -H "Authorization: Bearer $token" "$PANEL_URL/api/control-plane/nodes")"
if grep -q "\"$node_id\"" "$body"; then
  echo "ok    yeni düğüm listede ($node_id)"
else
  echo "HATA  $node_id düğüm listesinde yok"
  failures=$((failures + 1))
fi

# Tek kullanımlık anahtar (ADR-006): kalıcı depolama açık olmalı
one_time() { http -H "Authorization: Bearer $token" -H 'Content-Type: application/json' "$@"; }
keys_url="$PANEL_URL/api/control-plane/enrollment-keys"
check "tek kullanımlık anahtar üretme, panel üzerinden" 201 "$(one_time -X POST -d '{"label":"e2e","expires_in":600}' "$keys_url")"
one_time_key=$(json_field key)
key_id=$(json_field id)
check "tek kullanımlık anahtarı iptal, panel üzerinden" 200 "$(one_time -X DELETE "$keys_url/$key_id")"
node_id="$node_id-2"
check "ajan kaydı, iptal edilmiş anahtarla" 401 "$(register -H "X-Enrollment-Key: $one_time_key")"

# Toplantılar (ADR-010): yalnız sır verildiyse açıktır
if [ -n "${UZEK_LIVEKIT_SECRET:-}" ]; then
  meetings_url="$PANEL_URL/api/control-plane/meetings"
  check "toplantı açma, panel üzerinden" 201 "$(one_time -X POST -d '{"title":"e2e"}' "$meetings_url")"
  meeting_id=$(json_field id)
  # Katılma, LiveKit yanıt vermezse 503 döner
  check "toplantıya katılma izni" 200 "$(one_time -X POST -d '{"name":"e2e","device":"e2edevice"}' "$meetings_url/$meeting_id/join")"
  meeting_token=$(json_field token)
  check "LiveKit izni kabul ediyor, control-plane üzerinden" 200 "$(http "$CP_URL/livekit/rtc/validate?access_token=$meeting_token")"
  check "LiveKit yönetimi dışarıdan kapalı" 404 "$(http -X POST "$CP_URL/livekit/twirp/livekit.RoomService/ListRooms?access_token=$meeting_token")"
  check "toplantıyı silme" 204 "$(one_time -X DELETE "$meetings_url/$meeting_id")"
fi

# Sohbet (ADR-011): dosyalar panelin ara sunucusundan değil, doğrudan control plane'den geçer
chat_url="$PANEL_URL/api/control-plane/chat"
check "sohbet açık, panel üzerinden" 200 "$(one_time "$chat_url")"
if ! grep -q '"available":true' "$body"; then
  echo "HATA  sohbet kapalı görünüyor"
  failures=$((failures + 1))
fi
check "ikinci hesap" 201 "$(one_time -X POST -d '{"email":"e2e-sohbet@test.local","password":"e2e-sohbet-parolasi","name":"e2e"}' "$PANEL_URL/api/control-plane/auth/users")"
person_id=$(json_field id)
check "sohbet açma" 200 "$(one_time -X POST -d "{\"person\":\"$person_id\"}" "$chat_url/chats")"
chat_id=$(json_field id)
check "dosya yükleme, control-plane'e" 201 "$(http -X POST -H "Authorization: Bearer $token" -H 'Content-Type: text/plain' --data-binary 'e2e dosyası' "$CP_URL/api/v1/chat/chats/$chat_id/files?name=e2e.txt")"
file_id=$(json_field id)
check "dosyayla mesaj" 201 "$(one_time -X POST -d "{\"text\":\"e2e\",\"files\":[\"$file_id\"]}" "$chat_url/chats/$chat_id/messages")"
check "dosyanın adresi" 200 "$(one_time -X POST "$chat_url/files/$file_id/link")"
check "dosyayı açma" 200 "$(http "$CP_URL/api/v1/chat/open/$(json_field link)/e2e.txt")"
check "ikinci hesabı silme" 200 "$(one_time -X DELETE "$PANEL_URL/api/control-plane/auth/users/$person_id")"

if [ "$failures" -gt 0 ]; then
  echo "$failures kontrol başarısız"
  exit 1
fi
echo "Tüm kontroller geçti"
