#!/bin/sh
# meshd'yi bu arşivden kurar: /usr/local/bin/{meshd,meshctl},
# /etc/uzakmesh/meshd.json (varsa dokunmaz) ve systemd servisi "uzakmesh".
#   sudo ./kur.sh           kurar ya da ikili dosyaları günceller
#   sudo ./kur.sh kaldir    servisi ve ikili dosyaları kaldırır (/etc/uzakmesh ve
#                           /var/lib/uzakmesh kalır; düğüm kimliği orada)
set -eu
cd "$(dirname "$0")"

if [ "$(id -u)" != 0 ]; then
	echo "root gerekli: sudo $0 $*" >&2
	exit 1
fi

if [ "${1:-}" = kaldir ]; then
	systemctl disable --now uzakmesh 2>/dev/null || true
	rm -f /etc/systemd/system/uzakmesh.service /usr/local/bin/meshd /usr/local/bin/meshctl
	systemctl daemon-reload
	echo "Kaldırıldı. Yapılandırma /etc/uzakmesh'te, düğüm kimliği /var/lib/uzakmesh'te duruyor."
	exit 0
fi

command -v ip >/dev/null || { echo "ip(8) bulunamadı: iproute2 paketini kurun" >&2; exit 1; }

install -m 0755 meshd meshctl /usr/local/bin/
install -d -m 0755 /etc/uzakmesh
if [ ! -e /etc/uzakmesh/meshd.json ]; then
	# Kayıt anahtarı içerir: yalnız root okur.
	install -m 0600 meshd.json /etc/uzakmesh/meshd.json
	yeni=1
fi
install -m 0644 uzakmesh.service /etc/systemd/system/uzakmesh.service
systemctl daemon-reload

if [ "${yeni:-0}" = 1 ]; then
	echo "Kuruldu. /etc/uzakmesh/meshd.json içinde control_url ve enrollment_key'i"
	echo "düzenleyin, sonra: sudo systemctl enable --now uzakmesh"
else
	systemctl try-restart uzakmesh
	echo "Güncellendi (yapılandırmaya dokunulmadı)."
fi
echo "Durum: meshctl status"
