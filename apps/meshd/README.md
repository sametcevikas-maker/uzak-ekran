# meshd — UzakEkran mesh VPN servisi

`meshd`, Faz 1 mesh VPN'inin veri düzlemidir. Resmi
[wireguard-go](https://git.zx2c4.com/wireguard-go) üzerine kurulu bir WireGuard düğümüdür;
eşlerine önce doğrudan UDP ile (NAT delme) ulaşmayı dener, olmazsa DERP rölesi üzerinden
devam eder. Tasarım ve gerekçeler: [ADR-004](../../docs/adr/004-mesh-vpn-wireguard-go.md).

## Paketler

| Paket | Görev |
|-------|-------|
| `engine` | wireguard-go cihazını kurar, eş listesini UAPI ile günceller, durum verir |
| `magicbind` | WireGuard'ın `conn.Bind`'ı: tek UDP soketinde WireGuard + STUN + disco; yol seçimi, DERP yedeği, el sıkışma bekçisi |
| `disco` | Düğümler arası şifreli keşif mesajları (Ping, Pong, CallMeMaybe) |
| `internal/config` | JSON yapılandırma ve anahtar dosyaları |
| `cmd/meshd` | Komut satırı ve yerel durum API'si |

Anahtar, STUN ve DERP protokolü `apps/derp` modülünden gelir (`go.mod` içinde
`replace uzek.local/derp => ../derp`).

## Şu anki sınırlar

- Ağ yığını yalnızca `"tun": "userspace"` (gVisor netstack). Mesh trafiği meshd'nin içinde
  kalır; işletim sistemine ağ bağdaştırıcısı eklenmez, yönetici yetkisi gerekmez. Windows
  Wintun desteği sonraki PR'da gelir.
- Eşler yapılandırma dosyasında elle yazılır. Control plane'den eş listesi alma
  (kayıt, IP havuzu, ACL) sonraki PR'da gelir.

## Derleme ve test

```bash
cd apps/meshd
go build ./cmd/meshd
go vet ./...
go test -race ./...        # engine testleri ~45 sn sürer
```

`engine` testleri iki ve üç düğümlü mesh'i tek süreçte kurar (gerçek UDP soketleri, gerçek
DERP sunucusu, netstack): doğrudan yolun bulunması, UDP kapalıyken yalnız DERP, DERP'e düşüş
ve geri dönüş (2 sn altı kesinti), WireGuard'ı düşüren yoldan kaçış, eş silme ve geri ekleme.

Çapraz derleme (cgo gerekmez):

```bash
GOOS=windows GOARCH=amd64 go build -o meshd.exe ./cmd/meshd
GOOS=darwin  GOARCH=arm64 go build ./cmd/meshd
```

## İki düğümle yerel deneme

1. DERP sunucusunu TLS'siz başlatın. `apps/derp/config.yaml` dosyasını `derp-local.yaml`
   olarak kopyalayıp `tls.mode: "off"` ve `private_key_file: "./derp-server.key"` yapın:

   ```bash
   cd apps/derp && go run . -config derp-local.yaml   # HTTP :8081, STUN :3478
   ```

2. Her düğüm için anahtar üretin (`meshd genkey`). Disco anahtarı için de aynı komutu
   kullanın; ya da anahtarları boş bırakın, meshd `state_dir` içine `node.key` ve
   `disco.key` yazar ve açılışta açık anahtarları loglar.

3. A düğümü için `a.json`:

   ```json
   {
     "state_dir": "./state-a",
     "listen_port": 41641,
     "addresses": ["100.64.0.1/32"],
     "derp_url": "ws://127.0.0.1:8081/derp",
     "stun_servers": ["127.0.0.1:3478"],
     "status_addr": "127.0.0.1:8181",
     "peers": [
       {
         "name": "b",
         "public_key": "<B node açık anahtarı>",
         "disco_key": "<B disco açık anahtarı>",
         "allowed_ips": ["100.64.0.2/32"]
       }
     ]
   }
   ```

   B için aynısını adresleri, portları ve anahtarları değiştirerek yazın.

4. Çalıştırın ve deneyin:

   ```bash
   meshd -config a.json
   meshd -config b.json
   curl 'http://127.0.0.1:8181/ping?ip=100.64.0.2'   # netstack üzerinden ICMP echo
   curl  http://127.0.0.1:8181/status                # yol: direct | derp, gecikme, sayaçlar
   ```

Aynı makinedeki iki düğüm birbirini makinenin yerel ağ adresinden bulur ve yol `direct`
olur. DERP yolunu görmek için B'nin UDP portunu güvenlik duvarında kapatın.

## Yapılandırma alanları

| Alan | Açıklama |
|------|----------|
| `state_dir` | Üretilen anahtarların klasörü |
| `private_key`, `disco_key` | İsteğe bağlı; boşsa `state_dir` içinden okunur ya da üretilir |
| `listen_port` | WireGuard + disco UDP portu (0: rastgele) |
| `addresses` | Bu düğümün mesh adresleri (`100.64.0.0/10`, `fd7a:7a6b:6d73::/48`) |
| `mtu` | Varsayılan 1280 |
| `tun` | Şimdilik yalnız `userspace` |
| `derp_url`, `derp_insecure` | Ev DERP sunucusu; `insecure` yalnız test için TLS doğrulamasını kapatır |
| `stun_servers` | Dış adresi öğrenmek için STUN sunucuları |
| `status_addr` | Yerel API (`/status`, `/ping?ip=`); boşsa kapalı |
| `peers[]` | `name`, `public_key`, `disco_key`, `allowed_ips`, isteğe bağlı `derp_url` ve `endpoints` |
