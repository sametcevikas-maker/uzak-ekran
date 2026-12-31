# ADR-004: Mesh VPN veri düzlemi — Go `meshd` + resmi wireguard-go

**Durum**: Kabul edildi — 12 Aralık 2026
**Karar**: 11 Aralık 2026 (karar kartı: "Go meshd + resmi wireguard-go")
**Yerini aldığı**: ADR-003'ün veri düzlemi kararları (elle yazılmış C# WireGuard/Noise, C# NAT traversal, eski Go DERP). ADR-003'ün kontrol düzlemi hedefleri (kayıt, eş dağıtımı, ACL, DERP haritası) geçerli; ayrıntıları bu ADR'nin "Control plane bağlantısı" bölümünde.
**Kod**: `apps/meshd` (modül `uzek.local/meshd`), `apps/derp` (modül `uzek.local/derp`, Go 1.26)

---

## Bağlam

ADR-003 veri düzlemini C# ile elle yazılmış bir WireGuard üzerine kurdu (`UzakEkran.Agent.MeshVpn*`: `WireGuardManager.cs`, `MeshVpnManager.cs`, `Crypto/*.cs`). Kod incelemesi bu katmanın hiç paket taşımadığını gösterdi:

- `MeshVpnManager` handshake'i `Task.Delay(100)` ve rastgele oturum anahtarlarıyla "simüle ediyor"; gerçek Noise IK değişimi yok.
- Wintun adaptörü hiç oluşturulmuyor ("Would create Wintun adapter" log'u, sabit `100.64.0.1`).
- `WireGuardManager`'ın gelen paket işleyicileri yalnızca log yazıyor.
- Eski Go DERP (`apps/derp`) istemcileri rastgele ID ile tutuyordu; iki düğüm birbirini adresleyemiyordu. STUN "yanıtı" isteği geri yansıtıyordu (XOR-MAPPED-ADDRESS yok).

Sonuç: Faz 3.2 kâğıt üzerinde vardı, çalışan bir mesh yoktu. Bu yolda devam etmek, denetlenmemiş kendi kriptografimizi tamamlamak demekti.

## Karar

Mesh VPN veri düzlemi ayrı bir Go süreci, **`meshd`**, olarak yazılır:

1. **Tünel**: resmi wireguard-go (`golang.zx2c4.com/wireguard`). Noise IK, anahtar yenileme, replay penceresi ve zamanlayıcılar bizim kodumuz değil.
2. **Yol seçimi**: kendi `conn.Bind` uygulamamız **magicbind**. Doğrudan UDP (hole punching) ya da DERP relay; WireGuard eş başına tek, sabit bir endpoint görür.
3. **Relay**: `apps/derp` sıfırdan yazıldı. Paketler düğüm açık anahtarıyla adreslenir (`uzakmesh-derp-v1`); STUN RFC 5389 uyumlu.
4. **C# ajan** WireGuard kodu içermez; `meshd.exe`'yi başlatır, denetler ve ona düğüm token'ını verir (PR3).

Bu PR'ın kapsamı: userspace (gVisor netstack) modu, eşler JSON config'ten (kontrol düzlemi yok), yerel API (`/status`, `/ping`), `genkey`. TUN cihazı motor (`engine`) tarafında arayüz olarak hazır, Windows'ta PR3'te bağlanır.

## Değerlendirilen seçenekler

| # | Seçenek | Sonuç | Gerekçe |
|---|---------|-------|---------|
| A | C# WireGuard'ı tamamlamak | Reddedildi | Noise IK, AEAD, replay penceresi, zamanlayıcılar elle yazılmalı: denetlenmemiş kriptografi = güvenlik riski. Haftalarca iş; .NET için Wintun/IP yapılandırma sarmalayıcıları da ayrıca yazılmalı. |
| B | Headscale + resmi Tailscale istemcisi | Reddedildi | En hızlı yol. Ama ürün Tailscale istemcisine bağımlı olur: kurulum, sürüm takvimi, davranış ve UI bizim kontrolümüzde değil; ajan kimliği ile mesh kimliği iki ayrı sistemde yaşar. |
| C | Go `meshd` + resmi wireguard-go | **Seçildi** | Kriptografi ve tünel olgun, yaygın kullanılan koddan. Bizim yazdığımız kısım yalnız NAT traversal + relay; küçük ve süreç içinde test edilebilir. Kontrol düzlemi tamamen bizim. Windows'ta Wintun/winipcfg aynı ekosistemden gelir. |

## Mimari

```
              +-------------------------------------------+
              |  Control plane (Go)                       |
              |  düğüm kaydı, IP havuzu, ACL, eş listesi  |
              +---------+-----------------------+---------+
                  HTTPS |                       | HTTPS
    +-------------------v----+         +--------v---------------+
    | meshd (düğüm A)        |         | meshd (düğüm B)        |
    |  TUN / gVisor netstack |         |  TUN / gVisor netstack |
    |  wireguard-go device   |         |  wireguard-go device   |
    |  magicbind             |  UDP    |  magicbind             |
    |   tek UDP soketi  <----+-------->+-> tek UDP soketi       |
    |   (WG + STUN + disco)  | doğrudan|   (WG + STUN + disco)  |
    |   DERP istemcisi       |         |   DERP istemcisi       |
    +-----------+------------+         +------------+-----------+
                | WSS /derp                         | WSS /derp
                |       +----------------------+    |
                +------>|  DERP (apps/derp)    |<---+
                        |  relay + STUN (UDP)  |
                        +----------------------+
```

- **Tek UDP soketi**: WireGuard, STUN ve disco aynı soketi paylaşır (STUN'un gördüğü dış adres, WireGuard'ın NAT eşlemesiyle aynıdır). Gelen paketler ilk baytlarına göre ayrılır: disco `UZDSC\x01` (0x55), STUN (üst iki bit 0 + magic cookie), geri kalanı WireGuard (tip 1-4).
- **Sabit endpoint**: UAPI'de eşin endpoint'i node key'in hex'idir. WireGuard her zaman bu endpoint'e yazar; magicbind o an güvenilen doğrudan adresi ya da DERP'i seçer. WireGuard roaming'i `device.DisableSomeRoamingForBrokenMobileSemantics` ile kapalıdır; yolu yalnız bind seçer, oturumlar yol değişiminde kopmaz.
- **DERP de yokken**: güvenilen doğrudan yol yoksa ve DERP bağlantısı kopuksa paketler en son yanıt veren doğrudan adrese de yollanır. Boştaki düğüm yollarını yoklamaz; bu olmadan doğrudan gelen el sıkışmaya yanıtı ölü relay'de kayboluyordu (27 Ara 2026, telefon denemesine hazırlıkta bulundu).
- **engine**: wireguard-go cihazını `tun.Device` ya da gVisor netstack üzerinde çalıştırır. `SetPeers` UAPI farkını uygular (mevcut oturumlar korunur). `Status` yol bilgisini ve WireGuard istatistiklerini birleştirir.

## Protokoller

### DERP — `uzakmesh-derp-v1`

WebSocket, yol `/derp`, alt protokol `uzakmesh-derp-v1`, normalde TLS (`tls.mode: manual`; `off` yalnız TLS sonlandıran bir reverse proxy arkasında). Her WS binary mesajı tek çerçevedir: `tip(1) | gövde`. Azami paket yükü 16 KiB (WireGuard paketleri MTU + 32 bayttır).

Handshake:

1. S→C `ServerHello`: `sürüm(1) | sunucu pub(32) | challenge(32)`
2. C→S `ClientHello`: `istemci pub(32) | nonce(24) | box(challenge | ClientInfo JSON)` — istemci özel anahtarından sunucu açık anahtarına mühürlenir. Box'ın açılması istemcinin iddia ettiği anahtarın sahibi olduğunu kanıtlar; rastgele challenge tekrar oynatmayı engeller. `ClientInfo`: `version`, opsiyonel `token` (şu an kullanılmıyor: doğrulamada DERP, kanıtlanmış node key'i control plane'e sorar).
3. Sunucu `Verify` kancası tanımlıysa burada çağrılır; S→C `ServerReady`: `ServerInfo` JSON (`version`, `region_id`, `region`).

| Kod | Çerçeve | Yön | Gövde |
|-----|---------|-----|-------|
| 0x01 | ServerHello | S→C | yukarıda |
| 0x02 | ClientHello | C→S | yukarıda |
| 0x03 | ServerReady | S→C | ServerInfo JSON |
| 0x04 | SendPacket | C→S | hedef pub(32) \| yük |
| 0x05 | RecvPacket | S→C | kaynak pub(32) \| yük |
| 0x06 | Ping | iki yön | 8 bayt |
| 0x07 | Pong | iki yön | Ping'in 8 baytı |
| 0x08 | PeerGone | S→C | pub(32) \| neden (0: burada değil, 1: ayrıldı) |
| 0x09 | Error | S→C | UTF-8 neden, ardından bağlantı kapanır |

Sunucu: anahtar başına en yeni bağlantı kazanır; bağlantı başına gönderim kuyruğu en çok 512 çerçeve ve 1 MiB, dolunca düşürür (WireGuard kaybı tolere eder, head-of-line beklemesi yok); `PeerGone` istemci başına 20/s ile sınırlı (token bucket); aynı süreçte STUN yanıtlayıcı (Binding, XOR-MAPPED-ADDRESS, RFC 5769 test vektörü; 44 bayttan kısa istekler yanıtlanmaz, istemci isteği 48 bayta doldurulur, böylece yansıtma büyütmesi yok); Prometheus metrikleri. Sunucu anahtarı `private_key_file`'da kalıcıdır.

İstemci (magicbind): DERP URL'si başına bir bağlantı; yeniden bağlanma backoff 100 ms → 10 s; keepalive Ping 20 s, Pong zaman aşımı 10 s; home dışındaki DERP 60 s boşta kalınca kapanır. Makinenin adresleri değişince bağlantının kurulduğu adres gitmişse bağlantı hemen yenilenir, duruyorsa 2 s içinde yanıt istenir (26 Ara: önceden ölü TCP bağlantısının fark edilmesi ~40 s sürüyordu ve NAT arkasındaki eşe bu sürede ulaşılamıyordu).

### Disco (yol keşfi)

Paket: `"UZDSC\x01"(6) | gönderen disco pub(32) | nonce(24) | box(tip(1) | sürüm(1) | gövde)`. Box, gönderenin disco özel anahtarından alıcının disco açık anahtarına NaCl box'tır. Doğrudan UDP ya da DERP üzerinden taşınır.

| Kod | Mesaj | Gövde | Kanal | Amaç |
|-----|-------|-------|-------|------|
| 0x01 | Ping | txid(12) \| gönderen node key(32) \| gönderme zamanı (Unix ms, 8) | UDP veya DERP | Aday adresi yoklar. Node key, disco anahtarının beklenen eşe ait olduğunu doğrular. Saati 60 s'den uzak ya da txid'si daha önce görülmüş Ping düşürülür (tekrar oynatma); eş başına 20 Ping/s. |
| 0x02 | Pong | txid(12) \| ip(16) \| port(2) | Ping'in geldiği yol | Yolun iki yönde çalıştığını kanıtlar. Yalnız Ping'in gönderildiği adresten gelirse kabul edilir. İçindeki gözlenen adres bilgi amaçlıdır, aday olarak kullanılmaz. |
| 0x03 | CallMeMaybe | n × (ip(16) \| port(2)), n ≤ 32 | **yalnız DERP** | Karşı tarafı aynı anda ping atmaya çağırır; iki NAT da eşlemesini açar. Eş başına saniyede bir tane işlenir, en çok 4'lük patlamayla (ağ değişiminde önce yeni yerel adres, sonra STUN'un bulduğu dış adres gelir). |

### Yol seçimi

Aday adresler: yerel arayüz adresleri + STUN reflexive adres. (Pong'daki "seni şu adreste gördüm" bilgisi kullanılmaz: araya giren biri kendi adresini tüm eşlere duyurtabilirdi.) Mesh aralıkları (`100.64.0.0/10`, `fd7a:7a6b:6d73::/48`) aday olamaz (tünel içinden tünel kurulmaz). Birden çok güvenilir aday varsa en düşük gecikmeli seçilir; mevcut yol ancak yeni aday %20'den fazla hızlıysa değişir.

```
                 trafik var, doğrudan yol yok
  [Boşta] ------------------------------------> [DERP]
     ^                                           |  ^
     | 45 s trafik yok                           |  |  1,5 s (TrustWindow) Pong yok
     | (heartbeat ve keşif durur)                |  |  ya da ağ arayüzü değişti
     |                 txid'si eşleşen Pong      v  |
     +------------------------------------- [Doğrudan]
```

- **DERP** durumunda: her 3 s'de tüm adaylara Ping + DERP üzerinden CallMeMaybe. Trafik bu sırada DERP'ten akar.
- **Doğrudan** durumunda: aktif yola her 500 ms heartbeat Ping. Son Pong 1,5 s'den eskiyse paketler hemen DERP'e döner.
- **Arayüz değişimi** (250 ms'de bir bakılır): bütün adaylar yeniden yoklanır, STUN ve DERP bağlantıları yenilenir. Çalışan doğrudan yol korunur; yanıt vermezse 1,5 s'de bırakılır. STUN ayrıca 20 s'de bir yenilenir; sunucu adı arka planda çözülür, o sırada son bilinen adresi kullanılır.
- **Aktiflik**: eş son 45 s içinde trafik gördüyse aktiftir; değilse heartbeat ve keşif durur (boşta trafik üretilmez).
- **WireGuard bekçisi**: Ping'leri geçiren ama WireGuard'ı düşüren bir doğrudan yol (bozuk ara cihaz, ya da keşfi aktarıp veriyi düşüren biri) Pong'larla "güvenilir" görünmeye devam eder. Bu yüzden magicbind, doğrudan yoldan gönderdiği her WireGuard el sıkışma mesajının oturum numarasını (index) kaydeder; o oturum için eşten (hangi yoldan olursa olsun) bir veri paketi gelirse oturum onaylanır. Doğrudan yoldan giden bir el sıkışma onaylanmadan yenisi gerekirse yol 30 s yasaklanır ve trafik DERP'e geçer. WireGuard sessizliği 15 s'de fark edip 5 s'de bir yeniden denediği için bu durumda kesinti ~20-30 s sürer (testte 31 s).

Ölçümler (`engine/engine_test.go`; süreç içi netstack düğümleri, loopback DERP + STUN — gerçek NAT ve gerçek ağ henüz test edilmedi):

| Senaryo | Sonuç | Hedef |
|---------|-------|-------|
| İlk trafikten doğrudan yola | ~0,1 s | — |
| UDP engelli | Yalnız DERP ile çalışıyor | Çalışmalı |
| Doğrudan → DERP (akıştaki en uzun boşluk) | 1,1-1,2 s | < 2 s (yol haritası; testte kontrol ediliyor) |
| DERP → doğrudan geri dönüş | ~1,8 s | — |
| Ping geçiren ama WireGuard düşüren yol → DERP | ~31 s | — (WireGuard zamanlayıcılarına bağlı) |
| 3 düğümlü mesh | Geçti | — |

## Control plane bağlantısı

meshd iki biçimde çalışır: yapılandırma dosyasındaki sabit eşlerle (`peers`, testler ve deneme için) ya da `control_url` ile. İkincisinde adres, eşler, DERP haritası ve paket filtresi control plane'den gelir (`apps/control-plane/internal/mesh`, `apps/meshd/control`).

**Kimlik.** meshd kendini Windows ajanıyla aynı yoldan kaydeder: `state_dir` içindeki P-256 makine anahtarıyla imzalı `POST /api/v1/register` (kayıt anahtarı `X-Enrollment-Key`), sonra access/refresh token. Windows'ta ajan meshd'yi denetlediğinde kendi token'ını `token_file` ile verir (PR3). Control plane düğümün kimliğini token'dan alır; WireGuard (node) ve disco anahtarları login gövdesindedir.

**Uçlar** (hepsi `/api/v1` altında):

| Uç | Kimlik | Görev |
|----|--------|-------|
| `POST /mesh/login` | düğüm token'ı | Anahtarlar, endpoint'ler, ev DERP bölgesi → ağ haritası (netmap) |
| `POST /mesh/poll` | düğüm token'ı | Endpoint bildirir; harita sürümü değişene ya da 20 sn dolana kadar bekler (uzun yoklama) |
| `POST /mesh/derp/verify` | DERP doğrulama anahtarı | Bu node key röleyi kullanabilir mi? |
| `GET /mesh/nodes` | panel kullanıcısı | Bütün düğümlerin mesh durumu |
| `POST /mesh/status` | düğüm token'ı | Yol raporu: her eşe doğrudan mı DERP üzerinden mi gidildiği, gecikme, son el sıkışma, trafik, DERP bağlantısı (15 sn'de bir ve yol değişince; yalnız gösterim için, bellekte) |
| `GET /mesh/paths` | panel kullanıcısı | Her düğümün son yol raporu (panelin "Mesh Ağı" sayfası) |
| `PUT /nodes/:id/tags` | panel kullanıcısı | ACL etiketleri |

**Netmap**: kendi adresleri (`100.64.x.y/32` + aynı sayıyı gömen `fd7a:7a6b:6d73::/48` adresi) ve anahtar süresi; ACL'in izin verdiği eşler (anahtarlar, adresler, endpoint'ler, ev DERP bölgesi); DERP haritası (URL, STUN, isteğe bağlı sabitlenmiş sunucu anahtarı); bu düğüme gelen trafik için paket filtresi. Sürüm sayacı rastgele başlar; her değişiklikte artar ve bekleyen yoklamaları uyandırır.

**Adresler** çakışmasız havuzdan sırayla verilir (`.0`/`.255` ve `100.100.100.0/24` ayrılmış). `mesh.state_file` düğüm → adres, node key ve disco key eşlemesini diskte tutar; control plane yeniden başladığında bir düğüm başkasının adresini ya da anahtarını üstlenemez.

**ACL** (`policy.default_acl`): sırayla, ilk eşleşen kural karar verir. Desenler `*`, `tag:AD` (etiketleri yalnız panel kullanıcısı koyar), `node:ID` ve mesh CIDR'ı. Düğüm adı ve hostname kabul edilmez: onları düğüm kendisi seçer. Control plane ACL'i her harita sürümünde bir kez derler: her düğüm için gelen trafik filtresi ve "eş mi" kümeleri (bir accept kuralı birinden diğerine izin veriyorsa ikisi eştir). Varsayılan kural `* → *`: kayıt anahtarıyla katılan bütün düğümler aynı sahibin cihazlarıdır.

**Paket filtresi** (`apps/meshd/filter`) alıcı düğümde, WireGuard ile ağ yığını arasında çalışır. Düğümün gönderdiği paketler engellenmez ve akış açar; bu akışların yanıtları girer. Yeni gelen akış (TCP SYN, UDP, ICMP echo) kurallara göre karar görür; eşleşme yoksa düşer. ICMP hata mesajları ve ilk olmayan parçalar geçer (PMTU, parçalı yanıtlar). IPv6 uzantı başlığı zinciri 8'den uzunsa ya da yürünemeyen bir başlıkla bitiyorsa paket düşer. Akış tablosu sınırlı: düğümün kendi akışları 65 536, eşlerin açtıkları toplam 32 768 ve kaynak adres başına 4 096.

**Anahtar döndürme**: node key'in süresi var (`mesh.node_key_expiry`, varsayılan 90 gün). meshd sürenin üçte biri (en çok 7 gün) kala yeni anahtar üretir, `state_dir`'e yazar ve yeniden login olur; motor yeni anahtarla yeniden kurulur (1-2 sn kesinti). Süresi dolan anahtar eş listelerinden çıkar ve DERP'te reddedilir. WireGuard oturum anahtarları zaten 2 dakikada bir yenilenir.

**DERP doğrulaması**: `UZEK_DERP_VERIFY_KEY` hem control plane'de hem DERP'te ayarlıysa DERP yeni istemciyi control plane'e sorar (cevap 1 dk önbellekte, aynı anahtar için tek istek), bağlı istemcileri dakikada bir yeniden doğrular ve artık tanınmayanları düşürür. Control plane'e ulaşılamazsa yeni istemci reddedilir (fail closed), bağlı olanlar kalır.

**Kayıt anahtarı şartı**: kayıt anahtarı yoksa herkes düğüm kaydedebilir ve `* → *` kuralıyla bütün düğümlere ulaşabilirdi. Bu yüzden kayıt anahtarı tanımlı değilse mesh kapalıdır (`mesh_disabled`); kapalı bir ağda `mesh.allow_open_enrollment: true` ile açılabilir.

## Güvenlik

| Tehdit | Etki | Önlem / durum |
|--------|------|---------------|
| DERP relay paketleri okur ya da değiştirir | Yok. WireGuard paketleri uçtan uca şifreli ve doğrulanmış; disco NaCl box ile mühürlü. Relay yalnız meta veri görür (kim kiminle, ne zaman, ne kadar) ve paket düşürebilir/geciktirebilir. | Uygulandı. Meta veri görünürlüğü kabul edilen risk (relay'i biz işletiyoruz). |
| Başkasının node key'iyle DERP'e bağlanıp onun paketlerini almak | Özel anahtar olmadan ClientHello box'ı üretilemez; challenge tekrar oynatmayı önler. | Uygulandı. "En yeni bağlantı kazanır" kuralı yalnız anahtarın kendisi çalınırsa sömürülebilir; o durumda WireGuard kimliği zaten ele geçmiştir. |
| Sahte DERP sunucusu (MITM) | Trafiği okuyamaz (yukarıdaki satır), ama düşürebilir ve meta veri toplayabilir. | TLS sertifika doğrulaması (`derp_insecure` yalnız self-signed test için). DERP haritasında `public_key` verilen sunucunun anahtarı meshd'de sabitlenir. |
| Açık relay: kayıtsız istemciler bant ve bellek tüketir (DoS) | Doğrulama kapalıyken anahtar kanıtlayan herkes bağlanabilir. | Sınırlar: 16 KiB paket, istemci başına 512 çerçeve / 1 MiB kuyruk + drop, istemci başına PeerGone token bucket. `UZEK_DERP_VERIFY_KEY` ile yalnız control plane'in tanıdığı, süresi dolmamış anahtarlar; bağlı istemciler dakikada bir yeniden doğrulanır. IP başına bağlantı sınırı yok (reverse proxy arkasında yanıltıcı olur). İnternete açık rölede doğrulama açık olmalı. |
| Kayıt anahtarı olmadan herkesin düğüm kaydedip mesh'e katılması | Varsayılan `* → *` kuralıyla bütün düğümlerin bütün portlarına erişim. | Kayıt anahtarı yoksa mesh kapalı (`mesh_disabled`); yalnız `allow_open_enrollment` ile açılır. |
| ACL'i düğümün kendi seçtiği adla/etiketle karşılamak | Adı/hostname'i taklit eden yeni düğüm kurala girer; gRPC `RegisterNode` ile kendine etiket koyar. | ACL ad ve hostname kabul etmez; etiketleri yalnız panel kullanıcısı koyar (`PUT /nodes/:id/tags`); gRPC `RegisterNode` yalnız kullanıcı token'ı, `Heartbeat` yalnız düğümün kendisi için. Kalan risk: silinen bir düğümün ID'si (kayıt anahtarı bilen biri tarafından) yeniden kaydedilirse `node:ID` kurallarını devralır. |
| Yeniden başlatmada başkasının adresini, node ya da disco anahtarını üstlenmek | Adres tabanlı kurallar ve dış güven ilişkileri saldırgana geçer; disco anahtarı paylaşılırsa kurbanın doğrudan yolu kurulamaz. | `mesh.state_file` eşlemeleri saklar; anahtar ve disco anahtarı tekil (`key_in_use`, `disco_key_in_use`); meshd aynı disco anahtarını taşıyan eşlere yalnız DERP ile ulaşır. state_file yoksa yeniden başlatma sonrası istenen adres ilk gelene verilir (uyarı loglanır). |
| Paket filtresini atlatmak | Port tabanlı deny kuralını geçen trafik. | Uzun IPv6 uzantı zinciri ve yürünemeyen başlık düşer; TCP'de yalnız SYN yeni bağlantı açar; testli. Kalan risk: ilk olmayan parçalar ve ICMP hataları koşulsuz geçer; örtüşen parçaları düşürmek hedef işletim sisteminin yığınına kalır (Linux ve Windows düşürür). |
| Uzun yoklama yayılımıyla control plane'i yormak | Her endpoint değişikliği bütün bekleyen yoklamaları uyandırır. | ACL sürüm başına bir kez derlenir; bir düğümün endpoint değişiklikleri en çok 5 sn'de bir yayılır; düğüm başına login/poll hız sınırı (5/sn, 20 patlama); gövde 64 KiB, en çok 32 endpoint. |
| Düğüm dosyalarının okunması | `machine.key` ile düğüm kimliği, `node.key` ile WireGuard kimliği, `node.token` ile control plane oturumu çalınır. | `state_dir` açılışta kısıtlanır: Unix'te 0700 (dosyalar 0600); Windows'ta korumalı DACL, yalnız SYSTEM ve Administrators, sahibi Administrators (yönetici olmayan userspace meshd kendi kullanıcısını ekler). Ajan klasörü ACL'iyle aynı adımda oluşturur. |
| Durum klasörünü önceden oluşturmak (squatting) | Kullanıcılar `%ProgramData%` altında klasör açabilir; sahibi oldukları klasörde anahtarları sonradan okuyabilir ya da kendi anahtarlarını bırakabilirler. | Ajan, sahibi SYSTEM, Administrators ya da ajanın kullanıcısı olmayan ya da bağlantı (junction) olan klasörü reddeder (mesh açılmaz, açık hata). Varsayılan klasör `%ProgramData%\UzakEkranMesh`: üst klasörü kullanıcıya ait olamaz, klasör yerinden oynatılamaz. Kalan risk: aynı yönetici kullanıcısının yükseltilmemiş süreçleri (UAC sınırı). |
| Gömülü meshd.exe'yi değiştirip SYSTEM olarak çalıştırmak | Ajan servis olarak SYSTEM'dir; çalıştırdığı meshd.exe ya da yanındaki wintun.dll değiştirilebilirse yetki yükselir. | Ajanın içindeki kopya `%ProgramFiles%\UzakEkran\mesh`'e çıkarılır: korumalı ACL (SYSTEM, Administrators tam; Users okuma), sahibi Administrators; her yeniden başlatmadan önce SHA-256 ile karşılaştırılıp gerekirse yeniden yazılır. Gömülü kopya, ajanın yanındaki bir meshd.exe'den önce gelir. wintun.dll yalnız exe klasöründen ve System32'den yüklenir. Kalan risk: ajanın kendisi kullanıcıların yazabildiği bir klasörden servis olarak kurulursa (Faz 6 kurulum programı). |
| Durum API'sini bir web sayfasından okumak (DNS rebinding) | `/status` ve `/metrics` eş adlarını, mesh ve genel adresleri verir. | Yalnız loopback Host adları (`localhost`, 127.0.0.0/8, ::1) ve yapılandırılmış adres kabul edilir. Yerel kullanıcılar API'yi okuyabilir (anahtar ya da token yok). |
| Mesh dışına sızan rota | Tüm 100.64.0.0/10'u TUN'a vermek CGNAT ya da Tailscale trafiğini mesh'e çeker. | Yalnız eşlerin /32-/128 adresleri yönlendirilir; arayüz adresi de /32. |
| Gelen trafiğe Windows güvenlik duvarı | Mesh ajanda varsayılan açık ve varsayılan ACL `* → *`: bağdaştırıcıya her şeyi açan kural, ele geçirilmiş bir düğümü ya da kayıt anahtarını bilen herkesi her ajanın SMB/RDP/WinRM'ine ulaştırırdı. | O kural isteğe bağlı (`windows_firewall` / `Agent:Mesh:WindowsFirewall`, varsayılan kapalı); her zaman açılan yalnız ping, meshd.exe'nin UDP'si ve bağdaştırıcıda ajanın kendi UDP'si (uzak ekran, 31 Aralık 2026; `windows_firewall_app`). Bağdaştırıcı genel ağ profilinde kalır. ACL'i meshd'nin paket filtresi yine uygular. Kalan risk: varsayılan ACL; gerçek kurulumda `policy` daraltılmalı (ileride: boş ACL = reddet). |
| Uç noktaları sahte bildirip eşleri üçüncü bir adrese UDP attırmak | Eşler bildirilen adreslere disco ping atar (yansıtma). | Loopback, link-local, multicast, belirsiz ve mesh adresleri atılır; en çok 32 endpoint; ping hız sınırı (yukarıda). Genel adreslerin STUN ile doğrulanması yok (kalan risk: düşük hacimli yansıtma). |
| Düşük dereceli (low-order) X25519 anahtarı: kötü niyetli DERP sunucusu ya da eş, NaCl box'ı panik ettirip düğümü çökertebilirdi | Bütün box işlemleri önce `curve25519.X25519` ile anahtarı doğrular (`key.Shared`); geçersiz sunucu anahtarı bağlantıyı reddeder, geçersiz disco anahtarı olan eş yalnız DERP ile konuşur. | Uygulandı, testli. |
| Yakalanmış bir Ping'i tekrar oynatıp düğümü saldırganın adresine Ping/Pong attırmak (yolu ele geçirme, yansıtma) | Ping'de gönderme zamanı var (±60 s) ve görülen txid'ler saklanır; Pong yalnız Ping'in gittiği adresten kabul edilir; eş başına Ping ve CallMeMaybe hız sınırı. | Uygulandı, testli. Kalan risk: taze bir Ping'i yakalayabilen biri (yol üzerinde, ya da eski bir LAN adayı adresinde) iki düğüm arasında aktarıcı olabilir. İçeriği okuyamaz; veriyi düşürürse WireGuard bekçisi yolu bırakır. |
| Sahte disco mesajıyla trafiği saldırganın adresine yönlendirmek | Disco box'ını yalnız control plane'in dağıttığı disco anahtarının sahibi üretebilir; Ping içindeki node key beklenen eşle karşılaştırılır; doğrudan yol yalnız txid'si eşleşen Pong'dan sonra kullanılır; CallMeMaybe yalnız DERP'ten (kaynağı anahtar kanıtıyla doğrulanmış) kabul edilir. Yönlendirme başarılı olsa bile WireGuard paketleri okunamaz. | Uygulandı. |
| Anahtar yeniden kullanımı | Sık gönderilen disco mesajları için WireGuard statik anahtarı kullanılmaz: ayrı X25519 disco anahtarı. DERP anahtar kanıtı ise node key (= WireGuard statik anahtarı) ile NaCl box kullanır; tek seferlik, sunucunun seçtiği challenge üzerinde, farklı KDF ile. | Disco ayrımı uygulandı. DERP'te node key kullanımı bilinçli olarak kabul edildi (Tailscale DERP'i de aynı yolu izler); bilinen bir çapraz-protokol saldırısı yok. |
| STUN yanıtı sahteciliği (yol üzerindeki saldırgan) | STUN kimlik doğrulamasızdır; txid eşleşmesi yalnız yol dışı tahmini engeller. Yanlış reflexive adres CallMeMaybe ile yayılır: eşler yanlış adrese Ping atar (3 s'de bir, ≤ 32 adres; küçük, sınırlı trafik), doğrudan yol kurulamaz, trafik DERP'te kalır. | Kabul edilen risk: etki performans/maliyet, gizlilik değil; doğrudan yol yine Pong ile kanıtlanmak zorunda. |

## Sonuçlar

**Olumlu**

- İlk kez çalışan bir mesh: iki/üç düğüm arasında gerçek WireGuard trafiği, doğrudan ve relay yolları, testlerle ölçülmüş fallback süreleri.
- Kendi kriptografimiz yok; WireGuard ve NaCl box denetlenmiş kütüphanelerden.
- Yol değişimi WireGuard oturumunu koparmaz (sabit endpoint, roaming kapalı).
- Userspace modu yönetici hakkı istemez; CI'da ve tek süreçte test edilebilir.
- DERP ve meshd aynı Go modül ailesinde; protokol paketleri (`key`, `stun`, `derpproto`) paylaşılır.

**Olumsuz**

- Ajan artık iki süreç (C# ajan + `meshd.exe`); süreç denetimi, güncelleme ve log toplama işi artar.
- Ayrı bir dil/araç zinciri (Go) Windows paketlemesine girer; imzalı kurulum Faz 6'ya kadar yok.
- magicbind/disco/DERP protokolü bizim bakımımızda; Tailscale'in olgun NAT traversal'ının (port mapping, birthday paradox, IPv6 ayrıntıları) bir alt kümesi.
- Gerçek ağda yalnız iki düzen denendi (12 Aralık saha testi, aşağıda): aynı ev LAN'ı ve ev NAT'ı ↔ telefon hotspot'u. Simetrik NAT, iki ucu da CGNAT arkasında olan düzen ve kurumsal güvenlik duvarı henüz denenmedi.
- ADR-003'teki C# MeshVpn kodu PR3'te `apps/agent-windows/taslak/MeshVpn-CSharp/`'a taşındı (derlenmez).

## Takip işleri

**PR2 — Control plane mesh API** (yapıldı, yukarıdaki "Control plane bağlantısı")
- Uçtan uca test: `apps/meshd/scripts/e2e-control.sh` (gerçek ikili dosyalar: control plane + doğrulamalı DERP + iki meshd; ping, ACL, etiket, DERP reddi). CI'da çalışır.
- Bilinçli olarak sonraya kalanlar: yeni düğümlerin yönetici onayı, panelde mesh görünümü ve etiket düzenleme, control plane'in PostgreSQL'e taşınması (state_file yalnız mesh eşlemelerini tutar).

**PR3 — Windows** (yapıldı)
- `ostun`: Wintun (wireguard-go `tun`) + `winipcfg`; Linux'ta iproute2, macOS'ta ifconfig/route (Mac'te denenmedi). Yalnız eş rotaları.
- C# ajan (`UzakEkran.Agent.Mesh.MeshdSupervisor`) `meshd.exe`'yi iş nesnesi (job object) içinde başlatır, çökerse geri çekilmeyle yeniden başlatır, düğüm token'ını `node.token` dosyasına yazıp 30 sn'de bir tazeler. PR4'te `Agent:Mesh:Enabled` varsayılan açık oldu.
- Eski C# WireGuard/Noise/DERP kodu `apps/agent-windows/taslak/MeshVpn-CSharp/`'a taşındı.
- Testler: `e2e-control.sh` Linux çekirdek TUN adımı, `e2e-windows.ps1` (CI "Mesh Windows E2E").

**PR4 — İşletim ve paketleme** (yapıldı)
- meshd `/metrics` (Prometheus), `meshctl` (`status`, `ping`, `metrics`, `version`); `mesh_disabled` gelince meshd mesh'ten çıkar, 10 dk'da bir yeniden dener.
- Windows: meshd.exe, meshctl.exe, wintun.dll ajana gömülü (`apps/agent-windows/paketle.ps1`, tek dosya); `Agent:Mesh:Enabled` varsayılan açık, yönetici yetkisi yoksa kapalı kalır. CI "Agent Package (Windows)" zip'i artifact olarak yükler.
- Linux/macOS: tar.gz (`apps/meshd/scripts/paketle.sh`), Linux için kısıtlamalı `uzakmesh.service` ve `kur.sh`; CI paketi systemd servisi olarak kurup dener.
- Güvenlik incelemesi düzeltmeleri yukarıdaki tehdit tablosunda.
- Sonraya kalanlar: deb/rpm, macOS launchd, tek kullanımlık/süreli kayıt anahtarı, boş ACL'in reddetmesi (son ikisi ve yeni düğüme yönetici onayı üzerinde çalışılıyor).

**Saha testi — iki gerçek Windows PC** (yapıldı, 12 Aralık 2026, PR #18)
- Paketli ajan (master `8b06582`) iki PC'de, ayrı test control plane'i ve DERP'le; betikler ve yöntem [apps/meshd/scripts/saha/BENIOKU.md](../../apps/meshd/scripts/saha/BENIOKU.md).
- Aynı ev LAN'ı: doğrudan yol yerel IPv6 üzerinden ~5,6 ms, %0 kayıp; LAN adresleri kapatılınca dış IPv4 üzerinden (hairpin) 1,4 sn'de ~8 ms; UDP kapatılınca 1,4 sn'de DERP; açılınca 1,0 sn'de doğrudan.
- Ev LAN'ı ↔ telefon hotspot'u: iki dış IPv4 arasında NAT delindi, ~115 ms; UDP kapatılınca 1,6 sn'de DERP, açılınca 1,0 sn'de doğrudan. "DERP'e < 2 sn geçiş" hedefi gerçek ağda tuttu.
- Düzeltilenler: Tailscale'in IPv6 aralığı (`fd7a:115c:a1e0::/48`) aday adres sayılmıyor; "ağ arayüzü değişti" olayı artık çalışan doğrudan yolu sıfırlamıyor (Teredo/vEthernet yüzünden 4 dakikada 9 yol değişimi oluyordu).
- Açık kalanlar: hotspot düzeninde yoldan bağımsız ~%24 düzenli ping kaybı (büyük olasılıkla yerel Wi-Fi, doğrulanmadı); Wi-Fi'dan hotspot'a geçişte ~6 sn kesinti (hedef 500 ms); Docker köprüsünün `172.x` adresi aday olarak ilan ediliyor; `UZEK_DERP_URL` STUN portunu 3478 sabitliyor; hız testi yapılmadı.

**Kapsam dışı**: imzalı msi/pkg (Faz 6), subnet router / exit node, macOS cihaz testi.
