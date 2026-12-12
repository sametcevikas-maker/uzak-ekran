#!/usr/bin/env bash
# meshd + meshctl arşivlerini üretir (Linux ve macOS; Windows'ta meshd ajanın
# içinde gelir: apps/agent-windows/paketle.ps1).
#   apps/meshd/scripts/paketle.sh [sürüm]
# Çıktı: apps/meshd/dist/uzakmesh-<sürüm>-<os>-<mimari>.tar.gz ve SHA256SUMS.
set -euo pipefail

SURUM=${1:-dev}
cd "$(dirname "$0")/.."
OUT=dist
rm -rf "$OUT"
mkdir -p "$OUT"

for target in linux/amd64 linux/arm64 darwin/amd64 darwin/arm64; do
	os=${target%/*}
	arch=${target#*/}
	name=uzakmesh-$SURUM-$os-$arch
	dir=$OUT/$name
	mkdir -p "$dir"
	for cmd in meshd meshctl; do
		CGO_ENABLED=0 GOOS=$os GOARCH=$arch go build -trimpath \
			-ldflags "-s -w -X main.version=$SURUM" -o "$dir/$cmd" "./cmd/$cmd"
	done
	cp packaging/BENIOKU.md "$dir/"
	if [ "$os" = linux ]; then
		cp packaging/linux/uzakmesh.service packaging/linux/meshd.json "$dir/"
		install -m 0755 packaging/linux/kur.sh "$dir/kur.sh"
	else
		cp packaging/macos/meshd.json "$dir/"
	fi
	tar -C "$OUT" --owner=0 --group=0 -czf "$OUT/$name.tar.gz" "$name"
	rm -rf "$dir"
	echo "$OUT/$name.tar.gz"
done

(cd "$OUT" && sha256sum ./*.tar.gz | sed 's# \./# #' > SHA256SUMS)
cat "$OUT/SHA256SUMS"
