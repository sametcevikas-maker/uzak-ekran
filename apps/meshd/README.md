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
| `phones` | WireGuard uygulamasıyla bağlanan telefon ve tabletler: her telefona bir mesh düğümü ve ortak WireGuard portu ([ADR-012](../../docs/adr/012-telefon-gecidi.md)) |
| `internal/phonesim` | Testlerde telefonun yerine geçen düz WireGuard istemcisi |
| `internal/config` | JSON yapılandırma ve anahtar dosyaları |
| `speedtest` | İki düğüm arasında tünel üzerinden UDP hız ölçümü (mesh adresinde 41113/udp) |
| `cmd/meshd` | Komut satırı ve yerel durum API'si (`/status`, `/metrics`, `/ping`, `/speed`, `/phones`) |
| `cmd/meshctl` | Durum aracı: `status`, `ping`, `hiz`, `telefon`, `metrics`, `version` |

Anahtar, STUN ve DERP protokolü `apps/derp` modülünden gelir (`go.mod` içinde
`replace uzek.local/derp => ../derp`).

## Şu anki sınırlar

- macOS (utun) kodu yazıldı ama bir Mac'te denenmedi.
- Linux'ta Tailscale de çalışıyorsa onun 100.64.0.0/10 politika yönlendirmesi bizim eş
  rotalarımızın önüne geçebilir; o durumda control plane'de başka bir mesh aralığı seçin.
- deb/rpm paketi ve macOS launchd servisi yok; Linux için tar.gz + systemd servisi var.
- Varsayılan ACL (`*→*`) onaylı düğümlerin hepsini birbirine açar; daraltmak için
  `policy` kullanın. Boş kural listesi hiçbir şeye izin vermez.
- Ağ değişiminde (ör. Wi-Fi'dan hotspot'a) kesinti 12 Aralık saha testinde ~6 sn sürdü; sonradan
  eklenen hızlı DERP yenilemesi yalnız laboratuvarda ölçüldü (1 sn'nin altında).

- Telefon ve tablet yalnız düz WireGuard istemcisiyle laboratuvarda denendi; gerçek telefonla ve
  modemde port yönlendirmeyle denenmedi.

İki gerçek PC ile saha testi betikleri ve ölçüm yöntemi: [scripts/saha/BENIOKU.md](scripts/saha/BENIOKU.md).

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
| Windows | Wintun (`wintun.dll` meshd.exe'nin yanında) | winipcfg (IP Helper API) | Ada bağlı sabit GUID: yeniden başlatmada aynı bağdaştırıcı ve ağ profili. Güvenlik duvarı: meshd.exe'ye gelen UDP ve bağdaştırıcıda ping her zaman açılır, `windows_firewall_app` verilirse o programın UDP'si de; bağdaştırıcıya gelen her bağlantıyı açan kural yalnız `windows_firewall: true` ile eklenir |
| Linux | `/dev/net/tun` | iproute2 (`ip`) | |
| macOS | utun (ad çekirdekçe seçilir) | `ifconfig`, `route` | Mac'te denenmedi |

Adresler /32 ve /128 olarak verilir ve yalnız eşlerin adresleri aygıta yönlendirilir; 100.64.0.0/10'un
tamamı yönlendirilmez, çünkü bu aralığı operatör NAT'ı (CGNAT) ve Tailscale de kullanır.
IPv6 kapalı bir sistemde meshd IPv4 ile devam eder.

Windows'ta `windows_firewall` kapalıyken (varsayılan) bağdaştırıcı "tanımlanmamış ağ"
(genel profil) sayılır: mesh'ten yalnız ping, `windows_firewall_app`'teki program ve güvenlik
duvarının genel ağlarda izin verdiği servisler erişilebilir. Windows ajanı oraya kendini yazar:
uzak ekranın görüntüsünü alacak telefonun adresini ajan bilmez, ilk paket telefondan gelmelidir.
Mesh ACL'i her durumda meshd'nin paket filtresinde uygulanır.

`state_dir` açılışta kısıtlanır; içinde özel anahtarlar ve düğüm token'ı var. Linux/macOS'ta
0700. Windows'ta yalnız SYSTEM ve Administrators erişir ve meshd yönetici olarak çalışıyorsa
sahibi Administrators yapılır; yönetici olmayan (userspace) meshd kendi kullanıcısını ekler.

Windows ajanı meshd'yi kendisi başlatır (`Agent:Mesh:Enabled`, varsayılan açık); meshd.exe,
meshctl.exe ve wintun.dll ajanın içinde gelir. Ayrıntı:
`apps/agent-windows/src/UzakEkran.Agent.Mesh`. `scripts/windows-hazirla.ps1` meshd.exe ve
meshctl.exe'yi derler, `wintun.dll`'i indirir (zip SHA-256'sı sabit, imza "WireGuard LLC").

Testler:
- `scripts/e2e-control.sh`: Linux'ta parolasız sudo varsa üçüncü bir düğüm çekirdek TUN
  aygıtıyla çalışır; çekirdeğin ping'i tünelden geçer (CI'da zorunlu). `E2E_SYSTEMD=1` ve
  `E2E_PAKET=<linux-amd64 arşivi>` ile paketlenmiş meshd systemd servisi olarak kurulup
  denenir (CI'da; makinedeki `/etc/uzakmesh`'i siler, yalnız atılacak makinelerde açın).
- `scripts/e2e-windows.ps1` (yönetici): Wintun bağdaştırıcısı, /32 rotalar, güvenlik duvarı
  kuralı, Windows ping'i iki yönde, yeniden başlatmada aynı adres ve GUID, telefondan gelen
  UDP'nin yalnız `windows_firewall_app`'teki programa geçmesi. CI'da
  "Mesh Windows E2E" işi çalıştırır.

## Durum, meshctl ve ölçümler

`status_addr` (ajan ve paketlerde `127.0.0.1:41112`) yerel bir HTTP API'dir. Yalnız loopback
Host adlarına yanıt verir; `/phones`'u değiştirmek dışında kimlik doğrulaması yoktur, bu yüzden
loopback dışına açmayın.

| Uç | Ne verir |
|----|----------|
| `GET /status` | Motor, eşler, DERP ve control plane durumu (JSON) |
| `GET /metrics` | Aynısı Prometheus metin biçiminde |
| `GET /ping?ip=` | userspace kipinde tünel üzerinden ICMP; TUN kipinde 503 (sistem ping'ini kullanın) |
| `POST /speed?ip=` | O eşle hız ölçümü (~15 sn, JSON); `X-Uzak-Mesh` başlığı ister, böylece bir web sayfası başlatamaz |
| `GET /phones` | Bu düğüm üzerinden bağlanan telefonlar |
| `POST /phones`, `DELETE /phones/<ad>` | Telefon ekler (WireGuard ayarını bir kez verir) ya da siler. `X-Uzak-Mesh-Token` başlığında `state_dir/admin.token`'daki değeri ister; dosyayı yalnız yönetici okur ve her açılışta değişir. Yollamadan önce `GET /phones`'a `X-Uzak-Mesh-Nonce` ekleyip `X-Uzak-Mesh-Proof` yanıtını (`phones.Proof`) denetleyin |

```text
$ meshctl status
Bu düğüm:  pc1 100.64.0.1/32  TUN UzakMesh
Control:   bağlı (harita 12, anahtar 2027-03-12 tarihinde bitiyor)
DERP:      wss://derp.example.com/derp (ev) bağlı

EŞ    ADRES        YOL                       GECİKME  SON EL SIKIŞMA  ALINAN   GÖNDERİLEN
pc2   100.64.0.2   doğrudan 203.0.113.7:41641  12.3 ms  8 sn önce       1.2 MB   340.0 KB
```

Control plane'e bağlı meshd aynı yol bilgisini 15 saniyede bir ve bir yol değişince
(en sık 3 sn'de bir) `POST /api/v1/mesh/status` ile bildirir: her eş için yol, doğrudan
adres, gecikme, son el sıkışma, trafik ve DERP bağlantıları. Panel bunu
`GET /api/v1/mesh/paths` üzerinden "Mesh Ağı" sayfasında gösterir. Rapor yalnız gösterim
içindir; bu ucu bilmeyen eski bir control plane'e meshd 30 dakikada bir yeniden sorar.

`meshctl hiz <mesh adresi>` o eşle iki yönde hızı ölçer:

```text
$ meshctl hiz 100.64.0.2
Yol:       doğrudan 203.0.113.7:41641
Gecikme:   51.5 ms (boşta)
İndirme:   88.0 Mbit/s, kayıp %0.0, yük altında gecikme 51.8 ms
Yükleme:   88.0 Mbit/s, kayıp %0.0, yük altında gecikme 51.7 ms
```

Hız kademe kademe iki katına çıkarılır, kayıp %3'ü geçince hattın hemen altında 2 sn ölçülür
(üst sınır 1000 Mbit/s). Karşı meshd yalnız eşlerinden gelen isteğe, adresin sahibi olduğunu
kanıtlayan (çerez) ve tek bir istemciye yanıt verir; ACL'de udp/41113 açık olmalı (varsayılan
`*→*` yeter).

`meshctl ping <ip>`, `meshctl metrics`, `meshctl status -json`. Adres `-addr` ya da
`UZEK_MESHD_STATUS` ile değişir. Başlıca ölçümler: `uzakmesh_peers`,
`uzakmesh_peer_path{peer,path}`, `uzakmesh_peer_latency_seconds`,
`uzakmesh_peer_{receive,transmit}_bytes_total`, `uzakmesh_peer_last_handshake_timestamp_seconds`,
`uzakmesh_derp_connected`, `uzakmesh_control_connected`, `uzakmesh_filter_packets_total{verdict}`,
`uzakmesh_node_key_expiry_timestamp_seconds`.

## Telefon ve tabletler

Telefon, resmi WireGuard uygulamasıyla bu düğüm üzerinden mesh'e girer
([ADR-012](../../docs/adr/012-telefon-gecidi.md)). meshd eklenen her telefon için kendi içinde ayrı
bir mesh düğümü çalıştırır; telefon panelde kendi adıyla görünür, onay bekler ve ACL ona ayrıca
uygulanır. Yönetici (root) olarak:

```text
$ meshctl telefon ekle "Ayşe iPhone" -anahtar UZK-... -adres ev.example.com
  (karekod)
Ayşe iPhone eklendi. Sırayla: ...
$ meshctl telefon
TELEFON      ADRES       DURUM  SON BAĞLANTI      NEREDEN
Ayşe iPhone  100.64.0.4  hazır  26.12.2026 18:05  198.51.100.9:4711
$ meshctl telefon sil "Ayşe iPhone"
```

`-adres` telefonun internetten ulaşacağı ad ya da IP'dir (yoksa STUN'un gördüğü adres); modemde UDP
51820 (`phone_port`) bu bilgisayara yönlendirilmelidir. Port yalnız en az bir telefon varken açıktır.
Karekod telefonun özel anahtarını taşır ve bir kez gösterilir; `-png <dosya>` yeni bir resim
dosyasına (yalnız sizin okuyabildiğiniz bir klasör seçin), `-metin` düz metne yazar. `state_dir`
başka yerdeyse `-state` ile verin.

## Paketler ve kurulum

- **Windows**: `apps/agent-windows/paketle.ps1` tek dosya ajan zip'i üretir; meshd ajanın
  içindedir ve `%ProgramFiles%\UzakEkran\mesh`'e çıkarılır. Ayrı kurulum yok.
- **Linux / macOS**: `scripts/paketle.sh [sürüm]` → `dist/uzakmesh-<sürüm>-<os>-<mimari>.tar.gz`
  ve `SHA256SUMS`. Linux arşivinde `kur.sh` (`/usr/local/bin`, `/etc/uzakmesh/meshd.json`
  0600, `uzakmesh.service`) var. Servis yalnız `CAP_NET_ADMIN` ile, dosya sistemi salt okunur,
  sistem çağrısı ve aygıt kısıtlamalarıyla çalışır; durum `/var/lib/uzakmesh`'te. Ayrıntı:
  `packaging/BENIOKU.md`. CI her PR'da arşivleri artifact olarak yükler.

Control plane mesh'i kapatırsa (kayıt kapalı ya da herkese açık, `mesh_disabled`) meshd mesh'ten çıkar,
bağdaştırıcıyı kapatır ve 10 dakikada bir yeniden dener.

## Control plane ile çalıştırma

Normal kullanım budur: adres, eşler, DERP haritası ve ACL control plane'den gelir.

```json
{
  "state_dir": "/var/lib/meshd",
  "control_url": "https://control.example.com",
  "enrollment_key": "<panelden alınan UZK-... ya da UZEK_ENROLLMENT_KEY>",
  "status_addr": "127.0.0.1:8181"
}
```

meshd ilk açılışta `state_dir` içine düğüm kimliğini (`node_id`, `machine.key`) ve
anahtarlarını yazar, kendini kaydeder, mesh adresini alır ve eşlerini uzun yoklamayla takip
eder. `enrollment_key` yalnız ilk kayıtta gerekir: panelin "Cihaz Kaydı" sayfasından alınan tek
kullanımlık anahtar ya da sunucunun ortak anahtarı ([docs/KAYIT_ANAHTARI.md](../../docs/KAYIT_ANAHTARI.md)).
Panelden silinen düğüm 403 `node_blocked` alır ve engeli kalkana kadar yeniden dener.

Yeni düğüm, bir panel kullanıcısı onu onaylayana kadar bekler: mesh adresini alır ama eş
görmez, kimse onu görmez, DERP sunucuları onu reddeder. meshd bu sırada motoru başlatmaz;
`meshctl status` "ONAY BEKLİYOR" yazar, `/metrics`'te `uzakmesh_pending_approval 1` olur.
Onay panelin "Mesh Ağı" sayfasından ya da `POST /api/v1/mesh/nodes/<node_id>/approve` ile
verilir (`/revoke` geri alır); meshd yeni haritayla kendiliğinden katılır. Onay control
plane'in `state_file`'ında saklanır ve düğümün kayıt anahtarına bağlıdır: aynı kimlikle
başka bir anahtarla yeniden kaydolan düğüm yeniden onay bekler. Kapalı bir ağda onayı
kapatmak için control plane'de `mesh.auto_approve: true` (`UZEK_MESH_AUTO_APPROVE=true`).

`apps/meshd/scripts/e2e-control.sh` bunu gerçek ikili dosyalarla dener (control plane,
istemci doğrulamalı DERP, iki meshd): kayıt, onay bekleme ve onay, ping, ACL ile ping'in
düşmesi, etiket kuralı, boş ACL, onayı geri alma, DERP'in tanımadığı anahtarı reddetmesi, düz bir
WireGuard istemcisinin telefon olarak eklenmesi, onaylanması ve silinmesi.
CI'da da çalışır.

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
| `windows_firewall` | Windows'ta bağdaştırıcıya gelen her bağlantıyı açan kural (varsayılan `false`; ping ve meshd'nin UDP'si her zaman açık) |
| `windows_firewall_app` | Windows'ta bağdaştırıcıdan gelen UDP'si açılacak programın tam yolu (ajan kendini yazar; boşsa kural yok) |
| `derp_url`, `derp_insecure` | Ev DERP sunucusu (control plane ile isteğe bağlı: haritadakini geçersiz kılar); `insecure` yalnız test için TLS doğrulamasını kapatır |
| `stun_servers` | Dış adresi öğrenmek için STUN sunucuları |
| `status_addr` | Yerel API (`/status`, `/metrics`, `/ping?ip=`); boşsa kapalı, port doluysa meshd onsuz çalışır |
| `control_url` | Control plane adresi; verilirse `addresses` ve `peers` yazılmaz |
| `enrollment_key` | Kendi kaydı için anahtar: tek kullanımlık (`UZK-...`) ya da ortak (`UZEK_ENROLLMENT_KEY` ortam değişkeni de olur) |
| `token_file` | Windows ajanının yazdığı düğüm token'ı; verilirse meshd kendini kaydetmez |
| `phone_port` | Telefonların bağlandığı UDP portu (varsayılan 51820; yalnız telefon eklenmişse açılır) |
| `hostname` | Control plane'e bildirilen ad (varsayılan: işletim sisteminin adı) |
| `exclude_interfaces` | Arayüz adı desenlerinin listesi (büyük/küçük harf duyarsız, `*` joker). Bu arayüzlerin adresleri aday olarak ilan edilmez. `nil` (yoksa): işletim sistemine göre varsayılanlar (Linux: `docker*`, `br-*`, `veth*`, `virbr*`, `cni*`, `flannel*`; Windows: `vEthernet (WSL*`, `vEthernet (Default Switch)`, `vEthernet (DockerNAT)`). Boş liste `[]`: dışlama kapalı. Dolu liste: varsayılanların yerine geçer. |
| `peers[]` | Yalnız control plane olmadan: `name`, `public_key`, `disco_key`, `allowed_ips`, isteğe bağlı `derp_url` ve `endpoints` |
