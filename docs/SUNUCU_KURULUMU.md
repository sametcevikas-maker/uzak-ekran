# Kiralık sunucuya kurulum

Panel, mesh ve toplantılar internetten ulaşılan tek bir sunucuya, tek komutla kurulur. Kararların nedeni: [ADR-019](adr/019-kiralik-sunucu.md).

## Ne almalı

| | En az | Önerilen |
|---|---|---|
| İşlemci | 2 vCPU, x86_64 (Intel/AMD; ARM olmaz) | 4 vCPU |
| Bellek | 4 GB | 8 GB |
| Disk | 60 GB SSD | 100 GB ve üstü (gönderilen dosyalar ve toplantı kayıtları burada durur) |
| Ağ | 100 Mbit, kendine ait bir genel IPv4 | 200 Mbit ve üstü, ayda en az 3 TB ya da sınırsız trafik |
| Sistem | Ubuntu 24.04 ya da 26.04, KVM sanallaştırma (OpenVZ/LXC olmaz: `/dev/net/tun` gerekir) | aynı |

Servisler boşta toplam ~200 MB bellek kullanır. Belleği asıl derleme ister (~1,5 GB). Trafiği görüntü belirler:

| Kullanım | Sunucudan geçen |
|---|---|
| Uzak ekran, doğrudan yol (çoğu zaman) | yok denecek kadar az |
| Uzak ekran, sunucudan geçerken | akışın iki katı: 4 Mbit'lik görüntüde saatte ~3,6 GB |
| 4 kişilik görüntülü toplantı | ~10-20 Mbit, saatte ~5-9 GB (tahmin; sahte kameralarla 9 Mbit ölçüldü) |

Sunucu Türkiye'de olursa gecikme düşer ve üyelerin kişisel verisi yurt dışına çıkmaz (KVKK).

## Kurulum

1. **Alan adı**: yönetim sayfasında bir ad için (örn. `panel.ornek.com`) sunucunun IP'sini gösteren bir **A** kaydı açın. AAAA kaydı açmayın. Cloudflare kullanıyorsanız kaydı "yalnız DNS" (gri bulut) yapın.
2. **Güvenlik duvarı**: sağlayıcının panelinde varsa şunları açın: TCP 22, 80, 443, 3478, 7881 ve UDP 443, 3478, 7882, 41641, 51820, 49160-49359.
3. Sunucuda:

   ```bash
   git clone https://github.com/sametcevikas-maker/uzak-ekran.git /opt/uzak-ekran
   cd /opt/uzak-ekran/infra/sunucu
   sudo ./sunucu.sh kur --alan panel.ornek.com --eposta ben@ornek.com
   ```

   Docker'ı kurar, sırları üretir, imajları derler (ilk seferde 5-15 dakika), https sertifikasını alır, sunucuyu mesh'e ekler ve her parçayı denetler. Eski sunucudan veri taşınacaksa e-posta **eski panelin yöneticisininki** olmalıdır; sohbetler ve toplantılar ona bağlıdır.
4. Yazdığı adresi açın. Parola: `sudo grep ADMIN_PASSWORD .env`.

Yarıda kesilirse ya da `.env` değişirse aynı `kur` komutu yeniden çalıştırılır; veriye dokunmaz.

## Eski sunucudan taşıma

Önce provasını yapın (eski sunucu çalışmayı sürdürür), sonra aynı adımları `-Kapat` ile tekrarlayın. Telefonları yeni sunucuya **taşımadan sonra** ekleyin: yükleme, sunucudaki kayıtların yerine geçer.

1. Eski sunucuda (Windows, Docker Desktop): `infra\sunucu\tasi.ps1` (son geçişte `-Kapat`). Control plane birkaç dakika durur, veri `uzak-ekran-tasima.tar.gz` dosyasına yazılır.
2. Dosyayı gönderin: `scp uzak-ekran-tasima.tar.gz root@panel.ornek.com:/root/`
3. Yeni sunucuda: `sudo ./sunucu.sh geri-yukle /root/uzak-ekran-tasima.tar.gz`. Panelde bilgisayarlar, hesaplar ve sohbetler görünmeli. Sonra dosyayı iki yerden de silin; içinde şifre özetleri ve yazışmalar var.
4. Her bilgisayarda, ajan paketinin klasöründe yönetici olarak: `kur.cmd -ControlPlaneUrl https://panel.ornek.com`. Kayıt anahtarı gerekmez, bilgisayar aynı kalır.
5. Mesh'teki bilgisayarların onayları da taşınır. Panelde daha önce bir erişim kuralı kaydedildiyse o da gelir; [ADR-019](adr/019-kiralik-sunucu.md)'daki `sunucu` kuralını ona elle ekleyin. Telefonları yeniden ekleyin: `sudo ./sunucu.sh telefon ekle samet-iphone`.

**Geri dönmek için** eski sunucuda `docker start docker-control-plane-1`, bilgisayarlarda `kur.cmd -ControlPlaneUrl <eski adres>`. Arada yeni sunucuda yazılanlar eskisinde olmaz.

Panel oturumları taşınmaz, herkes yeniden giriş yapar. `.env`'deki yönetici parolası yeni sunucununkidir; panelden eklenen hesapların parolaları aynı kalır.

## Yönetici hesabını korumak

Panel internete açılınca şifrenizi herkes deneyebilir. İlk girişten sonra **Ayarlar → Profil → İki adımlı girişi aç**'a basın ([nasıl](../KULLANIM_KILAVUZU.md#9a-iki-adımlı-giriş)). Açıkken `sunucu.sh`'nin panele giren komutları (`kur`, `telefon ekle`…) kodu terminalde sorar.

## Üyeliği açmak

Üyelik kapalı gelir. Açmadan önce kalan işler [ADR-017](adr/017-uyelik-ve-id-ile-izin.md)'de.

1. `.env`'de `UZEK_SMTP_*` satırlarını doldurun (doğrulama ve şifre yenileme kodları postayla gider).
2. Aydınlatma metnini hazırlayın: `cp ../docker/metinler/aydinlatma.ornek.md ../docker/metinler/aydinlatma.md`, `[DOLDURUN` yerlerini yazın, hukukçuya okutun. Kalan `[DOLDURUN` varsa metin gösterilmez. Dosya git'e ve yedeğe girmez, kopyasını saklayın.
3. `UZEK_SIGNUP=true` yazıp `sudo ./sunucu.sh kur` çalıştırın. Üye başına sınırlar `UZEK_MEMBER_MAX_*` ile değişir.

Metindeki **Google STUN satırı kalsın**: panel dış adresini bu sunucudan öğreniyor, ama bilgisayarlardaki ajan ve mesh hâlâ Google'ın STUN sunucusuna da soruyor.

## Günlük işler

| Komut (`sudo ./sunucu.sh …`) | Ne yapar |
|---|---|
| `durum` | Servisleri, sertifikayı, STUN'u, dışarıya kapalı olması gereken portları ve yedeği denetler |
| `telefon ekle <ad>` | WireGuard uygulaması için karekod gösterir ve telefonu onaylar; modem ayarı gerekmez |
| `telefon sil <ad>` | Telefonu çıkarır |
| `yedekle` | Veritabanlarını `/var/backups/uzak-ekran/` altına yazar. Her gece 04:00'te kendiliğinden çalışır, son 14 yedek durur |
| `yedekle --hepsi` | Gönderilen dosyalar ve toplantı kayıtlarıyla birlikte; kendiliğinden silinmez |
| `geri-yukle <dosya>` | Yedeği yükler; önce şu anki veriyi yedekler. O yedekten sonra eklenen telefonlar silinip yeniden eklenmeli |
| `iki-adimi-kapat [e-posta]` | Telefonunu ve kurtarma kodlarını kaybeden hesabın iki adımlı girişini kapatır; e-posta yazılmazsa yöneticininkini. Panel birkaç saniye durur |
| `guncelle` | Yeni sürümü indirir, yedek alır, derler, başlatır |
| `geri-al` | Son güncellemeden önceki sürüme döner |

Günlükler (kim ne zaman hangi adresten girdi, servis hataları) sunucunun journald günlüğündedir: `docker compose logs` ya da `sudo journalctl CONTAINER_NAME=uzak-ekran-control-plane-1`. Süresi dolan kendiliğinden silinir; süre 365 gündür, `.env`'de `UZEK_LOG_DAYS` ile değişir (sunucunun kendi günlükleri de aynı süreye uyar). journald en çok diskin onda biri kadar (en çok 4 GB) yer tutar; dolarsa en eskiler süresi dolmadan silinir. Saklama süresi için yasal yükümlülüğünüzü (5651 sayılı kanun) hukukçuya sorun. Yedekler kendiliğinden yalnız sayıyla azalır (aşağıdaki tablo).

Yedekler sunucunun kendi diskindedir. Sunucu kaybolursa onlar da kaybolur; ara sıra başka yere kopyalayın: `scp root@panel.ornek.com:/var/backups/uzak-ekran/*.tar.gz .`

## Bir şey çalışmıyorsa

| Belirti | Neden, çözüm |
|---|---|
| `kur` "A kaydını düzeltin" diyor | Alan adı başka bir IP'yi gösteriyor; kayıt değiştiyse birkaç dakika bekleyin |
| `durum`: https HATA | 80 ve 443 sağlayıcının güvenlik duvarında kapalı olabilir: `docker compose logs caddy` |
| Panel açılıyor, uzak ekran açılmıyor | 3478 ve 49160-49359/udp kapalı olabilir. Paneldeki bağlantı bilgisinde yol "relay" ise görüntü sunucudan geçiyordur |
| Toplantıda görüntü yok | 7882/udp ve 7881/tcp kapalı olabilir |
| Telefon bağlanmıyor | 51820/udp kapalı olabilir: `sudo ./sunucu.sh telefon` son bağlantıyı gösterir |
| Özel mod bilgisayara ulaşmıyor | Bilgisayar mesh'te onaylı olmalı; Windows'ta RDP'nin güvenlik duvarı kuralı mesh bağdaştırıcısına da izin vermeli (gerçek PC'de denenmedi) |
