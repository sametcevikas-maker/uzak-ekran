# ADR-019: İnternete açık tek sunucu, tek https adresi

**Durum**: Kabul edildi — 27 Aralık 2026
**Kod**: `infra/sunucu/`, `apps/control-plane/internal/ice`, `apps/control-plane/internal/store/backup.go`, `apps/meshd/Dockerfile`, `apps/panel/src/lib/iceServers.ts`
**Kurulum**: [docs/SUNUCU_KURULUMU.md](../SUNUCU_KURULUMU.md)

---

## Bağlam

Sunucu bugün evdeki bir PC'de, Docker Desktop'ta çalışıyor ve ona yalnız Tailscale ağındaki cihazlar ulaşıyor. Ev interneti ortak IP'nin (CGNAT) arkasında: telefon mesh'e dışarıdan bağlanamıyor, misafir toplantıya giremiyor, üyelik ([ADR-017](017-uyelik-ve-id-ile-izin.md)) açılamıyor. Bunların hepsi internetten ulaşılan bir makine istiyor.

## Kararlar

### Bir makine, bir alan adı

```
              ┌─ 80, 443 ── Caddy ─┬─ /api/v1, /socket.io, /livekit, /healthz ─► control plane
 internet ────┤                    ├─ /derp ─► DERP
              │                    └─ geri kalanı ─► panel
              ├─ 3478, 49160-49359/udp ── coturn (STUN, TURN)
              ├─ 7881, 7882/udp ───────── LiveKit (toplantı görüntüsü ve sesi)
              └─ 41641/udp, 51820/udp ─── meshd (bilgisayarlar, telefonlar) ──mesh──► evdeki bilgisayarlar
```

- **Tek ad**: tek sertifika, CORS yok, panel control plane'i kendi adresinde buluyor. Panel imajı alan adına bağlı değil.
- **Caddy**: sertifikayı kendisi alıp yeniliyor. nginx + certbot aynı işi üç parçayla yapardı.
- **Docker Compose, Kubernetes değil**: control plane SQLite kullanıyor ve tek örnek çalışıyor ([ADR-005](005-control-plane-kalici-depolama.md)); ikinci makine bir şey kazandırmıyor.
- Servisler `infra/docker/docker-compose.yml`'den `extends` ile gelir. Sunucu dosyasında yalnız farklar yazar, iki kurulum birbirinden ayrı düşmez.
- Docker'ın yayınladığı port ufw'yi aşar. Dışarıya ait olmayan her port 127.0.0.1'e yayınlanır; `sunucu.sh durum` bunu her seferinde denetler.

### Görüntü önce doğrudan, olmazsa sunucudan

Uzak ekran bugüne kadar hep Tailscale'in içindeydi, iki uç birbirine her zaman ulaşıyordu. İnternette iki NAT birbirini delemeyebilir. Panel artık STUN/TURN adreslerini control plane'den alıyor (`GET /api/v1/ice-servers`):

- Kimlik kişiye özel ve 12 saatlik: `<bitiş>:<hesap>` ve onun HMAC'i. coturn aynı sırla doğrular, hesap listesi tutmaz. Sır sunucudan çıkmaz.
- TURN'ü yalnız tarayıcı kullanır; ajan değişmedi, kurulu ajanlar da çalışır.
- Röle iç ağlara, mesh'e ve makinenin kendisine bağlanmaz (`denied-peer-ip`).
- Görüntü rölede de uçtan uca şifrelidir (DTLS-SRTP); sunucu yalnız paket taşır.
- TLS'li TURN (5349) yok: UDP'yi de 3478/tcp'yi de kapatan ağda uzak ekran açılmaz, panel ve toplantı listesi açılır.

### Sunucunun kendi mesh düğümü var

`meshd` burada da çalışır. Telefonlar WireGuard uygulamasıyla buraya bağlanır ([ADR-012](012-telefon-gecidi.md)); genel IP'si olduğu için modem ayarı gerekmez. Özel mod ([ADR-007](007-ozel-mod-windows-uzak-masaustu.md)) evdeki bilgisayarın RDP'sine aynı yoldan ulaşır.

Sunucu mesh'te `sunucu` etiketi taşır ve bilgisayarların yalnız 3389 (RDP) portuna ulaşır: sunucuya giren biri evdeki bilgisayarlara da girmiş olmasın. Telefonlar kendi kimlikleriyle göründüğü için bundan etkilenmez. Panelden kaydedilmiş bir politika bu dosyanın yerine geçer ([ADR-005](005-control-plane-kalici-depolama.md)); eski sunucudan böyle bir politika taşınırsa kural panelde elle eklenmelidir.

### İnternete açılınca gereken sınırlar

Güvenlik gözden geçirmesinde (27 Aralık) bulundu, hepsi iki kurulum için de geçerli:

| Açık | Şimdi |
|---|---|
| Girişsiz `/_next/image` verilen her adresi belleğe indiriyordu | Kapalı (404) |
| İstek gövdesi sınırsız belleğe okunuyordu | 1 MB; dosya yükleme dışında |
| Giriş sınırı adres + e-posta başınaydı: bir adres herkese aynı şifreyi deneyebiliyordu | Adres başına da 15 dakikada 60 giriş (IPv6'da /64 başına) |
| Hesabı olmayan e-posta daha hızlı reddediliyordu | Süre aynı |
| Sohbet dosyaları diski doldurup veritabanını durdurabilirdi | Son 2 GB'a dokunmaz |
| TURN'de hız sınırı yoktu | Yol başına 20 Mbit/s |
| Mesh'teki bir bilgisayar sunucunun kapsayıcı ağına paket yollayabilirdi | meshd kendi adresine gelmeyen paketi düşürür |
| Ajanın ve toplantının oturum anahtarı vekilin hata kayıtlarına düşebilirdi | Kayıtta gizlenir |

28 Aralık'ta firma ayrımı, üyelik, ID ile izin ve misafir linki birlikte sınandı: gerçek control plane ve LiveKit'e karşı, sekiz ayrı yetkiyle (girişsiz, misafir, yalnız toplantı, başka firmanın üyesi ve yöneticisi, sunucu yöneticisi, bilgisayar token'ı…) bütün REST yolları ve sinyal bağlantıları denendi. Bulunan eksikler düzeltildi ve kalıcı teste bağlandı; değişen kurallar ilgili ADR'lerdedir (010, 013, 016, 017, 018).

### Kurmak, güncellemek ve dönmek tek betik

`sunucu.sh kur` yeniden çalıştırılabilir: ayarları uygular, veriye dokunmaz. Sırları kendisi üretir. Her gece ve her güncellemeden önce veritabanlarının yedeğini alır. Çalışan SQLite dosyası kopyalanınca bozuk çıkabildiği için control plane'e `-backup` eklendi (`VACUUM INTO`).

İmajlar sunucuda derlenir. Hazır imaj yayınlamak bir kayıt hesabı ve erişim anahtarı ister; depo gizliye alınırsa yeniden değerlendirilir.

### Eski sunucudan geçiş

Veri tek dosyayla taşınır, sırlar taşınmaz. Ajanlar yeni sunucuda kendi anahtarlarıyla imza atarak girer; yeni kayıt anahtarı gerekmez. Her bilgisayarda adres `kur.cmd -ControlPlaneUrl` ile değişir; eski adresle aynı komut geri döndürür.

## Bulunan ve düzeltilen

- Ajan WebSocket isteğine `Upgrade` başlığını iki kez yazıyordu. Control plane'e doğrudan bağlanınca sorun yoktu, Caddy (ve Go ile yazılmış her vekil) bağlantıyı kuramıyordu. Ajan düzeltildi; kurulu ajanlar için Caddy de başlığı düzeltiyor.
- coturn'de `denied-peer-ip=::` bütün IPv4 adreslerini de reddediyor. Yazılmaz.
- Compose, bağlanan ayar dosyasının içeriği değişince servisi yenilemiyor. `sunucu.sh` ayarların özetini servis etiketine yazar.

## Sınırlar

- Tek makine: kapanırsa her şey durur. Yedek aynı makinededir, başka yere kopyalamak işletene aittir.
- Yalnız IPv4 ve yalnız x86_64.
- Ajan güncellemesi herkese açık GitHub release'inden iniyor ([ADR-008](008-ajan-kendini-gunceller.md)); depo gizliye alınmadan önce bunun yeri değişmeli.
- Panel imajı bağımlılıkları kilit dosyasız kuruyor (`apps/panel/Dockerfile`; kilit depo kökünde): her derleme npm'deki en yeni uyumlu sürümü alır. Üyelik açılmadan önce düzeltilmeli.
- Ağları farklı çok sayıda adresten tek hesaba yapılan şifre denemesi yavaşlatılmaz; iki adımlı giriş yok.
- Üyeliği herkese açmak için [ADR-017](017-uyelik-ve-id-ile-izin.md)'nin listesindeki öbür maddeler hâlâ gerekli.
