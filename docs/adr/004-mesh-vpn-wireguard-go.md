# ADR-004: Mesh VPN veri düzlemi — Go `meshd` + resmi wireguard-go

**Durum**: Kabul edildi — 12 Aralık 2026
**Karar**: 11 Aralık 2026 (karar kartı: "Go meshd + resmi wireguard-go")
**Yerini aldığı**: ADR-003'ün veri düzlemi kararları (elle yazılmış C# WireGuard/Noise, C# NAT traversal, eski Go DERP). ADR-003'ün kontrol düzlemi hedefleri (kayıt, eş dağıtımı, ACL, DERP haritası) geçerli; ayrıntıları PR2'de bu ADR'ye göre yeniden tanımlanır.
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
              |  Control plane (Go)            [PR2]      |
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
- **engine**: wireguard-go cihazını `tun.Device` ya da gVisor netstack üzerinde çalıştırır. `SetPeers` UAPI farkını uygular (mevcut oturumlar korunur). `Status` yol bilgisini ve WireGuard istatistiklerini birleştirir.

## Protokoller

### DERP — `uzakmesh-derp-v1`

WebSocket, yol `/derp`, alt protokol `uzakmesh-derp-v1`, normalde TLS (`tls.mode: manual`; `off` yalnız TLS sonlandıran bir reverse proxy arkasında). Her WS binary mesajı tek çerçevedir: `tip(1) | gövde`. Azami paket yükü 16 KiB (WireGuard paketleri MTU + 32 bayttır).

Handshake:

1. S→C `ServerHello`: `sürüm(1) | sunucu pub(32) | challenge(32)`
2. C→S `ClientHello`: `istemci pub(32) | nonce(24) | box(challenge | ClientInfo JSON)` — istemci özel anahtarından sunucu açık anahtarına mühürlenir. Box'ın açılması istemcinin iddia ettiği anahtarın sahibi olduğunu kanıtlar; rastgele challenge tekrar oynatmayı engeller. `ClientInfo`: `version`, opsiyonel `token` (PR2'de control plane düğüm token'ı).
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

İstemci (magicbind): DERP URL'si başına bir bağlantı; yeniden bağlanma backoff 100 ms → 10 s; keepalive Ping 20 s, Pong zaman aşımı 10 s; home dışındaki DERP 60 s boşta kalınca kapanır.

### Disco (yol keşfi)

Paket: `"UZDSC\x01"(6) | gönderen disco pub(32) | nonce(24) | box(tip(1) | sürüm(1) | gövde)`. Box, gönderenin disco özel anahtarından alıcının disco açık anahtarına NaCl box'tır. Doğrudan UDP ya da DERP üzerinden taşınır.

| Kod | Mesaj | Gövde | Kanal | Amaç |
|-----|-------|-------|-------|------|
| 0x01 | Ping | txid(12) \| gönderen node key(32) \| gönderme zamanı (Unix ms, 8) | UDP veya DERP | Aday adresi yoklar. Node key, disco anahtarının beklenen eşe ait olduğunu doğrular. Saati 60 s'den uzak ya da txid'si daha önce görülmüş Ping düşürülür (tekrar oynatma); eş başına 20 Ping/s. |
| 0x02 | Pong | txid(12) \| ip(16) \| port(2) | Ping'in geldiği yol | Yolun iki yönde çalıştığını kanıtlar. Yalnız Ping'in gönderildiği adresten gelirse kabul edilir. İçindeki gözlenen adres bilgi amaçlıdır, aday olarak kullanılmaz. |
| 0x03 | CallMeMaybe | n × (ip(16) \| port(2)), n ≤ 32 | **yalnız DERP** | Karşı tarafı aynı anda ping atmaya çağırır; iki NAT da eşlemesini açar. Eş başına saniyede en çok bir tane işlenir. |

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
- **Arayüz değişimi**: doğrudan yollar bırakılır, STUN yenilenir, keşif yeniden başlar. STUN ayrıca 20 s'de bir yenilenir.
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

## Güvenlik

| Tehdit | Etki | Önlem / durum |
|--------|------|---------------|
| DERP relay paketleri okur ya da değiştirir | Yok. WireGuard paketleri uçtan uca şifreli ve doğrulanmış; disco NaCl box ile mühürlü. Relay yalnız meta veri görür (kim kiminle, ne zaman, ne kadar) ve paket düşürebilir/geciktirebilir. | Uygulandı. Meta veri görünürlüğü kabul edilen risk (relay'i biz işletiyoruz). |
| Başkasının node key'iyle DERP'e bağlanıp onun paketlerini almak | Özel anahtar olmadan ClientHello box'ı üretilemez; challenge tekrar oynatmayı önler. | Uygulandı. "En yeni bağlantı kazanır" kuralı yalnız anahtarın kendisi çalınırsa sömürülebilir; o durumda WireGuard kimliği zaten ele geçmiştir. |
| Sahte DERP sunucusu (MITM) | Trafiği okuyamaz (yukarıdaki satır), ama düşürebilir ve meta veri toplayabilir. | TLS sertifika doğrulaması (`derp_insecure` yalnız self-signed test için). `derpclient` sunucu anahtarını sabitlemeyi destekliyor, **meshd henüz kullanmıyor** → PR2: DERP haritası sunucu anahtarını taşır, meshd sabitler. |
| Açık relay: kayıtsız istemciler bant ve bellek tüketir (DoS) | Şu an herhangi bir anahtar bağlanabilir. | Sınırlar: 16 KiB paket, istemci başına 512 çerçeve / 1 MiB kuyruk + drop, istemci başına PeerGone token bucket. IP başına bağlantı sınırı yok (reverse proxy arkasında yanıltıcı olur). `verify_clients: true` iken sunucu başlamayı reddeder (fail closed); control plane doğrulaması (PR2) gelene kadar relay internete açık üretim kullanımında kullanılmamalı. |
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
- Gerçek NAT'lar (simetrik NAT, CGNAT, kurumsal firewall) henüz denenmedi; ölçümler loopback.
- ADR-003'teki C# MeshVpn kodu çalışmayan ölü kod hâline geldi; PR3'te `taslak/`'a taşınana kadar yanıltıcı.

## Takip işleri

**PR2 — Control plane mesh API**
- meshd kaydı: node key + disco key + endpoint'ler.
- Çakışmasız IP havuzu: `100.64.0.0/10` + IPv6 ULA `fd7a:7a6b:6d73::/48`.
- ACL'e göre filtrelenmiş eş listesi; paket filtresi kuralları meshd içinde uygulanır.
- Long-poll ile anlık eş güncellemesi; node key rotasyonu.
- DERP `verify_clients` doğrulamasının control plane üzerinden yapılması; DERP haritasında sunucu anahtarı ve meshd'de sabitleme.

**PR3 — Windows**
- Wintun: wireguard-go `tun`; IP ve rotalar: `winipcfg` (`golang.zx2c4.com/wireguard/windows`).
- C# ajan `meshd.exe`'yi başlatır, denetler, düğüm token'ını verir.
- Eski C# WireGuard/Noise/DERP kodu `apps/agent-windows/taslak/`'a taşınır.

**PR4 — İşletim ve paketleme**
- meshd `/metrics`, `meshctl` CLI.
- Paketler: zip, tar.gz, deb, rpm.
- Dokümantasyon (kurulum, sorun giderme).

**Kapsam dışı**: imzalı msi/pkg (Faz 6), subnet router / exit node, macOS cihaz testi.
