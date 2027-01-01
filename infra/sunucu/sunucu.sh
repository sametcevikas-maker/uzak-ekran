#!/usr/bin/env bash
# Uzak Ekran'ın sunucu tarafını kiralık bir Ubuntu sunucuya kurar ve yönetir.
# Anlatım: docs/SUNUCU_KURULUMU.md
#
#   sudo ./sunucu.sh kur [--alan panel.ornek.com] [--eposta ben@ornek.com]
#                                     kurar; yeniden çalıştırmak ayarları uygular, veriye dokunmaz
#   sudo ./sunucu.sh durum            her parçayı denetler
#   sudo ./sunucu.sh telefon          telefonları listeler
#   sudo ./sunucu.sh telefon ekle <ad>    telefon için karekod gösterir
#   sudo ./sunucu.sh telefon sil <ad>
#   sudo ./sunucu.sh yedekle [--hepsi]    veritabanlarını (--hepsi: gönderilen dosyaları ve
#                                     toplantı kayıtlarını da) yedekler; her gece kendiliğinden çalışır
#   sudo ./sunucu.sh geri-yukle <yedek.tar.gz>
#                                     yedeği ya da eski sunucudan taşınan veriyi yükler
#   sudo ./sunucu.sh iki-adimi-kapat [e-posta]
#                                     telefonunu ve kurtarma kodlarını kaybeden (e-posta
#                                     yazılmazsa yönetici) yalnız şifreyle girer
#   sudo ./sunucu.sh guncelle         yeni sürümü indirir, yedek alır ve kurar
#   sudo ./sunucu.sh geri-al          son güncellemeden önceki sürüme döner
set -euo pipefail
export LC_ALL=C.UTF-8 # aşağıda çıktısı okunan programlar çevrilmiş yazmasın
cd "$(dirname "$(readlink -f "$0")")"

YEDEKLER=/var/backups/uzak-ekran
YEDEK_SAYISI=14
IMAJLAR=(control-plane derp panel meshd)
API=http://127.0.0.1:8080/api/v1
MESHD=http://127.0.0.1:41112

bilgi() { printf '\n\033[1m%s\033[0m\n' "$*"; }
uyari() { printf 'UYARI: %s\n' "$*" >&2; }
dur() { printf '\nDURDU: %s\n' "$*" >&2; exit 1; }

dc() { docker compose "$@"; }

# ------------------------------------------------------------------ .env

ayar() { sed -n "s/^$1=//p" .env 2>/dev/null | tail -1; }

ayar_yaz() { # ad değer
	local yeni
	yeni=$(mktemp .env.XXXXXX)
	# Değer ortamdan geçer: süreç listesinde görünmez, awk da içindeki \ işaretini yorumlamaz.
	AD=$1 DEGER=$2 awk 'BEGIN { ad = ENVIRON["AD"]; deger = ENVIRON["DEGER"] }
		index($0, ad "=") == 1 { if (!yazildi) print ad "=" deger; yazildi = 1; next }
		{ print }
		END { if (!yazildi) print ad "=" deger }' .env >"$yeni"
	chmod 600 "$yeni"
	mv "$yeni" .env
}

uret() { [ -n "$(ayar "$1")" ] || ayar_yaz "$1" "$(openssl rand -hex "$2")"; }

kurulu_olmali() { [ -n "$(ayar UZEK_TURN_SECRET)" ] || dur "Önce: sudo ./sunucu.sh kur"; }

# ------------------------------------------------------------------ kurulum

makineyi_denetle() {
	[ "$(uname -m)" = x86_64 ] || dur "Bu sunucu $(uname -m); imajlar x86_64 (Intel/AMD) içindir."
	. /etc/os-release
	[ "${ID:-}" = ubuntu ] || uyari "Ubuntu 24.04 ya da 26.04 için hazırlandı, burada ${PRETTY_NAME:-bilinmeyen bir sistem} var."
	local bos
	bos=$(df --output=avail -BG / | tail -1 | tr -dc 0-9)
	[ "$bos" -ge 15 ] || dur "Diskte $bos GB boş; en az 15 GB gerekir."
	command -v ss >/dev/null || return 0
	# Kendi caddy'miz çalışıyorsa portlar zaten onundur.
	if ! { command -v docker >/dev/null && docker ps -q --filter name=uzak-ekran-caddy | grep -q .; }; then
		local dolu
		dolu=$(ss -Hltnp '( sport = :80 or sport = :443 )' | head -1)
		[ -z "$dolu" ] || dur "80 ya da 443 portunu başka bir program kullanıyor; önce onu kapatın: $dolu"
	fi
}

programlari_kur() {
	local eksik=()
	for p in curl jq openssl git; do command -v $p >/dev/null || eksik+=("$p"); done
	command -v ip >/dev/null || eksik+=(iproute2)
	command -v docker >/dev/null || eksik+=(docker.io)
	docker compose version >/dev/null 2>&1 || eksik+=(docker-compose-v2)
	docker buildx version >/dev/null 2>&1 || eksik+=(docker-buildx)
	if [ ${#eksik[@]} -gt 0 ]; then
		bilgi "Kuruluyor: ${eksik[*]}"
		apt-get update -qq
		DEBIAN_FRONTEND=noninteractive apt-get install -y -qq "${eksik[@]}" >/dev/null ||
			dur "Programlar kurulamadı. Docker'ı docs.docker.com/engine/install adresindeki gibi kurup yeniden deneyin."
	fi
	docker info >/dev/null 2>&1 || systemctl enable --now docker >/dev/null 2>&1 || true
	docker info >/dev/null 2>&1 || dur "Docker çalışmıyor: systemctl status docker"
	local surum
	surum=$(docker compose version --short)
	# !override ve !reset 2.24.4 ile geldi; eskisi onları görmez ve portları internete açardı.
	[ "$(printf '%s\n' 2.24.4 "${surum#v}" | sort -V | head -1)" = 2.24.4 ] ||
		dur "Docker Compose $surum eski; en az 2.24.4 gerekir."
}

bellegi_tamamla() {
	# Panelin derlemesi ~1,5 GB ister; servisler de o sırada çalışır.
	local toplam
	toplam=$(awk '/^(MemTotal|SwapTotal):/ { t += $2 } END { print int(t / 1024) }' /proc/meminfo)
	[ "$toplam" -lt 3800 ] && [ ! -e /takas ] || return 0
	bilgi "Bellek az ($toplam MB): 4 GB takas alanı ekleniyor"
	fallocate -l 4G /takas && chmod 600 /takas && mkswap /takas >/dev/null && swapon /takas ||
		{ rm -f /takas; uyari "Takas alanı açılamadı; derleme belleğe sığmayabilir."; return 0; }
	grep -q '^/takas ' /etc/fstab || echo '/takas none swap sw 0 0' >>/etc/fstab
}

# Yalnız bir sağlayıcının iç ağında geçerli adresler
ozel_adres() {
	case $1 in
	10.* | 192.168.* | 127.* | 169.254.* | 172.1[6-9].* | 172.2[0-9].* | 172.3[01].*) return 0 ;;
	100.6[4-9].* | 100.[7-9][0-9].* | 100.1[01][0-9].* | 100.12[0-7].*) return 0 ;;
	esac
	return 1
}

adresleri_bul() {
	local alan yerel dns
	alan=$(ayar UZEK_DOMAIN)
	yerel=$(ip -4 route get 1.1.1.1 2>/dev/null | sed -n 's/.* src \([0-9.]*\).*/\1/p')
	[ -n "$yerel" ] || dur "Sunucunun IPv4 adresi bulunamadı."
	dns=$(getent ahostsv4 "$alan" | awk '{ print $1; exit }' || true)
	[ -n "$dns" ] || dur "$alan hiçbir adresi göstermiyor. Alan adının yönetim sayfasında $alan için bu sunucunun IP'siyle bir A kaydı ekleyin, birkaç dakika sonra yeniden deneyin."
	if ozel_adres "$yerel"; then
		# Sağlayıcı dış adresi yönlendiriyor: makine onu bilmez, alan adından alınır.
		! ozel_adres "$dns" || [ -n "$(ayar UZEK_CADDY_GLOBAL)" ] || dur "$alan internetten ulaşılamayan $dns adresini gösteriyor."
	elif [ "$dns" != "$yerel" ]; then
		dur "$alan $dns adresini gösteriyor, bu sunucunun adresi ise $yerel. A kaydını düzeltin (Cloudflare kullanıyorsanız turuncu bulutu kapatın: görüntü portları oradan geçmez), birkaç dakika sonra yeniden deneyin."
	fi
	if getent ahostsv6 "$alan" | awk '{ print $1 }' | grep -v '^::ffff:' | grep -q :; then
		uyari "$alan için AAAA (IPv6) kaydı da var. Röle ve toplantı yalnız IPv4'te çalışır; AAAA kaydını silin."
	fi
	ayar_yaz UZEK_LOCAL_IP "$yerel"
	ayar_yaz UZEK_PUBLIC_IP "$dns"
	ayar_yaz UZEK_LIVEKIT_NODE_IP "$dns"
}

ayarlari_yaz() { # alan eposta
	local alan=$1 eposta=$2
	umask 077
	[ -e .env ] || cp .env.example .env
	chmod 600 .env
	[ -n "$alan" ] || alan=$(ayar UZEK_DOMAIN)
	[ -n "$eposta" ] || eposta=$(ayar UZEK_ADMIN_EMAIL)
	[ -n "$alan" ] || read -rp "Panelin alan adı (örn. panel.ornek.com): " alan
	[ -n "$eposta" ] || read -rp "Yönetici e-postası (veri taşınacaksa eski panelin yöneticisi): " eposta
	alan=${alan#https://} alan=${alan%%/*} alan=${alan,,}
	[[ $alan =~ ^([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+[a-z0-9-]{2,}$ ]] || dur "\"$alan\" bir alan adı değil."
	[[ $eposta =~ ^[^[:space:]@\"\'\$\\]+@[^[:space:]@\"\'\$\\]+\.[^[:space:]@\"\'\$\\]+$ ]] || dur "\"$eposta\" bir e-posta adresi değil."
	ayar_yaz UZEK_DOMAIN "$alan"
	ayar_yaz UZEK_ADMIN_EMAIL "$eposta"
	uret UZEK_ADMIN_PASSWORD 12
	uret UZEK_JWT_SECRET 32
	uret UZEK_DERP_VERIFY_KEY 32
	uret UZEK_LIVEKIT_SECRET 32
	uret UZEK_TURN_SECRET 32
}

guvenlik_duvari() {
	# Toplantı ve röle UDP'sini kaçırmamak için LiveKit'in önerdiği arabellek
	printf 'net.core.rmem_max = 5000000\nnet.core.wmem_max = 5000000\n' >/etc/sysctl.d/90-uzak-ekran.conf
	sysctl -q -p /etc/sysctl.d/90-uzak-ekran.conf || true
	command -v ufw >/dev/null && ufw status | grep -q '^Status: active' || return 0
	bilgi "Güvenlik duvarında (ufw) portlar açılıyor"
	local p
	for p in 80/tcp 443 3478 49160:49359/udp 7881/tcp 7882/udp 41641/udp 51820/udp; do
		ufw allow "$p" comment 'Uzak Ekran' >/dev/null
	done
}

# Günlükler journald'dadır (docker-compose.yml). Süresi dolanı o siler; sunucunun
# kendi günlükleri de aynı yerdedir. journald günlükleri diskin en çok onda biri
# (en çok 4 GB) kadar tutar: yer dolarsa en eskiler süreleri dolmadan silinir.
gunluk_suresi() {
	local gun
	gun=$(ayar UZEK_LOG_DAYS)
	gun=${gun:-365}
	[[ $gun =~ ^[1-9][0-9]*$ ]] || dur "UZEK_LOG_DAYS \"$gun\" bir gün sayısı değil."
	[ -d /run/systemd/system ] || { uyari "systemd yok: günlükler süresi dolunca silinmeyecek."; return 0; }
	# Yukarıda konan umask 077 burada geçmesin: bu bir sır değil, herkes okuyabilsin.
	(
		umask 022
		mkdir -p /etc/systemd/journald.conf.d
		printf '[Journal]\nStorage=persistent\nMaxRetentionSec=%sday\nMaxFileSec=1day\n' "$gun" >/etc/systemd/journald.conf.d/uzak-ekran.conf
	)
	systemctl restart systemd-journald
}

derle() {
	bilgi "Derleniyor (ilk seferde 5-15 dakika sürer)"
	# Tek tek: küçük sunucuda hepsi birden belleğe sığmaz.
	local i
	for i in "${IMAJLAR[@]}"; do
		echo "  $i"
		dc --profile mesh build -q "$i"
	done
}

baslat() {
	bilgi "Başlatılıyor"
	ayar_yaz UZEK_CONFIG_HASH "$({
		cat docker-compose.yml Caddyfile control-plane.yaml derp.yaml
		grep '^UZEK_' .env | grep -v '^UZEK_CONFIG_HASH=\|^UZEK_MESH_ENROLLMENT_KEY='
	} | sha256sum | cut -c1-16)"
	dc up -d --no-build --remove-orphans --wait --wait-timeout 240 || {
		dc ps
		uyari "Servisler ayağa kalkmadı. Ayrıntı: docker compose logs --tail 50"
		return 1
	}
}

# ------------------------------------------------------------------ control plane

# Alt kabuklarda ($(...), boru) alınan anahtar kaybolur: istek yapan komutlar önce
# giris çağırır, yoksa iki adımlı girişin kodu her istekte yeniden sorulurdu.
TOKEN=
giris() {
	[ -z "$TOKEN" ] || return 0
	local yanit bilet kod
	yanit=$(EPOSTA=$(ayar UZEK_ADMIN_EMAIL) PAROLA=$(ayar UZEK_ADMIN_PASSWORD) \
		jq -n '{email: env.EPOSTA, password: env.PAROLA}' |
		curl -fsS --max-time 15 -H 'Content-Type: application/json' -d @- "$API/auth/login") ||
		dur "Panele yönetici olarak girilemedi. Yukarıda 429 yazıyorsa hesaba çok yanlış şifre denenmiş: 'docker compose restart control-plane' sayacı sıfırlar, sonra yeniden deneyin. Değilse: docker compose logs control-plane"
	# Yöneticinin iki adımlı girişi açıksa şifre yalnız bir bilet verir (docs/adr/022).
	bilet=$(jq -r '.ticket // empty' <<<"$yanit")
	if [ -n "$bilet" ]; then
		read -rp "Yönetici hesabının iki adımlı giriş kodu: " kod </dev/tty || dur "Yönetici hesabında iki adımlı giriş açık: bu komutu terminalden çalıştırın."
		yanit=$(BILET=$bilet KOD=$kod jq -n '{ticket: env.BILET, code: env.KOD}' |
			curl -fsS --max-time 15 -H 'Content-Type: application/json' -d @- "$API/auth/login/code") ||
			dur "Kod kabul edilmedi. Uygulamada yeni kod çıkınca yeniden deneyin."
	fi
	TOKEN=$(jq -r .access_token <<<"$yanit")
}

istek() { # yöntem yol [gövde]
	giris
	# Token ve gövde komut satırında görünmesin diye curl'e standart girdiden verilir.
	{
		printf 'header = "Authorization: Bearer %s"\nheader = "Content-Type: application/json"\n' "$TOKEN"
		[ -z "${3:-}" ] || printf 'data = %s\n' "$(jq -Rn --arg g "$3" '$g')"
	} | curl -fsS --max-time 15 -K - -X "$1" "$API$2"
}

kayit_anahtari() { istek POST /enrollment-keys "$(jq -nc --arg e "$1" '{label: $e, expires_in: 3600}')" | jq -r .key; }

mesh_onayla() { # düğüm kimliği [etiket]
	local i
	for i in $(seq 1 30); do
		if istek GET /mesh/nodes | jq -e --arg id "$1" '.nodes[] | select(.node_id == $id)' >/dev/null; then
			[ -z "${2:-}" ] || istek PUT "/nodes/$1/tags" "$(jq -nc --arg e "$2" '{tags: [$e]}')" >/dev/null
			istek POST "/mesh/nodes/$1/approve" '{}' >/dev/null
			return 0
		fi
		sleep 1
	done
	return 1
}

mesh_kur() {
	bilgi "Sunucu mesh ağına ekleniyor"
	local kimlik="" i
	giris
	# Kimlik meshd'nin kendi klasöründedir; ilk kurulumda henüz yoktur.
	kimlik=$(dc --profile mesh run --rm --no-deps -T --entrypoint cat meshd /var/lib/uzakmesh/node_id 2>/dev/null | tr -d '\r\n' || true)
	if [ -z "$kimlik" ] || ! istek GET "/nodes/$kimlik" >/dev/null 2>&1; then
		ayar_yaz UZEK_MESH_ENROLLMENT_KEY "$(kayit_anahtari "bu sunucu")"
	fi
	ayar_yaz COMPOSE_PROFILES mesh
	dc up -d meshd
	kimlik=
	for i in $(seq 1 60); do
		kimlik=$(dc exec -T meshd cat /var/lib/uzakmesh/node_id 2>/dev/null | tr -d '\r\n' || true)
		[ -n "$kimlik" ] && break
		sleep 1
	done
	[ -n "$kimlik" ] && mesh_onayla "$kimlik" sunucu && dc up -d --wait --wait-timeout 60 meshd || { uyari "Sunucu mesh ağına katılamadı: docker compose logs meshd. Panel ve toplantılar bundan etkilenmez."; return 0; }
}

# ------------------------------------------------------------------ komutlar

kur() {
	local alan="" eposta=""
	while [ $# -gt 0 ]; do
		case $1 in
		--alan) alan=${2:-}; shift 2 ;;
		--eposta) eposta=${2:-}; shift 2 ;;
		*) dur "Bilinmeyen seçenek: $1" ;;
		esac
	done
	makineyi_denetle
	programlari_kur
	ayarlari_yaz "$alan" "$eposta"
	adresleri_bul
	bellegi_tamamla
	guvenlik_duvari
	gunluk_suresi
	derle
	baslat
	mesh_kur
	gece_yedegi
	durum || true
	cat <<SON

Panel:    https://$(ayar UZEK_DOMAIN)
Yönetici: $(ayar UZEK_ADMIN_EMAIL)
Parola:   $PWD/.env dosyasında (sudo grep ADMIN_PASSWORD .env)

Sağlayıcının kendi güvenlik duvarı varsa bu portlar orada da açık olmalı:
  TCP 80, 443, 3478, 7881    UDP 443, 3478, 7882, 41641, 51820, 49160-49359
SON
}

SORUN=0
denetle() { # ad komut...
	local ad=$1
	shift
	if "$@" >/dev/null 2>&1; then echo "  tamam  $ad"; else
		echo "  HATA   $ad"
		SORUN=1
	fi
}

servis_saglam() {
	[ "$(dc ps --format json "$1" | jq -rs 'flatten | .[0] | if .State == "running" and (.Health == "" or .Health == "healthy") then "evet" else "hayır" end')" = evet ]
}

disariya_kapali() { # port
	! ss -Hltn "sport = :$1" | awk '{ print $4 }' | grep -qv '^\(127\.0\.0\.1\|\[::1\]\):'
}

# meshd control plane'e giremese de çalışır görünür; asıl bakılacak yer bağlantısıdır.
mesh_bagli() {
	local i
	for i in $(seq 1 10); do
		curl -fsS --max-time 5 "$MESHD/status" | jq -e '.control.connected and any(.derp[]?; .connected)' >/dev/null && return 0
		sleep 1
	done
	return 1
}

stun_yanitliyor() { dc exec -T coturn turnutils_stunclient -p 3478 "$(ayar UZEK_LOCAL_IP)" | grep -qi 'reflexive addr'; }

durum() {
	kurulu_olmali
	local alan bitis p s
	alan=$(ayar UZEK_DOMAIN)
	SORUN=0
	bilgi "Durum: $alan"
	for s in caddy control-plane panel guacd livekit derp coturn; do denetle "$s" servis_saglam "$s"; done
	[ -z "$(ayar COMPOSE_PROFILES)" ] || denetle "meshd (telefon geçidi)" servis_saglam meshd
	# Sertifika ilk kurulumda birkaç saniye sonra gelir.
	denetle "https ve sertifika" curl -fsS --retry 12 --retry-delay 5 --retry-all-errors --max-time 10 "https://$alan/healthz"
	denetle "panel sayfası" curl -fsS --max-time 10 "https://$alan/"
	denetle "STUN/TURN" stun_yanitliyor
	[ -z "$(ayar COMPOSE_PROFILES)" ] || denetle "sunucu mesh ağına bağlı" mesh_bagli
	for p in 8080 3000 8081 7880 4822; do denetle "$p portu dışarıya kapalı" disariya_kapali "$p"; done
	bitis=$(echo | openssl s_client -connect "$alan:443" -servername "$alan" 2>/dev/null | openssl x509 -noout -enddate 2>/dev/null | cut -d= -f2 || true)
	[ -z "$bitis" ] || echo "  Sertifika $(date -d "$bitis" +%d.%m.%Y) tarihine kadar geçerli (kendiliğinden yenilenir)"
	echo "  Disk: $(df -h --output=avail / | tail -1 | tr -d ' ') boş, son yedek: $(ls -t "$YEDEKLER"/*.tar.gz 2>/dev/null | head -1 || true)"
	return $SORUN
}

telefon_kimligi() { curl -fsS "$MESHD/phones" | jq -r --arg ad "$1" '.phones[]? | select(.name == $ad) | .node_id // "kayitsiz"'; }

telefon() {
	kurulu_olmali
	[ -n "$(ayar COMPOSE_PROFILES)" ] || dur "Sunucu mesh ağında değil. Önce: sudo ./sunucu.sh kur"
	case ${1:-} in
	"") dc exec -T meshd meshctl telefon ;;
	ekle)
		local ad=${2:-} kimlik
		[[ $ad =~ ^[A-Za-z0-9][A-Za-z0-9-]{0,30}$ ]] || dur "Telefona harf, rakam ve tireden oluşan bir ad verin, örn. samet-iphone"
		giris
		dc exec -T meshd meshctl telefon ekle "$ad" -anahtar "$(kayit_anahtari "telefon: $ad")" -adres "$(ayar UZEK_DOMAIN)" -sunucu
		kimlik=$(telefon_kimligi "$ad")
		# Onayı burada vermek ek bir yetki değildir: karekodu yalnız root üretebilir.
		mesh_onayla "$kimlik" && echo "$ad mesh ağında onaylandı." ||
			uyari "$ad onaylanamadı; panelde Mesh Ağı sayfasından onaylayın."
		;;
	sil)
		local ad=${2:-} kimlik
		kimlik=$(telefon_kimligi "$ad")
		[ -n "$kimlik" ] || dur "\"$ad\" adında telefon yok. Telefonlar: sudo ./sunucu.sh telefon"
		giris
		dc exec -T meshd meshctl telefon sil "$ad" >/dev/null
		# Kaydı da silinir: anahtarı ele geçse bile yeniden katılamaz. Eski bir yedeğe
		# dönülünce sunucu telefonu tanımıyor olabilir; o zaman silinecek kayıt yoktur.
		[ "$kimlik" = kayitsiz ] || istek DELETE "/nodes/$kimlik" >/dev/null || dur "$ad bağlanamaz ama kaydı silinemedi: panelde Cihaz Kaydı sayfasından silin."
		echo "$ad silindi."
		;;
	*) dur "Kullanım: telefon | telefon ekle <ad> | telefon sil <ad>" ;;
	esac
}

yedekle() {
	kurulu_olmali
	local dosya cikti ne=(.yedek mesh-state.json)
	umask 077
	mkdir -p "$YEDEKLER"
	dosya=$YEDEKLER/uzak-ekran-$(date +%Y%m%d-%H%M%S)
	if [ "${1:-}" = --hepsi ]; then
		dosya+=-hepsi
		ne+=(chat-files meeting-recordings)
	fi
	# Çalışan veritabanı dosyası kopyalanamaz (yarım kalır): control plane tutarlı
	# bir kopyasını .yedek klasörüne çıkarır.
	dc exec -T control-plane rm -rf /app/data/.yedek
	cikti=$(dc exec -T control-plane /app/control-plane -config /app/config.yaml -backup /app/data/.yedek 2>&1) ||
		dur "Yedek alınamadı: $cikti"
	dc exec -T control-plane sh -c 'cd /app/data && for n; do [ ! -e "$n" ] || echo "$n"; done | tar -czf - -T -' - "${ne[@]}" >"$dosya.yarim"
	dc exec -T control-plane rm -rf /app/data/.yedek
	gzip -t "$dosya.yarim"
	mv "$dosya.yarim" "$dosya.tar.gz"
	echo "Yedek: $dosya.tar.gz ($(du -h "$dosya.tar.gz" | cut -f1))"
	# Yalnız gece yedekleri eskiyince silinir; --hepsi ile alınanlara dokunulmaz.
	find "$YEDEKLER" -name 'uzak-ekran-*.tar.gz' ! -name '*-hepsi.tar.gz' | sort -r | tail -n +$((YEDEK_SAYISI + 1)) | xargs -r rm --
}

gece_yedegi() {
	[ -d /run/systemd/system ] || { uyari "systemd yok: gece yedeği kurulmadı."; return 0; }
	cat >/etc/systemd/system/uzak-ekran-yedek.service <<BIRIM
[Unit]
Description=Uzak Ekran yedeği
[Service]
Type=oneshot
ExecStart=$PWD/sunucu.sh yedekle
BIRIM
	cat >/etc/systemd/system/uzak-ekran-yedek.timer <<BIRIM
[Unit]
Description=Uzak Ekran gece yedeği
[Timer]
OnCalendar=*-*-* 04:00 Europe/Istanbul
Persistent=true
[Install]
WantedBy=timers.target
BIRIM
	systemctl daemon-reload
	systemctl enable -q --now uzak-ekran-yedek.timer
}

geri_yukle() {
	kurulu_olmali
	local dosya=${1:-} liste
	[ -f "$dosya" ] || dur "Kullanım: geri-yukle <yedek.tar.gz>"
	dosya=$(readlink -f "$dosya")
	liste=$(tar -tzf "$dosya") || dur "$dosya açılamıyor; dosya yarım kopyalanmış olabilir."
	grep -qE '^(\./)?(\.yedek/)?uzek\.db$' <<<"$liste" || dur "$dosya bir Uzak Ekran yedeği değil (içinde uzek.db yok)."
	if [ "${2:-}" != --evet ]; then
		echo "Bu sunucudaki hesaplar, bilgisayarlar, sohbetler ve toplantılar $dosya içindekilerle DEĞİŞTİRİLECEK."
		read -rp "Şu anki veri önce yedeklenir. Sürsün mü? (evet/hayır) " yanit
		[ "$yanit" = evet ] || dur "Hiçbir şey değiştirilmedi."
	fi
	yedekle
	bilgi "Veri yükleniyor"
	dc stop control-plane
	# Yedekte olmayan klasörler (gece yedeğinde dosyalar yoktur) olduğu gibi kalır.
	dc run --rm --no-deps -T --user root --cap-add DAC_OVERRIDE --cap-add CHOWN --entrypoint sh -v "$dosya:/yedek.tar.gz:ro" control-plane -euc '
		cd /app/data
		rm -rf .yedek *.db *.db-wal *.db-shm mesh-state.json
		for d in chat-files meeting-recordings; do
			if tar -tzf /yedek.tar.gz | grep -qE "^(\./)?$d/"; then rm -rf "$d"; fi
		done
		tar -xzf /yedek.tar.gz
		if [ -d .yedek ]; then mv .yedek/*.db .; rm -rf .yedek; fi
		chown -R appuser:appuser .
	' || dur "Veri yüklenemedi. Önceki veri: $YEDEKLER"
	baslat
	# Yüklenen veri bu sunucunun mesh düğümünü tanımıyor olabilir.
	mesh_kur
	durum
}

iki_adimi_kapat() {
	kurulu_olmali
	local eposta=${1:-$(ayar UZEK_ADMIN_EMAIL)} cikti sonuc=0
	# Çalışan control plane kimde açık olduğunu bellekte tutar, değişikliği görmezdi.
	dc stop control-plane
	cikti=$(dc run --rm --no-deps -T control-plane -config /app/config.yaml -two-factor-off "$eposta" 2>&1) || sonuc=$?
	baslat
	[ "$sonuc" = 0 ] || dur "$eposta için iki adımlı giriş kapatılamadı: $(tail -1 <<<"$cikti")"
	echo "$eposta artık yalnız şifresiyle girebilir."
}

depo() { git -c safe.directory='*' "$@"; }

guncelle() {
	kurulu_olmali
	local i eski
	eski=$(depo rev-parse HEAD)
	bilgi "Yeni sürüm indiriliyor"
	depo pull --ff-only || dur "İndirilemedi."
	if [ "$eski" = "$(depo rev-parse HEAD)" ]; then
		echo "Zaten güncel."
		return 0
	fi
	yedekle
	for i in "${IMAJLAR[@]}"; do docker tag "uzak-ekran-$i:latest" "uzak-ekran-$i:onceki"; done
	ayar_yaz UZEK_PREVIOUS_VERSION "$eski"
	# İndirilen betik bu dosyanın yerine geçti: işi yenisi sürdürür.
	exec ./sunucu.sh kur
}

geri_al() {
	kurulu_olmali
	local i onceki
	onceki=$(ayar UZEK_PREVIOUS_VERSION)
	[ -n "$onceki" ] || dur "Önceki sürüm yok: bu sunucu hiç güncellenmemiş."
	for i in "${IMAJLAR[@]}"; do
		docker image inspect "uzak-ekran-$i:onceki" >/dev/null 2>&1 || dur "uzak-ekran-$i imajının önceki sürümü silinmiş."
	done
	# Ayar dosyaları da imajlarla birlikte döner; "guncelle" yeniden ileri alır.
	depo reset -q --keep "$onceki" || dur "Önceki sürümün dosyalarına dönülemedi."
	for i in "${IMAJLAR[@]}"; do docker tag "uzak-ekran-$i:onceki" "uzak-ekran-$i:latest"; done
	baslat || dur "Önceki sürüm yeni veriyi açamıyor olabilir. Güncellemeden hemen önceki yedeği yükleyin: ls -t $YEDEKLER; sudo ./sunucu.sh geri-yukle <dosya>"
	durum
}

yardim() { sed -n '2,/^set /{/^#/s/^# \{0,1\}//p}' sunucu.sh; }

ana() {
	local komut=${1:-}
	[ $# -eq 0 ] || shift
	case $komut in
	kur | durum | telefon | yedekle | geri-yukle | iki-adimi-kapat | guncelle | geri-al)
		[ "$(id -u)" = 0 ] || dur "Yönetici yetkisi gerekli: sudo ./sunucu.sh $komut"
		"${komut//-/_}" "$@"
		;;
	*)
		yardim
		[ -z "$komut" ] || exit 2
		;;
	esac
}

# Dosya baştan sona okunduktan sonra çalışır: "guncelle" bu dosyayı değiştirebilir.
ana "$@"; exit
