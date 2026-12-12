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
| `control` | Control plane bağlantısı: kayıt, login, uzun yoklama, anahtar döndürme |
| `ostun` | Sistem TUN aygıtı (Windows Wintun, Linux tun, macOS utun), adres ve rota ayarı |
| `filter` | Control plane ACL'ini alıcı düğümde uygulayan durum takipli paket filtresi |
| `internal/config` | JSON yapılandırma ve anahtar dosyaları |
| `cmd/meshd` | Komut satırı ve yerel durum API'si |

Anahtar, STUN ve DERP protokolü `apps/derp` modülünden gelir (`go.mod` içinde
`replace uzek.local/derp => ../derp`).

## Şu anki sınırlar

- macOS (utun) kodu yazıldı ama bir Mac'te denenmedi.
- Linux'ta Tailscale de çalışıyorsa onun 100.64.0.0/10 politika yönlendirmesi bizim eş
  rotalarımızın önüne geçebilir; o durumda control plane'de başka bir mesh aralığı seçin.
- Paketleme (zip, deb, rpm), `meshctl` ve `/metrics` sonraki PR'da.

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

## Ağ yığını: userspace ya da sistem TUN aygıtı

`"tun": "userspace"` (varsayılan) ağ yığınını meshd'nin içinde çalıştırır (gVisor netstack):
yönetici yetkisi gerekmez, işletim sistemine bağdaştırıcı eklenmez; mesh'e yalnız meshd'nin
`/ping` ucu ulaşır. Testler ve sunucular için.

Başka bir değer sistem TUN aygıtının adıdır ve bütün makine mesh'i kullanır (yönetici/root
gerekir):

| Sistem | Aygıt | Adres ve rota | Not |
|--------|-------|---------------|-----|
| Windows | Wintun (`wintun.dll` meshd.exe'nin yanında) | winipcfg (IP Helper API) | Ada bağlı sabit GUID: yeniden başlatmada aynı bağdaştırıcı ve ağ profili. Güvenlik duvarına iki kural eklenir: bağdaştırıcıya gelen trafik ve meshd.exe'ye gelen UDP (`windows_firewall: false` ile kapatılır) |
| Linux | `/dev/net/tun` | iproute2 (`ip`) | |
| macOS | utun (ad çekirdekçe seçilir) | `ifconfig`, `route` | Mac'te denenmedi |

Adresler /32 ve /128 olarak verilir ve yalnız eşlerin adresleri aygıta yönlendirilir; 100.64.0.0/10'un
tamamı yönlendirilmez, çünkü bu aralığı operatör NAT'ı (CGNAT) ve Tailscale de kullanır.
IPv6 kapalı bir sistemde meshd IPv4 ile devam eder.

`state_dir` açılışta meshd'yi çalıştıran kullanıcıya (Windows'ta ayrıca SYSTEM ve
Administrators) kısıtlanır; içinde özel anahtarlar ve düğüm token'ı var.

Windows ajanı meshd'yi kendisi başlatır (`Agent:Mesh:Enabled`); ayrıntı için
`apps/agent-windows/src/UzakEkran.Agent.Mesh`. `scripts/windows-hazirla.ps1` meshd.exe'yi
derler ve imzası doğrulanmış `wintun.dll`'i indirir.

Testler:
- `scripts/e2e-control.sh`: Linux'ta parolasız sudo varsa üçüncü bir düğüm çekirdek TUN
  aygıtıyla çalışır; çekirdeğin ping'i tünelden geçer (CI'da zorunlu).
- `scripts/e2e-windows.ps1` (yönetici): Wintun bağdaştırıcısı, /32 rotalar, güvenlik duvarı
  kuralı, Windows ping'i iki yönde, yeniden başlatmada aynı adres ve GUID. CI'da
  "Mesh Windows E2E" işi çalıştırır.

## Control plane ile çalıştırma

Normal kullanım budur: adres, eşler, DERP haritası ve ACL control plane'den gelir.

```json
{
  "state_dir": "/var/lib/meshd",
  "control_url": "https://control.example.com",
  "enrollment_key": "<control plane'deki UZEK_ENROLLMENT_KEY>",
  "status_addr": "127.0.0.1:8181"
}
```

meshd ilk açılışta `state_dir` içine düğüm kimliğini (`node_id`, `machine.key`) ve
anahtarlarını yazar, kendini kaydeder, mesh adresini alır ve eşlerini uzun yoklamayla takip
eder. Control plane'de kayıt anahtarı tanımlı değilse mesh kapalıdır.

`apps/meshd/scripts/e2e-control.sh` bunu gerçek ikili dosyalarla dener (control plane,
istemci doğrulamalı DERP, iki meshd): kayıt, ping, ACL ile ping'in düşmesi, etiket kuralı,
DERP'in tanımadığı anahtarı reddetmesi. CI'da da çalışır.

ACL'i panelden ya da API'den değiştirin (`POST /api/v1/policy`); etiketler
`PUT /api/v1/nodes/<id>/tags {"tags":["server"]}`. Kural biçimi için
`apps/control-plane/config.yaml` içindeki `policy` açıklamasına bakın.

## Sabit eşlerle yerel deneme (control plane olmadan)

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
| `addresses` | Yalnız control plane olmadan: bu düğümün mesh adresleri (`100.64.0.0/10`, `fd7a:7a6b:6d73::/48`) |
| `mtu` | Varsayılan 1280 |
| `tun` | `userspace` (varsayılan) ya da sistem TUN aygıtının adı (`UzakMesh`, `uzakmesh0`) |
| `windows_firewall` | Windows'ta bağdaştırıcı için güvenlik duvarı kuralları (varsayılan `true`) |
| `derp_url`, `derp_insecure` | Ev DERP sunucusu (control plane ile isteğe bağlı: haritadakini geçersiz kılar); `insecure` yalnız test için TLS doğrulamasını kapatır |
| `stun_servers` | Dış adresi öğrenmek için STUN sunucuları |
| `status_addr` | Yerel API (`/status`, `/ping?ip=`); boşsa kapalı |
| `control_url` | Control plane adresi; verilirse `addresses` ve `peers` yazılmaz |
| `enrollment_key` | Kendi kaydı için anahtar (`UZEK_ENROLLMENT_KEY` ortam değişkeni de olur) |
| `token_file` | Windows ajanının yazdığı düğüm token'ı; verilirse meshd kendini kaydetmez |
| `hostname` | Control plane'e bildirilen ad (varsayılan: işletim sisteminin adı) |
| `peers[]` | Yalnız control plane olmadan: `name`, `public_key`, `disco_key`, `allowed_ips`, isteğe bağlı `derp_url` ve `endpoints` |
