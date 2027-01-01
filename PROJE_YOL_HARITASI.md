# Mesh Remote Desktop - Proje Yol Haritası
## AnyDesk + Tailscale + Synergy Hibriti

> **Son güncelleme:** 19 Aralık 2026 · 13-19 Aralık işleri işlendi: ses, günlük kullanım kurulumu,
> Tailscale üzerinden bağlantı düzeltmeleri, ABR, mesh onayı (PR #21-#36)
>
> Bu belge kodun gerçek durumuna göre güncellendi. Her fazda ilk plandaki süre,
> gerçekleşen tarih ve kalan iş için tahmin yan yana verilir.

---

## 📍 Güncel Durum (27 Aralık 2026)

### Özet

- Proje **1 Aralık 2026**'da başladı (ilk commit `8bca480`). 25 Aralık'a kadar 50'den fazla
  PR birleşti (`15f97bd`).
- **Windows'ta uçtan uca çalışan akışlar:** panel girişi → bilgisayar listesi → WebRTC
  bağlantısı, klavye/fare, ortak pano (metin, HTML, RTF, görsel), dosya transferi
  (devam ettirilebilir, BLAKE3 doğrulamalı), Explorer "Gönder" menüsü.
- **PC'ler arası fare ve klavye geçişi (28 Aralık):** ilk sürümünde ajanlar arasında iletim
  yoktu, yeniden yazıldı ([ADR-021](docs/adr/021-pcler-arasi-fare.md)). Konteynerde gerçek sunucu,
  panel ve üç ajanla, aynı gün iki gerçek PC'de denendi: fare, klavye ve kısayollar çalışıyor.
  İlk denemede eksik olan, kopyalananın da öbür PC'ye geçmesi eklendi; o henüz gerçek PC'lerde denenmedi.
- **Ajan tarafında kodu yazılmış ama henüz uçtan uca bağlanmamış:** uzak yazıcı.
- **Ses (13 Aralık, PR #29):** uzak PC'nin sesi (WASAPI loopback → Opus 48 kHz stereo) WebRTC ses izi
  olarak panele geliyor; panel tarayıcıda çalıyor, otomatik oynatma engellenirse "sesi aç"
  düğmesi çıkıyor. SIPSorcery → Chromium uçtan uca testinde stereo doğru çözüldü, gecikme
  ~110 ms; 19 Aralık'ta gerçek PC'de, Tailscale üzerinden sesin geldiği doğrulandı.
- **Günlük kullanım (13-19 Aralık):** ajan Tailscale üzerinden 3 PC'lik düzene geçirildi (ikisi
  çalışıyor, üçüncüsü kurulmayı bekliyor). Paketle
  gelen `kur.cmd` / `kur.ps1` ajanı `%ProgramFiles%\UzakEkran` altına kurar, anahtar çiftini
  üretir ve oturum açılışında başlatan görevi kaydeder (PR #28); sunucu (control plane, DERP,
  panel) bir PC'de Docker ile çalışıyor. Bağlantı kurulamamasının dört kök nedeni bulunup
  giderildi: ajan yalnız varsayılan arayüzün ICE adayını sunuyordu (PR #28), adaylar cevaptan
  önce gittiği için panel atıyordu (PR #28), SIPSorcery trickle adayını `candidate:` önekisiz
  yazıyordu (PR #32) ve control plane soketi kapanınca ajan yeniden bağlanıp sinyal
  mesajlarını dinlemeyi bırakıyordu (PR #34). Zayıf işlemcide (Celeron) takılma için 720p
  seçeneği (PR #26), 3 sn'de bir tam kare ve panelde alım istatistikleri (PR #27), anahtar
  kare aralığı ve ses iş parçacığı önceliği (PR #35) eklendi. Kurulum ve ayarlar
  [KULLANIM_KILAVUZU.md](KULLANIM_KILAVUZU.md)'nda.
- **Oturum kaydı (26 Aralık):** uzak ekran panelden kaydediliyor, kayıt panelde (telefonda da) izleniyor.
  Ajan izleyiciye gönderdiği H.264/VP8 akışını yeniden kodlamadan MP4/WebM dosyasına yazıyor; dosya o
  bilgisayarda kalıyor ([ADR-009](docs/adr/009-oturum-kaydi.md)). Konteynerde uçtan uca denendi, gerçek
  PC'de denenmedi.
- **Toplantılar (26 Aralık, [ADR-010](docs/adr/010-toplanti.md)):** panelde görüntülü ve sesli toplantı,
  ekran paylaşımı, yazışma, el kaldırma, planlama ve köşede süren küçük pencere. Görüntüyü LiveKit
  dağıtıyor, kimin gireceğine control plane karar veriyor; bilgisayarları görmeyen "yalnız toplantı"
  hesabı eklendi. Gerçek cihazlarda görüntü ve ses çalıştı; ekran paylaşımı yalnız konteynerde denendi.
- **Sohbet ve arama (26 Aralık, [ADR-011](docs/adr/011-sohbet.md)):** kişi listesi, birebir ve grup
  yazışması, dosya gönderme ve karşı tarafta çalan sesli/görüntülü arama. Mesajlar ve dosyalar control
  plane'de duruyor, arama LiveKit odasını kullanıyor. Konteynerde üç tarayıcıyla uçtan uca denendi,
  gerçek cihazda denenmedi.
- **Kapalı panelde bildirim (28 Aralık, [ADR-020](docs/adr/020-bildirimler.md)):** telefonun ekranı ya da panel
  kapalıyken arama ve mesaj, Web Push ile bildirim olarak geliyor. İçerik şifreli gidiyor, mesajın metni istenmedikçe
  görünmüyor. Konteynerde Apple'ın hizmetinin bir taklidiyle uçtan uca denendi. Gerçek iPhone'da ilk sürüm
  görünmedi (`sw.js` Safari'nin hiç yanıtlamadığı `setAppBadge`'i bekliyordu); düzeltmesi henüz orada denenmedi.
- **Toplantıda bilgisayar kontrolü, kayıt, takvim (27 Aralık):** toplantıda bir bilgisayar paylaşılıyor ve
  izin verilen kişi onu kullanıyor ([ADR-010](docs/adr/010-toplanti.md)). Toplantı ve aramalar control
  plane'in içindeki kaydediciyle WebM olarak kaydediliyor, Kayıtlar sayfasında izleniyor
  ([ADR-013](docs/adr/013-toplanti-kaydi.md)). Haftalık takvim, tekrarlayan toplantılar ve telefon takvimine
  bağlanma eklendi ([ADR-014](docs/adr/014-takvim.md)). Konteynerde uçtan uca denendi, gerçek cihazda denenmedi.
- **Windows'ta kendi penceresi (27 Aralık, [ADR-015](docs/adr/015-masaustu-penceresi.md)):** ajanla gelen "Uzak
  Ekran" programı paneli WebView2 ile kendi penceresinde açıyor. Pencere kapalıyken de arama çalıyor, mesaj ve
  toplantı haber veriliyor. Wine'da ve Windows CI'da denendi, gerçek bilgisayarda denenmedi.
- **Toplantıya misafir linki (28 Aralık, [ADR-018](docs/adr/018-misafir-linki.md)):** hesabı olmayan kişi bir
  linkle, program kurmadan tarayıcıdan katılıyor; toplantıyı yöneten onu kapıda içeri alıyor ya da geri
  çeviriyor. Misafir kayıtları, kişileri, bilgisayarları ve gelmeden önce yazılanları göremiyor, paylaşılan
  bilgisayarı kontrol edemiyor. Konteynerde gerçek LiveKit'le uçtan uca denendi; gerçek cihazda denenmedi.
- **Hesap silme, günlük süresi, kurulum paketi (1 Ocak 2027, [ADR-017](docs/adr/017-uyelik-ve-id-ile-izin.md)):**
  üye kendi hesabını **Ayarlar → Profil**'den siliyor ve kimsede hesabı kalmayan sohbetler dosyalarıyla gidiyor;
  günlükler kiralık sunucuda bir yıl sonra siliniyor; yeni bilgisayarın kurulum paketi panelden iniyor. Konteynerde
  gerçek control plane ve panelle uçtan uca denendi; gerçek bilgisayarda ve gerçek sunucuda denenmedi.
- **Toplantıda arka plan bulanıklaştırma (2 Ocak 2027, [ADR-010](docs/adr/010-toplanti.md)):** toplantı ve
  aramada kişi kendi kamerasının arka planını bulanıklaştırıyor; işlem tarayıcıda yapılıyor. Konteynerde gerçek
  LiveKit'le uçtan uca denendi; gerçek iPhone'da, gerçek kamerayla ve Windows penceresinde denenmedi.
- **Yetki sınaması (28 Aralık):** firma ayrımı, üyelik, ID ile izin ve misafir linki internete açılmadan önce
  birlikte sınandı; bütün yollar sekiz ayrı yetkiyle denendi, bulunan eksikler düzeltilip teste bağlandı
  ([ADR-019](docs/adr/019-kiralik-sunucu.md)).
- **İki adımlı giriş (31 Aralık, [ADR-022](docs/adr/022-iki-adimli-giris.md)):** isteyen hesap girerken telefonundaki
  doğrulama uygulamasının kodunu da istiyor. Çok adresten tek hesaba yapılan şifre denemeleri günde 20 ile sınırlı,
  sahibinin tanınan cihazları bundan etkilenmiyor. Panel imajı artık kilit dosyasıyla derleniyor. Konteynerde
  bilgisayar ve iPhone görünümüyle, önceki sürüme dönüş dahil uçtan uca denendi; gerçek telefonda denenmedi.
- **E-postayla üyelik ve ID ile izin (27 Aralık, [ADR-017](docs/adr/017-uyelik-ve-id-ile-izin.md)):** isteyen
  kişisel ya da kurumsal hesabını kendisi açıyor, aynı hesabın bilgisayarları doğrudan, ayrı hesaplarınki ID ile
  izin alınarak bağlanıyor. Bilgisayar `kur.cmd -Eposta` ile, kayıt anahtarı üretmeden ekleniyor. Üyelik
  varsayılan olarak kapalı. İki bağımsız hesap ve dört ajanla uçtan uca denendi; gerçek bilgisayarda denenmedi.
  28 Aralık'ta şifremi unuttum, şifre değiştirme, üye başına sınır ve KVKK aydınlatma metni taslağı eklendi.
  Herkese açmadan önce kalanlar (sunucu ve alan adı, posta, metnin doldurulup hukukçuya okutulması, yedek saklama
  süresi) ADR'de.
- **Kiralık sunucu paketi (27 Aralık, [ADR-019](docs/adr/019-kiralik-sunucu.md)):** boş bir Ubuntu sunucuya tek
  komutla https'li panel, control plane, DERP, TURN, toplantı medyası ve telefon geçidi kuruluyor; eski sunucunun
  verisi tek dosyayla taşınıyor. Doğrudan yol açılmayınca görüntü artık sunucudan geçiyor. Konteynerde baştan sona
  denendi; sunucu ve alan adı henüz alınmadı ([kurulum](docs/SUNUCU_KURULUMU.md)).
- **Firma ve kullanıcı ayrımı (27 Aralık, [ADR-016](docs/adr/016-firma-ayrimi.md)):** panelden eklenen hesap
  artık yalnız ona verilen bilgisayarları görüyor ve onlara bağlanıyor; aynı sunucudaki firmalar birbirinin
  bilgisayarını, hesabını ve sohbetini görmüyor. İzin kalkınca açık oturum da kapanıyor. Hesabın adı ve firması
  sonradan değiştirilebiliyor; bilgisayar kartında o bilgisayarın penceresinde açık olan hesap yazıyor. Konteynerde
  önceki sürümün verisiyle, iki firma ve üç ajanla uçtan uca denendi; gerçek bilgisayarda denenmedi.
- **Mesh VPN (Faz 1):** 12 Aralık'ta veri düzlemi Go `meshd` + resmi wireguard-go olarak yeniden
  yazıldı ([ADR-004](docs/adr/004-mesh-vpn-wireguard-go.md)); NAT delme ve DERP yedeği testlerde
  çalışıyor. Control plane'den kayıt, adres, eş listesi ve ACL alıyor; ACL düğümde paket
  filtresiyle uygulanıyor. Windows'ta Wintun bağdaştırıcısıyla çalışıyor; `meshd.exe` ajanın
  içinde geliyor ve mesh varsayılan açık (ajan yönetici olarak çalışıyorsa). Linux için
  systemd servisli arşiv var. 12 Aralık'ta paketli ajanla iki PC arasında saha testi yapıldı:
  ev ağı ile telefon hotspot'u arasında NAT delinerek doğrudan yol kuruldu (~115 ms), UDP
  engellenince 1,6 sn'de DERP'e geçti, açılınca 1 sn'de doğrudan yola döndü
  ([sonuçlar](#saha-testi-sonuçları-12-aralık-2026)). Yeni düğüm mesh'e ancak panelde
  ("Mesh Ağı") onaylanınca katılır ve boş ACL hiçbir şeye izin vermez. 22 Aralık'ta tek
  kullanımlık, süreli kayıt anahtarı ve silinen bilgisayarın engellenmesi eklendi
  ([ADR-006](docs/adr/006-tek-kullanimlik-kayit-anahtari.md)).
- **Video:** 10 Aralık'ta taslak sınıflarla bozulan görüntü kodlama 12 Aralık'ta (PR #12)
  düzeltildi; ajan yeniden libvpx ile gerçek VP8 kodluyor. Aynı gün panelden diğer PC'ye
  uçtan uca görüntü testi yapıldı: görüntü geliyor; testte çıkan control plane çökmesi,
  ajanın yeniden bağlanamaması (PR #17), panelin Socket.IO bağlantı sızıntısı (PR #19),
  fare/klavye eşlemesi ve kayıptan sonra görüntü donması (PR #20) düzeltildi. Panel sayfası
  yenilenince ajan artık yeni oturumu kuruyor (PR #21). Alıcının RTCP kayıp raporları ve ABR
  döngüsü PR #36'da bağlandı. PR #38 Media Foundation H.264 kodlayıcısını ekledi: ajan
  donanım kodlayıcısı (Intel QSV, NVENC, AMF) bulursa H.264 sunar, tarayıcı H.264 istemezse ya
  da donanım yoksa VP8'e döner. Konteynerde Chromium'a H.264 akışı ve Windows CI'da Microsoft
  yazılım kodlayıcısıyla kodla/çöz doğrulandı; 22 Aralık'tan beri gerçek Intel donanımında
  çalışıyor ([Bilinen sorunlar](#bilinen-sorunlar)).

- **Görüntü (22-25 Aralık):** donanım H.264 gerçek PC'de 28-30 fps veriyor; H.264'te ilerlemeyen
  RTP zaman damgası (PR #56) ve ~22 fps'lik yakalama sınırı (PR #57) giderildi. Panel gerçek
  telefondan kullanıldı, akıcılığı kullanıcı onayladı. Panel varsayılan olarak karanlık temayla
  açılıyor (PR #63).
- **Ajanı panelden güncelleme (26 Aralık, [ADR-008](docs/adr/008-ajan-kendini-gunceller.md)):**
  master'a giren her değişiklik bir ajan release'i yayınlar; paneldeki "Güncelle" düğmesi
  bilgisayara yalnız sürüm numarasını yollar, bilgisayar paketi GitHub'dan indirip doğrular,
  kurar ve yeni ajan bağlanamazsa eskisine döner. Gerçek PC'de henüz denenmedi; her
  bilgisayara bir kez daha elle kurulum gerekiyor.
- **Özel mod (23 Aralık):** panelde "Özel bağlan", bilgisayarın kendi ekranı kilitliyken Windows
  oturumunu yalnız panelde açar ve giriş ekranındaki bilgisayara da bağlanır. Windows Uzak
  Masaüstü'nü `guacd` üzerinden kullanır ([ADR-007](docs/adr/007-ozel-mod-windows-uzak-masaustu.md)).
  Gerçek Windows'ta Microsoft hesabının parolasıyla giriş ve `tscon` ile ekranın geri verilmesi
  çalıştı, paneldeki "Normal bağlantıya geç" de. Görüntüyü, ajan varsa normal modun videosu
  gösterir; sahada donanım H.264 ile 28-30 fps verdi. Giriş ekranından bağlanma sahada henüz
  denenmedi. Windows Home'da çalışmaz.

### Durum işaretleri

| İşaret | Anlamı |
|--------|--------|
| ✅ | Tamam: kod master'da, testli ve uçtan uca bağlı |
| 🟡 | Kısmi: çalışan kod var ama eksik parça var, yalnızca Windows ya da uçtan uca bağlı değil |
| 🧱 | İskelet: yalnızca arayüz/model ya da sahte (stub) uygulama |
| ⬜ | Başlanmadı |

### Fazlar ve geliştirme süreleri

| Faz | İlk plan | Gerçekleşen | Durum | Kalan iş (tahmin) |
|-----|----------|-------------|-------|-------------------|
| **0** Temel altyapı | Hafta 1-2 | 1-10 Ara 2026 | 🟡 Büyük ölçüde tamam | ~1 hafta |
| **1** Core Mesh VPN | Hafta 3-5 | 10-12 Ara 2026 (12 Ara: meshd, control plane, Wintun, paketleme PR #13-#16; saha testi PR #18) | 🟡 Windows ve Linux'ta uçtan uca ve paketli, iki PC arası NAT saha testi geçti; yeni düğüme yönetici onayı ve boş ACL=reddet var; tek kullanımlık kayıt anahtarı var (22 Ara), macOS denenmedi | 1-2 gün (+ Mac'te deneme) |
| **2** Remote Desktop Core | Hafta 6-10 | 1-7 Ara 2026 (+12 Ara VP8 ve panelden uçtan uca test düzeltmeleri, PR #12, #17, #19, #20, #21; 13-19 Ara 3 PC'de günlük kullanım düzeltmeleri, PR #26-#35) | 🟡 Windows, H.264 donanım (28-30 fps, sahada) ve VP8 + ses + fare/klavye panelden uçtan uca çalışıyor (evin dışından Tailscale ile de); ABR sahada denenmedi | 2-3 gün (Windows) |
| **3** KVM & Pano | Hafta 11-13 | 10-11 Ara 2026 (28 Ara: fare geçişi yeniden yazıldı, ADR-021) | 🟡 Pano ve fare geçişi çalışıyor (geçiş iki gerçek PC'de denendi); panonun geçişi gerçek PC'lerde denenmedi | ~1 hafta |
| **4** Dosya Transferi | Hafta 14-16 | 10-11 Ara 2026 | ✅ Çekirdek tamam | ~1 hafta |
| **5** Gelişmiş Özellikler | Hafta 17-22 | 11 Ara 2026 (ajan tarafı kod; 13 Ara ses panele bağlandı; 27 Ara firma ve kullanıcı ayrımı, üyelik ve ID ile izin) | 🟡 Kısmi (ses bağlı ve sahada doğrulandı) | 3-5 hafta |
| **5b** Toplantılar (plana 26 Ara'da eklendi) | — | 28 Ara 2026 (oda, ekran paylaşımı, kalıcı sohbet, arama, dosya; bilgisayar kontrolü, kayıt, takvim; Windows penceresi; hesapsız misafir; kapalı panelde bildirim) | 🟡 Kısmi: misafir linki ve bildirim gerçek cihazda denenmedi | 1 hafta |
| **6** Otomatik Güncelleme | Hafta 23-25 | 26 Ara 2026 (panelden güncelleme) | 🟡 Kısmi: panelden güncelleme ve geri alma var (sahada denenmedi); imzalama, kanallar, kademeli dağıtım yok | ~1 hafta (+ sahada deneme) |
| **7** Mobil & Web | Hafta 26-30 | — | ⬜ Başlanmadı | 6+ hafta |

**Toplam:** İlk plan 30 haftaydı. Windows için v1.0'a (Faz 0-5, Linux/macOS ajanları
hariç) kalan iş **yaklaşık 10-14 hafta** (2,5-3,5 ay) olarak tahmin ediliyor. Linux ve
macOS ajanları ayrıca 4-6 hafta sürer.

> **Tahminler nasıl verildi:** Tek geliştirici + Claude Code ile Aralık'ta görülen hıza
> göre (Faz 3 ve Faz 4'ün çekirdeği birer-iki günde yazıldı). Kod yazımı hızlı ilerliyor;
> süreyi asıl belirleyen, gerçek donanımda (GPU kodlayıcı, iki PC, NAT arkası ağ) test ve
> entegrasyon. Tahminler kesin değildir; her faz bitişinde güncellenmelidir.

### Test durumu (CI, master `9273341`, 19 Aralık)

| Bileşen | Test | Sonuç |
|---------|------|-------|
| Windows ajanı: dosya transferi | 100 | ✅ |
| Windows ajanı: girdi ve pano (fare/tuş eşlemesi dahil) | 73 | ✅ |
| Windows ajanı: Synergy / KVM | 119 | ✅ |
| Windows ajanı: video ve ses kodlama (VP8/libvpx, BGRA→I420, video kaynağı, Opus, ABR denetleyicisi) | 77 | ✅ |
| Windows ajanı: mesh (meshd denetimi, token, gömülü paket) | 17 | ✅ |
| Windows ajanı: genel (control plane token'ı, uzak girdi, SDP, ses, sinyal yeniden bağlanma, ICE ayarları, basılı kalan tuşlar) | 100 | ✅ |
| Panel: Jest (Synergy bileşenleri, Socket.IO/WebRTC sağlayıcıları, uzak girdi, mesh yolları, Mesh Ağı onay sayfası) | 169 | ✅ |
| Panel: Node testleri (dosya 17, pano 7, düzen 12) | 36 | ✅ |
| Control plane (Go): `auth`, `node`, `mesh` (adres havuzu, ACL, login/poll, düğüm onayı, DERP doğrulama, yol raporları), ajan WebSocket yazma kilidi, kayıt anahtarı | 45 test fonksiyonu | ✅ |
| DERP (Go): anahtar, STUN, röle sunucusu | 16 test fonksiyonu | ✅ |
| meshd (Go): disco, yol seçimi, 2-3 düğümlü mesh (netstack), paket filtresi, control istemcisi, yol raporu, `meshctl`, telefonlar | 87 test fonksiyonu | ✅ |
| Mesh uçtan uca, Linux: control plane + DERP + iki meshd (gerçek ikili dosyalar, TUN, systemd paketi, düğüm onayı, panel yol API'si) | `apps/meshd/scripts/e2e-control.sh` | ✅ |
| Mesh uçtan uca, Windows: Wintun bağdaştırıcısı (CI "Mesh Windows E2E") | `apps/meshd/scripts/e2e-windows.ps1` | ✅ |
| Windows ajan paketi (meshd + wintun gömülü tek dosya, CI "Agent Package") | `paketle.ps1` + gömülü paket testi | ✅ |
| Docker imajları (control-plane, derp, panel) + panel duman testi | Build | ✅ |
| İki ajanlı entegrasyon (fare ve klavye geçişi, aralarında gerçek WebRTC) | PR'larda ve master push'unda | ✅ |
| Mesh saha testi: iki gerçek Windows PC, farklı NAT (elle, 12 Ara) | `apps/meshd/scripts/saha` | ✅ ([sonuçlar](#saha-testi-sonuçları-12-aralık-2026)) |
| Panelden ajana uçtan uca görüntü/girdi/ses (elle, 12-19 Ara, 2-3 PC; 14 Ara'dan beri evin dışından Tailscale ile) | — | ✅ PR #17, #19, #20, #21, #28, #32, #34 sonrası |

Zorunlu kontroller (dal koruması): **Windows Agent Tests**, **Web Panel Tests**,
**Build Verification**, **Docker Build Test**. master'a yalnızca PR ile girilir.

### Bilinen sorunlar

1. **Video: ABR sahada denenmedi.** H.264 donanım kodlayıcısı 22-25 Aralık'ta gerçek PC'de doğrulandı. 10 Aralık'taki `a0a31f6`
   ile gelen sahte kodlayıcılar 12 Aralık'ta (PR #12) düzeltildi: `SoftwareVp8Encoder`
   libvpx ile gerçek VP8 kodluyor (ekran içeriği modu, CBR, panelden PLI/FIR gelince
   anahtar kare). PR #38 ile `MediaFoundationH264Encoder` gerçek: Media Foundation H.264
   MFT'si (donanım önce; Microsoft yazılım kodlayıcısı yalnız `AllowSoftwareH264` ile),
   düşük gecikme, CBR, B karesiz, baseline profil. Ajan başlarken kısa bir deneme kodlaması
   yapar; geçerse SDP'de H.264 (packetization-mode=1) ve VP8 sunar, tarayıcının teklifinde
   önce gelen ve bizde çalışan kodlayıcı seçilir. Kodlayıcı üst üste 3 kez hata verirse sonraki
   panel oturumu VP8'e döner. Gerçek Intel QSV'de (aszyhome) çalışıyor; CI'da donanım yok.
   ABR: PR #31 denetleyiciyi düzeltti
   (geri bildirim yokken bit hızı ayardaki değerde kalır; önceden her oturumda ~16 sn'de
   30 Mbps'ye tırmanıyordu). PR #36'da iki eksik daha giderildi: `_isConnected` hiç `true`
   olmadığı için ABR döngüsü kodlayıcıya hiçbir zaman bit hızı vermiyordu, ve alıcının RTCP
   raporları denetleyiciye ulaşmıyordu. Artık tarayıcının rapor ettiği video kaybı denetleyiciye
   gidiyor. Gerçek ağda (Tailscale/DERP, zayıf Wi-Fi) denenmedi; denetleyici yalnız kayıp
   oranına bakıyor (RTT, REMB ve transport-cc kullanılmıyor). VP8 kodlayıcı bit hızı düşüşüne
   yavaş ve eksik uyuyor: Windows CI'daki testte (720p, 30 fps) 4000'den 500 kbps'ye inince
   1,5 sn sonra hâlâ ~2,2 Mbps üretiyordu (`BitrateChange_ActuallyChangesOutputSize` yalnız
   yönü denetliyor). Linux'ta libvpx 1.14 ile aynı ayarlar ([deney](docs/deneyler/vp8-bit-hizi.c),
   simüle saat) bunu yeniden üretmedi: gürültülü gri içerikte hedef 0,5 sn içinde izleniyor
   (4000 → ~530 kbps, geri 4000'e ~1 sn). Ekran benzeri içerikte (160x120'lik rastgele bir bölge
   her karede değişiyor) çıktı 500 kbps hedefte 1,2 Mbps'de kalıyor: tavan nicemleyici
   (`RcMaxQuantizer` 56; 63'te 0,9 Mbps) sıkıştırılamaz içeriği hedefin altına indirmiyor.
   Buna göre tampon ayarı (500/600/1000 ms) suçlu görünmüyor; CI'daki fark Windows'taki libvpx
   sürümünden ya da gerçek zamanlı pts'ten gelebilir, doğrulanmadı. Panel sayfası
   yenilenince ajan yeni oturumu kuramıyordu; PR #21 ile giderildi (yeni offer'da yeni
   `RTCPeerConnection`). Diğer PC'de (Celeron J4125) 1080p30 yazılım VP8 işlemciyi %100'e
   dayıyor; 720p seçeneği (PR #26) ve PR #35 ayarları hafifletti, donanım kodlayıcı hâlâ
   öncelikli. Panelde hiçbir şey yapmayan düğme, gösterge ve ayarlar kaldırıldı
   (kalite seçici, yüzen araç çubuğu, sahte bağlantı kalitesi rozeti, kullanılmayan
   ayarlar); tam ekran artık tarayıcının tam ekranı, ekran görüntüsü PNG olarak iniyor ve
   **Ekran Görüntüleri** sayfasında listeleniyor, kart menüsünden dosya aktarımı ve kaldırma
   çalışıyor. Panel testinde bulunup düzeltilenler: control plane'in ajan WebSocket'ine
   aynı anda yazıp çökmesi ve ajanın token hatasıyla geri bağlanamaması (PR #17), panelin
   control plane yeniden başlayınca ~40 Socket.IO bağlantısı açması (PR #19), farenin sol
   üst köşede kalması, sağ tıkın sol tık gitmesi, klavyenin çalışmaması ve SDP'de
   `nack pli`/`ccm fir` olmadığı için kayıptan sonra 3-10 sn donma (PR #20).
   Ekran kilitliyken ve UAC penceresi açıkken normal bağlantı ekranı gösteremez, panel bunu
   yazar; kilit açılınca ajan gerçek ekrana kendisi döner. Kilit ekranını göstermek için
   ajanın SYSTEM servisi olarak çalışması gerekir; kilitli bilgisayara özel modla (ADR-007)
   bağlanılabilir.
2. **Mesh VPN: güvenlik varsayılanları ve saha testinde kalan bulgular.** İki PC arası saha
   testi (12 Ara, [sonuçlar](#saha-testi-sonuçları-12-aralık-2026)) doğrudan yolu ve DERP
   yedeğini gerçek ağda doğruladı. Açık kalanlar:
   - Tek kullanımlık, süreli kayıt anahtarı eklendi, ama ortak anahtar (`UZEK_ENROLLMENT_KEY`)
     geçiş için hâlâ açık: bilen biri yeni bilgisayar kaydedebilir ve engellenen bilgisayar yeni
     bir kimlikle dönebilir. Kapatma adımları: [KAYIT_ANAHTARI.md](docs/KAYIT_ANAHTARI.md#ortak-anahtarı-değiştirmek-ya-da-kapatmak).
   - (14 Ara'da giderildi: Docker/WSL/Hyper-V sanal bağdaştırıcılarının adresleri artık aday
     olarak ilan edilmiyor, meshd `exclude_interfaces`; `UZEK_DERP_URL` STUN portunu ezmiyor,
     STUN adresi `UZEK_DERP_STUN` ile ayrıca verilebiliyor.)
   - (26 Ara'da açıklandı: hotspot'taki ~%24 ping kaybı mesh'in ya da hotspot'un değil, ölçümün
     hatasıydı; [ayrıntı](#saha-testi-sonuçları-12-aralık-2026).)
   - Ağ değişiminde (ev Wi-Fi'ı → hotspot) sahada kesinti ~6 sn idi. 26 Ara'da DERP bağlantısı ağ
     değişince hemen yenilenir oldu; laboratuvarda (karşı taraf güvenlik duvarı arkasında) kesinti
     40 sn'den 1 sn'nin altına indi. Sahada yeniden ölçülecek; hedef 500 ms.
   - Hız ölçümü eklendi (`meshctl hiz`), Windows'un 64 KB'lik UDP tamponu büyütüldü (500 Mbit/s,
     50 ms'lik benzetimde TCP 205'ten 435 Mbit/s'ye çıktı). Gerçek PC'lerde ölçülmedi.
   - Telefon ve tablet: resmi WireGuard uygulaması bir PC'nin meshd'si üzerinden mesh'e giriyor
     ([ADR-012](docs/adr/012-telefon-gecidi.md)). 27 Aralık'ta iPhone aynı Wi-Fi'da Windows
     geçide bağlandı ve paneli mesh adresinden açtı. Dışarıdan bağlantı ve modemde port
     yönlendirme denenmedi.
   - Uzak ekranın görüntüsü mesh'ten geçiyor (31 Aralık, laboratuvar): önceden Windows güvenlik
     duvarı mesh bağdaştırıcısında ajana gelen paketi tutuyordu. Paneldeki istatistik satırı yolu
     yazar (`yol: mesh`), `?yol=mesh` ile açılan panel yalnız mesh'i kullanır. Gerçek PC ve iPhone
     arasında denenecek.
   - Ajan yönetici olarak (servis ya da yükseltilmiş) çalışmıyorsa mesh kapalı kalır.
     Windows'ta mesh bağdaştırıcısına gelen bağlantılar varsayılan olarak yalnız ping'e ve
     ajanın UDP'sine açık (`Agent:Mesh:WindowsFirewall`). Mesh, control plane'de kayıt anahtarı
     (`UZEK_ENROLLMENT_KEY`) tanımlı değilse kapalıdır.
   - macOS kodu bir Mac'te denenmedi; deb/rpm/msi paketi ve imzalama yok (Faz 6).
3. **Bağlanmamış Faz 5 parçaları.** Yazıcı servisini panelden ya da control plane'den tetikleyen
   bir yol yok. (Saha testinde görülen "ffmpeg yok" kayıt hatası giderildi: kayıt artık ffmpeg
   kullanmıyor, [ADR-009](docs/adr/009-oturum-kaydi.md).)
4. **Control plane durumu.** `storage.path` ayarlıysa düğüm kaydı (kimlik, açık anahtar, panel
   etiketleri) ve panelden kaydedilen politika bir SQLite dosyasında kalıyor
   ([ADR-005](docs/adr/005-control-plane-kalici-depolama.md),
   [KALICI_DEPOLAMA.md](docs/KALICI_DEPOLAMA.md)); ayarlı değilse hepsi bellekte ve her
   yeniden başlatmada kayboluyor. Kullanıcılar config'ten okunuyor. Mesh adres ve anahtar
   eşlemeleri hâlâ ayrı bir JSON dosyasında (`mesh.state_file`). docker-compose'daki
   PostgreSQL ve Redis kullanılmıyor. Canlı sunucuda `storage.path` 20 Aralık'ta açıldı.
   Panelden silinen ajan artık engelleniyor (ADR-006); bu sürümün canlı kurulumu bekliyor.
5. **Git geçmişinde özel anahtar.** `apps/deploy-single/appsettings.json` içindeki gerçek ajan
   özel anahtarı PR #36'da depodan çıkarıldı (yerine anahtarsız `appsettings.example.json`),
   ama depo herkese açık ve anahtar geçmişte duruyor: ele geçmiş sayılmalı. Bu anahtarı
   kullanan bir ajan varsa yenilenmeli, isteğe bağlı olarak geçmiş temizlenmeli
   ([GUVENLIK_ANAHTAR_YENILEME.md](GUVENLIK_ANAHTAR_YENILEME.md)). Güncel ajanlar anahtar çiftini
   kendileri üretiyor.
6. ~~**CI'da ara sıra düşen test.**~~ meshd'nin `TestNodeRotatesExpiredKeyAndAppliesMap`
   testindeki bekleme yarışı PR #27'de düzeltildi; sonraki master çalışmaları yeşil.
7. **Kayıt anahtarı zorunlu.** Yeni bilgisayar tek kullanımlık ya da ortak anahtar olmadan
   kaydolamaz (yalnız geliştirmede `UZEK_ALLOW_OPEN_ENROLLMENT=true`). Anahtarsız çalışan bir kurulum bu sürüme
   yükseltilmeden önce [docs/KAYIT_ANAHTARI.md](docs/KAYIT_ANAHTARI.md)'deki geçiş adımları
   uygulanmalı.
8. ~~**Bilgisayardan dosya indirme yavaş.**~~ 30 Aralık'ta düzeltildi: 100 Mbit/s, 20 ms'lik bir
   hatta (konteynerde) 100 MB, yaklaşık 9 dakika yerine 10 saniyede iniyor. SIPSorcery 10.0.17'nin
   SCTP göndericisinin tıkanıklık penceresi büyümüyordu; 11.0.1'e geçildi ve orada kalan "bir
   seferde 4 paket" sınırı yükseltildi (`SctpBurst`). Gerçek PC'de henüz denenmedi.

### 🎯 Sıradaki adımlar (öncelik sırasıyla)

1. **Video** (Faz 2.5): H.264 donanım yolu sahada çalışıyor. Sırada PR #36'daki ABR
   bağlantısını zayıf ağda sahada izlemek ve VP8'in bit hızı düşüşüne yavaş uymasının
   nedeni.
2. **Saha testi:** görüntü, ses ve girdi 2-3 PC'de denendi; sırada pano ve dosya transferi (28 Ara'da konteynerde denendi, gerçek PC'de değil), kopyalananın PC'ler arasında geçmesi,
   "Gönder" menüsü (`shell-install` henüz gerçek makinede denenmedi) ve üçüncü PC'nin kurulumu.
3. **Faz 5 parçalarını bağla:** panelden ekran seçimini (PR 65) iki ekranlı bir PC'de deneme,
   panelden uyandırmayı uyuyan gerçek bir PC'de deneme.
4. **Güvenlik temizliği:** `apps/deploy-single` anahtarı PR #36 ile depodan çıktı; o anahtarı
   kullanan ajan varsa yenile, isteğe bağlı olarak git geçmişini temizle.
5. **Mesh VPN** (Faz 1): saha testi yapıldı (PR #18); yeni düğüme yönetici onayı ve "boş
   ACL = reddet" ve tek kullanımlık kayıt anahtarı eklendi. Sıradakiler: hızı ve
   ağ değişimindeki kesintiyi iki gerçek PC'de yeniden ölçmek, telefon bağlantısını (ADR-012)
   gerçek bir telefonla denemek.
6. **Kayıt anahtarı** (ADR-006): tek kullanımlık anahtar ve engelleme sürümünü canlı sunucuya
   kurmak (önce veritabanı yedeği), birkaç gün sonra ortak anahtarı kapatmak. Mesh durumunu da
   SQLite'a taşımak isteğe bağlı.
7. **Ajan güncellemesi (ADR-008):** sunucuyu ve paneli güncelle, her bilgisayara bir kez
   elle kur, sonra panelden güncellemeyi önce başında olunan bir bilgisayarda dene
   (gözetimsiz bilgisayar en son).

---

## 🎯 Vizyon Özeti

| Bileşen | Referans | Hedef |
|---------|----------|-------|
| **Mesh VPN** | Tailscale | WireGuard tabanlı P2P, DERP relay fallback, NAT traversal otomatik |
| **Remote Desktop** | AnyDesk | GPU-accelerated capture, düşük gecikme, çoklu platform |
| **KVM (Keyboard/Video/Mouse)** | Synergy/Barrier | Tek klavye/fare ile çoklu bilgisayar kontrolü, clipboard sync |
| **Dosya Transfer** | AnyDesk + KDE Connect | Sürükle-bırak, resume, progress |
| **Otomatik Güncelleme** | Tailscale | Imzalı paketler, rollback, delta updates |

**Mimari:** **Hibrit Mesh** — Önce doğrudan P2P (WireGuard), olmazsa DERP relay üzerinden. Merkezi koordinasyon sunucusu (control plane) sadece keşif ve sinyal için, veri yolu P2P.

---

## 📐 Mimari Kararlar

### 1. Bağlantı Katmanı (Data Plane)
```
┌─────────────────────────────────────────────────────────────┐
│                    CONTROL PLANE (Sunucu)                   │
│  • Node registry & discovery    • DERP relay coordination   │
│  • Auth/ACL (tailnet policy)    • Metrics/health            │
│  • Key distribution             • Update server             │
└─────────────────────────────────────────────────────────────┘
                              ▲
              ┌───────────────┼───────────────┐
              ▼               ▼               ▼
        ┌─────────┐     ┌─────────┐     ┌─────────┐
        │ Node A  │◄───►│ Node B  │◄───►│ Node C  │
        │ (Win)   │P2P  │ (Linux) │P2P  │ (macOS) │
        └─────────┘     └─────────┘     └─────────┘
              ▲               ▲               ▲
              │               │               │
              ▼               ▼               ▼
        ┌─────────────────────────────────────────────┐
        │              DERP RELAY (Fallback)          │
        │  Global anycast: fra, sin, nyc, syd, ...    │
        └─────────────────────────────────────────────┘
```

### 2. Protokol Seçimleri

| Katman | Teknoloji | Gerekçe |
|--------|-----------|---------|
| **VPN/Tunnel** | WireGuard (userspace: `wireguard-go` / `boringtun`) | Kernel bağımsız, cross-platform, audit edilmiş |
| **Signaling** | WebSocket + Noise protocol (Tailscale benzeri) | NAT traversal, key exchange, reconnection |
| **Desktop Stream** | **WebRTC DataChannels** (VP9/AV1 + Opus) | P2P uyumlu, hardware encode/decode, adaptive bitrate |
| **KVM Input** | İki ajan arasında ayrı WebRTC bağlantısı, RTP izi (ADR-021) | Veri kanalı 13-25 ms geciktiriyor, RTP izi 0,2 ms |
| **File Transfer** | WebRTC DataChannel (reliable, ordered) + QUIC fallback | Resume destekli, büyük dosyalar için |
| **Control API** | gRPC (HTTP/2) + REST (panel) | Panel-sunucu, agent-sunucu iletişimi |

### 3. Plan ile gerçekleşen arasındaki farklar

| Konu | İlk plan | Gerçekleşen (Aralık 2026) |
|------|----------|---------------------------|
| Ajan dili | Rust (tek kod tabanı) | **C# / .NET 8** Windows ajanı; macOS için Swift iskeleti |
| WebRTC | `webrtc-rs` / `gstreamer-webrtc` | Ajanda **SIPSorcery**, panelde tarayıcının kendi WebRTC'si |
| Sinyal | WebSocket + Noise | Panel **Socket.IO v4**, ajan `/api/v1/ws` (WebSocket) |
| Kimlik doğrulama | Ed25519 + Noise_IK | Kullanıcı girişi (bcrypt) + **JWT**; ajan kaydı **ECDSA P-256** imzalı |
| Video | VP9/AV1 donanım | VP8 (libvpx, yazılım) çalışıyor; H.264 (MediaFoundation, donanım) PR #38'de, sahada denenmedi |
| Dosya bütünlüğü | BLAKE3 | **BLAKE3** (protokol v2, ajan ve panelde yönetilen kod) |
| Synergy | Rust `synergy-proto` crate | C# `UzakEkran.Agent.Synergy`, ajandan ajana kendi protokolü (ADR-021) |
| Paketleme | `.msi`, `.deb`, `.rpm`, `.pkg` | Windows için tek dosya, self-contained EXE |

### 4. Platform Bazlı Yakalama Stratejisi

| Platform | Ekran Yakalama | Input Enjeksiyonu | GPU Encode |
|----------|----------------|-------------------|------------|
| **Windows 10/11** | **WGC (Windows Graphics Capture)** + DXGI Desktop Duplication fallback | `SendInput` / `Windows.UI.Input` (virtual input) | **NVENC / QSV / AMF** via `MediaFoundation` / `D3D11` |
| **Linux (Wayland)** | **PipeWire** (ScreenCast portal) + DMA-BUF | `uinput` / `libei` (Linux Input Event) | **VA-API / NVENC** via `gstreamer` / `ffmpeg` |
| **Linux (X11)** | XFixes + XDamage + XShm | `uinput` / `XTest` | VA-API / NVENC |
| **macOS** | **ScreenCaptureKit** (macOS 12.3+) + CGDisplayStream fallback | `CGEventPost` / `IOHID` (virtual HID) | **VideoToolbox** (H.264/HEVC hw encode) |
| **Web Client** | WebRTC `getDisplayMedia()` | WebRTC DataChannel → Virtual Keyboard/Mouse | Browser WebCodecs / WebGPU |
| **Headless/Server** | **Virtual Display Driver** (Windows: `IddSampleDriver`, Linux: `dummy`/`vkms`, macOS: `VirtualDisplay`) | Same as above | Same as above |

---

## 🗓️ Aşamalı Yol Haritası

### FAZ 0: Temel Altyapı — 🟡 Büyük ölçüde tamam

**İlk plan:** Hafta 1-2 · **Gerçekleşen:** 1-7 Aralık 2026 (`8bca480`, `0adefd8`), kimlik doğrulama ve ajan kaydı 10 Aralık · **Kalan:** ~1 hafta

| Görev | Açıklama | Teslimat | Durum |
|-------|----------|----------|-------|
| **0.1** | Monorepo kurulumu (Turborepo/Nx) | `apps/agent`, `apps/control-plane`, `apps/panel`, `packages/*` | ✅ npm workspaces + Turborepo |
| **0.2** | WireGuard userspace entegrasyonu (`wireguard-go` / `boringtun`) | `packages/wireguard/` - cross-platform wrapper | ✅ `apps/meshd`: resmi wireguard-go (ADR-004); eski C# taslağı `taslak/`'ta |
| **0.3** | DERP relay sunucusu (Go) | `apps/derp/` - Tailscale DERP kompatible | ✅ Gerçek röle + STUN, anahtar kanıtlı istemci, control plane doğrulaması, testli (Tailscale ile tel uyumu hedeflenmedi) |
| **0.4** | Control plane API (gRPC + REST) | Node registry, auth, ACL, key distribution | ✅ REST + gRPC, JWT, kullanıcı girişi, imzalı ajan kaydı (kayıtlar `storage.path` ile SQLite'ta) |
| **0.5** | CLI araçları: `meshctl` (node yönetimi, debug) | Kurulum, login, status, diag komutları | 🟡 `meshctl status/ping/metrics/version` (Go, meshd'nin yerel API'si üzerinden); login ve node yönetimi yok |
| **0.6** | Temel güvenlik: Ed25519 node keys, Noise_IK handshake | Mutual auth, forward secrecy | 🟡 ECDSA P-256 node anahtarı + imzalı kayıt + JWT; Noise_IK kodu ağda kullanılmıyor |

**Kalan:** node kaydını PostgreSQL'e taşıma (2-3 gün), `meshctl` login/yönetim komutları (1-2 gün).

---

### FAZ 1: Core Mesh VPN — 🟡 Windows ve Linux'ta çalışıyor ve paketli, NAT saha testi geçti

**İlk plan:** Hafta 3-5 · **Gerçekleşen:** 10-11 Aralık 2026 C# iskeleti (hiç paket taşımadı); 12 Aralık'ta Go `meshd` + resmi wireguard-go ile yeniden yazıldı ([ADR-004](docs/adr/004-mesh-vpn-wireguard-go.md)), control plane'e bağlandı, Windows ajanına gömüldü (PR #13-#16), iki PC arası saha testi yapıldı ve bulunan iki hata düzeltildi (PR #18) · **Kalan:** 1-2 gün (tek kullanımlık kayıt anahtarı; Docker köprü adresi ve DERP STUN portu 14 Ara'da giderildi), macOS için bir Mac gerekiyor

| Görev | Açıklama | Teslimat | Durum |
|-------|----------|----------|-------|
| **1.1** | **Agent daemon** (Rust) - system service / launchd / Windows service | Background süreç, auto-start, log rotation | ✅ Windows servisi + ilk çalıştırma sihirbazı (C#); Linux/macOS yok |
| **1.2** | **Network stack**: Virtual TUN adapter (Windows: Wintun, Linux: `tun`, macOS: `NetworkExtension`) | `mesh0` interface, IPv6 ULA (fd7a:...), route management | ✅ Windows Wintun (winipcfg ile adres, /32 eş rotaları, güvenlik duvarı kuralı, sabit adaptör GUID'i) ve Linux tun (iproute2); C# ajan meshd.exe'yi başlatıp token veriyor. macOS utun kodu denenmedi |
| **1.3** | **P2P bağlantı yöneticisi**: ICE/STUN, NAT traversal, DERP fallback | Direct → Relay → Failed state machine | ✅ meshd magicbind: STUN, imzalı disco ping + CallMeMaybe ile NAT delme, DERP yedeği, WireGuard bekçisi; DERP sunucusu gerçek röle. Saha testinde (ev ağı ↔ telefon hotspot'u) NAT delindi; Tailscale IPv6 aralığı aday dışı bırakıldı, ağ arayüzü değişince çalışan yol artık sıfırlanmıyor |
| **1.4** | **Key rotation & session management** | Periodic rekey, seamless handover | ✅ WireGuard oturum yenileme (2 dk) wireguard-go'dan; yol değişiminde oturum kopmuyor. Düğüm anahtarları 90 günde sona erer, meshd süresi dolmadan kendisi döndürür; control plane anahtar ve adresleri yeniden başlatmada korur |
| **1.5** | **ACL/Tailnet policy engine** | Tag-based ACL, subnet routers, exit nodes | 🟡 Etiket/düğüm/CIDR kurallı ACL control plane'de derlenir, meshd alıcı tarafta durum takipli paket filtresiyle uygular; etiketleri yalnız yönetici atar. Kurallar yalnız panelde onaylanmış düğümlere uygulanır, boş ACL hiçbir şeye izin vermez. Subnet router ve exit node yok |
| **1.6** | **Health metrics & telemetry** (OpenTelemetry) | Latency, bandwidth, packet loss, connection type | ✅ meshd Prometheus `/metrics` (eş başına yol doğrudan/DERP, gecikme, bayt, el sıkışma; DERP ve control bağlantısı, filtre sayaçları) ve `meshctl status`; control plane OpenTelemetry + `/metrics`. meshd yol raporunu control plane'e gönderir, panelin "Mesh Ağı" sayfası her bilgisayar çiftinin yolunu (doğrudan/DERP), gecikmeyi ve son el sıkışmayı gösterir. Paket kaybı ölçülmüyor |
| **1.7** | **Multi-platform build & packaging** | `.msi`, `.deb`, `.rpm`, `.pkg`, `.tar.gz` | 🟡 Windows: tek dosya ajan zip'i, meshd + wintun gömülü (`paketle.ps1`, CI artifact). Linux/macOS: `.tar.gz` + systemd servisi + `kur.sh` (CI'da servis olarak kurulup deneniyor). msi/deb/rpm/pkg ve imzalama yok |

**Kritik Başarı Kriterleri:** (12 Aralık saha testi, iki Windows PC)
- ⬜ 3 platformda (Win/Linux/macOS) agent çalışıyor
- 🟡 P2P bağlantı: aynı LAN, aynı NAT (hairpin) ve farklı NAT (ev ↔ hotspot) denemelerinin hepsinde doğrudan yol kuruldu; tek deneme, oran ölçülmedi
- ✅ DERP fallback < 2 sn geçiş (gerçek ağda 1,4-1,6 sn; geri dönüş 1,0 sn)
- ⬜ Reconnection < 500ms after network change (sahada ev Wi-Fi'ından hotspot'a geçişte ~6 sn; 26 Ara düzeltmesiyle laboratuvarda 1 sn'nin altında, sahada yeniden ölçülmedi)

#### Saha testi sonuçları (12 Aralık 2026)

Paketli Windows ajanı (master `8b06582`, meshd gömülü) iki gerçek PC'de, canlı kurulumdan ayrı
bir test control plane'ine ve DERP'e bağlandı. Ölçüm: mesh adresine 200 ms'de bir ping (800 ms
zaman aşımı); karşı PC'de meshd'nin UDP'si güvenlik duvarıyla kapatılıp açıldı. Betikler ve
yöntem: [apps/meshd/scripts/saha/BENIOKU.md](apps/meshd/scripts/saha/BENIOKU.md).

| Düzen | Doğal yol | LAN adresleri kapalı | UDP kapalı → DERP | UDP açıldı → doğrudan |
|-------|-----------|----------------------|-------------------|-----------------------|
| Aynı ev LAN'ı | doğrudan, yerel IPv6, ~5,6 ms, %0 kayıp | dış IPv4 üzerinden (hairpin) 1,4 sn'de, ~8 ms | 1,4 sn'de geçti, en uzun kesinti ~1 sn | 1,0 sn |
| Ev LAN'ı ↔ telefon hotspot'u (farklı NAT) | doğrudan, iki dış IPv4 arası NAT delme, ~115 ms | — | 1,6 sn'de geçti | 1,0 sn |

- Hotspot düzeninde her fazda (DERP dahil) ~%24 düzenli ping kaybı ölçüldü, ama kayıp gerçek
  değildi (26 Ara'da ham veriden bulundu): Windows'un ping'i 1 sn'nin altındaki zaman aşımını
  500 ms'lik tiklerle sayıyor, yanıt süresi bir tike denk gelen ping erkenden "zaman aşımı"
  oluyor. 1011 ping'den yanıtı bir tikten sonraya kalan 218'inin hiçbiri başarılı değil, öteki
  793'ün 766'sı başarılı.
- Ev Wi-Fi'ından hotspot'a geçişte toplam kesinti ~6 sn (IP değişiminden 2,4 sn sonra ilk yanıt).
- Hız (bant genişliği) testi yapılmadı (araç 26 Ara'da eklendi: `meshctl hiz`). Simetrik NAT, iki ucu da operatör NAT'ı (CGNAT)
  arkasında olan düzen ve kurumsal güvenlik duvarı denenmedi.
- Testte bulunup düzeltilenler (PR #18): Tailscale'in IPv6 aralığı (`fd7a:115c:a1e0::/48`)
  aday adres olarak ilan ediliyor, mesh yolu Tailscale tüneline biniyordu; Teredo/vEthernet
  yüzünden sık gelen "ağ arayüzü değişti" olayı bütün yolları sıfırlıyor, 4 dakikada 9 yol
  değişimine yol açıyordu (artık çalışan doğrudan yol korunuyor).
- Testte bulunan Docker köprüsü adresi ve DERP STUN portu 14 Aralık'ta, pakette ffmpeg olmaması
  26 Aralık'ta giderildi.

---

### FAZ 2: Remote Desktop Core — 🟡 Windows'ta var, H.264 donanım ve VP8 çalışıyor

**İlk plan:** Hafta 6-10 · **Gerçekleşen:** 1-7 Aralık 2026 (yakalama, WebRTC, girdi, panel); 10 Aralık'ta kodlayıcı taslak sınıflarla değiştirildi, 12 Aralık'ta gerçek VP8 geri bağlandı (PR #12); 13-19 Aralık'ta 3 PC'de günlük kullanımda çıkan bağlantı ve takılma sorunları düzeltildi (PR #21, #26-#28, #32, #34, #35) · **Kalan:** ~1 hafta (Windows), Linux/macOS ajanları ayrıca 4-6 hafta

| Görev | Açıklama | Platform | Teslimat | Durum |
|-------|----------|----------|----------|-------|
| **2.1** | **Capture Pipeline Abstraction** (Rust trait) | All | `ScreenCapture` trait + platform impl | ✅ `IScreenCapture` / `ICapturer` (C#) |
| **2.2** | Windows: **WGC Capture** + Dirty region tracking | Windows | `capture-wgc` crate, cursor capture | ✅ `WgcCapturer` (SharpDX/D3D11) |
| **2.3** | Linux: **PipeWire ScreenCast** + DMA-BUF zero-copy | Linux | `capture-pipewire` crate, portal permission flow | ⬜ |
| **2.4** | macOS: **ScreenCaptureKit** + IOSurface zero-copy | macOS | `capture-sck` crate, permission helper app | 🧱 `apps/agent-macos` Swift iskeleti |
| **2.5** | **Encoder Pipeline**: VP9/AV1 (hw) + H.264 fallback | All | `video-encode` crate, adaptive bitrate (ABR) | 🟡 VP8 (libvpx) ve H.264 (MediaFoundation MFT, donanım önce; sahada 28-30 fps), VP8'e geri dönüşlü; `BitrateController` alıcının RTCP kayıp raporunu alıp kodlayıcıya bit hızı veriyor (PR #36, sahada denenmedi) |
| **2.6** | **WebRTC Integration**: `webrtc-rs` / `gstreamer-webrtc` | All | DataChannel (input, file, clipboard), MediaStream (video) | ✅ SIPSorcery + tarayıcı WebRTC; girdi, dosya, pano kanalları; KVM ajanlar arasında ayrı bağlantıda (ADR-021) |
| **2.7** | **Input Injection Abstraction** | All | `InputInject` trait + platform impl | ✅ `IInputInjection` |
| **2.8** | Windows: `SendInput` + Virtual Keyboard (Türkçe char support) | Windows | High-DPI aware, IME composition | ✅ `SendInput` + Unicode karakter girişi |
| **2.9** | Linux: `uinput` + `libei` (Wayland) | Linux | Relative/absolute motion, scroll, touch | ⬜ |
| **2.10** | macOS: `CGEventPost` + VirtualHID (karabiner-element style) | macOS | Secure input, permission persistence | 🧱 Swift iskeleti |
| **2.11** | **Web Client Panel** (React + TypeScript) | Web | WebRTC viewer, toolbar, connection management | ✅ Next.js panel: giriş, bilgisayar listesi, bağlantı penceresi |
| **2.12** | **Latency Optimization**: NACK/PLI, FEC, jitter buffer, congestion control | All | Sub-50ms LAN, <150ms WAN target | 🟡 Kayıp tabanlı ABR var; kaybolan görüntü paketi yeniden yollanır (NACK, PR #93); gecikme ölçümü ve FEC yok |

**Performans Hedefleri:** (henüz ölçülmedi; VP8 ile iki PC arasında ölçülecek)
| Metrik | LAN | WAN (Same Region) | WAN (Cross-Region) |
|--------|-----|-------------------|---------------------|
| **End-to-end latency** | < 30ms | < 80ms | < 180ms |
| **Frame rate** | 60 fps | 30-60 fps | 15-30 fps |
| **Bitrate (1080p)** | 15-30 Mbps | 5-15 Mbps | 2-8 Mbps |
| **CPU usage (host)** | < 5% | < 10% | < 15% |
| **GPU encode latency** | < 5ms | < 8ms | < 12ms |

**Kalan (Windows):** ~~VP8 (libvpx) yolunu geri bağlama~~ (12 Ara, PR #12), ~~yeniden bağlanma~~ (PR #21), ~~ABR bağlama~~ (PR #36, sahada izlenecek), ~~MediaFoundation H.264 donanım kodlayıcı~~ (PR #38, sahada doğrulandı), uçtan uca gecikme ölçümü ve ayar (2-3 gün).

---

### FAZ 3: KVM & Clipboard Sync — 🟡 Panonun geçişi gerçek PC denemesi bekliyor

**İlk plan:** Hafta 11-13 · **Gerçekleşen:** 10 Aralık 2026 (`a0a31f6`, `7324355`, `f806eb5`, `54f8dbc`), master'a 11 Aralık; fare geçişi 28 Aralık'ta yeniden yazıldı ([ADR-021](docs/adr/021-pcler-arasi-fare.md)) · **Kalan:** ~1 hafta

| Görev | Açıklama | Teslimat | Durum |
|-------|----------|----------|-------|
| **3.1** | **Synergy Protocol v2** implementation (Rust) | `synergy-proto` crate | ✅ `EventStream` ve `KvmLinks`: ajandan ajana, sunucudan geçmeden; sunucuda `internal/kvm` buluşturur |
| **3.2** | **Edge-based switching**: Ekran kenarına gelince geçiş | Configurable edges, corners, modifiers | ✅ `KvmController`: kenara 12 piksel daha itince geçer; köşelerden ve sürüklerken geçmez |
| **3.3** | **Relative mouse warp** (Seamless transition) | Smooth cursor handoff between screens | ✅ İmleç öbür ekranda aynı yükseklikten girer; fare ve klavye kendi bilgisayarında tutulur (`WindowsKvmComputer`) |
| **3.4** | **Unified Clipboard**: Text, RTF, HTML, Images, Files | Cross-platform format negotiation | ✅ Metin, HTML, RTF, PNG; panelle ve masadaki öbür bilgisayarlarla; ajandan kopyalanan dosyalar panelde liste olarak (Faz 4) |
| **3.5** | **Clipboard Loop Prevention**: Sequence numbers, origin tracking | No infinite copy-paste loops | ✅ Kaynak + sıra numarası + yankı bastırma |
| **3.6** | **Secret Detection**: Password manager "concealed" formats | 1Password, Bitwarden, KeePass integration | ✅ Windows "gizli içerik" işaretleri; varsayılan olarak gönderilmez |
| **3.7** | **Panel KVM Dashboard**: Visual layout editor, grid setup | Drag-drop monitor arrangement | ✅ "Çoklu Ekran" sayfası; düzen sunucuda durur, sayfa açık kalmasa da çalışır |
| **3.8** | **Hotkey Global Toggle**: Enable/disable KVM mode | `Ctrl+Alt+Shift+M` default | ✅ `Ctrl+Alt+Shift+M` durdurur, yeniden basınca açar |

**Kalan:** panonun öbür bilgisayara geçişinin gerçek PC'lerde denenmesi, kopyalanan dosyaların geçmesi, ajan servis (session 0) olarak çalışırken pano erişimi için kullanıcı oturumu yardımcısı, panelden ajana dosya panosu. macOS/Linux, o platformların ajanlarına bağlı.

---

### FAZ 4: Dosya Transferi — ✅ Çekirdek tamam

**İlk plan:** Hafta 14-16 · **Gerçekleşen:** 10-11 Aralık 2026 (`30c28da`, `b63019d`, BLAKE3 `bd99f58`) · **Kalan:** ~1 hafta

| Görev | Açıklama | Teslimat | Durum |
|-------|----------|----------|-------|
| **4.1** | **File Transfer Protocol** over WebRTC DataChannel (reliable) | Chunked, resumable, checksummed | ✅ Protokol v2 ("file" kanalı, 0x40-0x4B), kaldığı yerden devam, 1 MB pencere |
| **4.2** | **Panel UI**: File browser (remote), drag-drop zone | Virtual list, thumbnail preview | ✅ Uzak dosya gezgini + sürükle-bırak (küçük resim önizleme yok) |
| **4.3** | **Windows Shell Extension**: "Send to [Computer]" context menu | `IContextMenu` COM, elevated copy | ✅ Explorer "Gönder" menüsü + sağ tık (`send-to`, `shell-install`); gerçek makinede denenmedi |
| **4.4** | **Linux/macOS**: Finder/Nautilus integration (DBus/Extension) | Right-click "Send via Mesh" | ⬜ Linux/macOS ajanlarına bağlı |
| **4.5** | **Progress & Speed**: Real-time throughput, ETA, pause/resume | Server-mediated for NAT traversal | ✅ İlerleme, hız, kalan süre, duraklat/devam et, iptal; gelen dosyada Kabul/Reddet |
| **4.6** | **Large File Support**: >4GB, sparse files, symlinks | Chunked streaming, range requests | 🟡 64 bit boyut ve konum (>4 GB) var; sparse dosya ve symlink yok |
| **4.7** | **Security**: Encrypted at rest (age/rage), integrity (BLAKE3) | E2E encrypted, server cannot read | 🟡 BLAKE3 bütünlük doğrulaması var; aktarım WebRTC DTLS ile şifreli, dinlenme halinde şifreleme yok |

**Kalan:** sparse/symlink (1-2 gün), age ile dinlenme halinde şifreleme (2-3 gün).

---

### FAZ 5: Gelişmiş Özellikler — 🟡 Kısmi

**İlk plan:** Hafta 17-22 · **Gerçekleşen:** 11 Aralık 2026, ajan tarafında kod (`e71ebee`) · **Kalan:** 4-6 hafta

| Özellik | Açıklama | Öncelik | Durum |
|---------|----------|---------|-------|
| **5.1 Session Recording** | MP4/WebM kayıt, timestamped events, replay | Yüksek | ✅ Panelden başlat/durdur, sürerken kırmızı işaret, **Kayıtlar** sayfasında izleme, indirme, silme; gönderilen akış MP4/WebM'e yazılır ([ADR-009](docs/adr/009-oturum-kaydi.md)). Ses ve olay (tuş/fare) kaydı yok; gerçek PC'de denenmedi |
| **5.2 Wake-on-LAN** | Magic packet via local peers, subnet router | Yüksek | ✅ Çevrimdışı kartta "Uyandır": control plane aynı ağdaki açık ajana magic packet gönderttirir (gerçek uyuyan PC'de denenmedi). Aynı ağda açık ajan yoksa uyandırılamaz; subnet router 5.6'ya bağlı |
| **5.3 Multi-Monitor** | Per-monitor stream, unified layout, per-monitor quality | Yüksek | ✅ Panelde ve telefonda ekran seçimi, tek akış seçilen ekrana geçer, fare onu izler (PR 65; gerçek iki ekranlı PC'de denenmedi). Aynı anda birden çok ekran ve ekran başına kalite yok |
| **5.4 Audio Forwarding** | Opus low-latency, virtual audio device (VB-Cable/PipeWire) | Orta | 🟡 WASAPI loopback → Opus (Concentus 2.x) → WebRTC ses izi, panelde oynatma (13 Ara); gerçek PC'de Tailscale üzerinden doğrulandı (19 Ara); sanal ses aygıtı yok |
| **5.5 Remote Print** | Virtual printer → local PDF/print | Orta | 🧱 Yazıcı servisi var, hiçbir yerden çağrılmıyor; XPS → PDF dönüşümü yok |
| **5.6 VPN Subnet Router** | LAN access via any node (Tailscale subnet router) | Yüksek | ⬜ Faz 1'e bağlı |
| **5.7 Exit Node** | Route all traffic via selected node | Orta | ⬜ Faz 1'e bağlı |
| **5.8 SSH/K8s Integration** | `meshctl ssh`, `meshctl kubectl` via tailnet | Orta | ⬜ |
| **5.9 Device Posture** | OS version, disk encryption, firewall status | Düşük | 🧱 Yalnızca modeller |
| **5.10 Audit Log** | Tamper-proof (sigstore), SIEM export | Düşük | 🧱 Yalnızca modeller |

**Kalan:** ekran seçimini iki ekranlı PC'de deneme, uyandırmayı ve oturum kaydını gerçek PC'de deneme, uzak yazıcı (~1 hafta), posture + audit log (~1 hafta); subnet router ve exit node Faz 1 bittikten sonra (2+ hafta).

---

### FAZ 6: Otomatik Güncelleme & Dağıtım — 🟡 Kısmi

**İlk plan:** Hafta 23-25 · **Gerçekleşen:** 26 Aralık 2026 (panelden güncelleme, [ADR-008](docs/adr/008-ajan-kendini-gunceller.md)) · **Kalan:** ~1 hafta

| Görev | Açıklama | Teslimat | Durum |
|-------|----------|----------|-------|
| **6.1** | **Code Signing Infrastructure**: cosign/sigstore, hardware token (YubiKey) | Root CA, intermediate, timestamping | ⬜ |
| **6.2** | **Delta Updates**: `bsdiff` / `zstd` differential packages | 90%+ size reduction | ⬜ |
| **6.3** | **Update Channel**: Stable / Beta / Alpha / Canary | Gradual rollout %5 → %25 → %100 | ⬜ Tek kanal: master'ın her başarılı CI koşusu bir release |
| **6.4** | **Rollback Engine**: Automatic on crash/health check failure | < 30s rollback | 🟡 Güncellemeden sonra sağlık denetimi; yeni ajan 5 dakikada bağlanamazsa ya da 60 sn dayanmazsa eskisine dönülür (sahada denenmedi) |
| **6.5** | **Staged Rollout**: Per-tag, per-OS, per-region | Policy-driven | ⬜ |
| **6.6** | **Agent Self-Update**: Background download, verify, apply, restart | Zero-downtime for idle sessions | 🟡 Panelden tetiklenir: release, master CI koşusuna karşı doğrulanır (imza anahtarı yok), kurulum ~30 sn keser; kendiliğinden güncelleme yok, sahada denenmedi |

---

### FAZ 7: Mobil & Web — ⬜ Başlanmadı

**İlk plan:** Hafta 26-30 · **Gerçekleşen:** — · **Kalan:** 6+ hafta (platform başına)

| Platform | Yaklaşım | Notlar |
|----------|----------|--------|
| **iOS/iPadOS** | Swift + NetworkExtension + ScreenCaptureKit (iOS 17+) | App Store guidelines: "Remote Desktop" category |
| **Android** | Kotlin + MediaProjection + VirtualDisplay API | Foreground service, notification |
| **Web (PWA)** | WebRTC + WebCodecs + WebGPU (encode/decode) | Service worker offline, installable. 22 Ara 2026: panel telefon tarayıcısında kullanılabiliyor (dokunma hareketleri, ekran klavyesi, ana ekrana ekleme); çevrim dışı çalışma yok. 28 Ara 2026: kapalıyken bildirim eklendi, gerçek telefonda denenmedi |
| **Vision Pro** | visionOS + Persona + Virtual Display | Future exploration |

---

## 🏗️ Teknik Borçlanma & Riskler

| Risk | Etki | Olasılık | Mitigasyon |
|------|------|----------|------------|
| **Windows WGC permission UAC** | Yüksek | Orta | Signed driver, documented flow, fallback to DXGI |
| **macOS ScreenCaptureKit TCC** | Yüksek | Yüksek | Helper app, MDM profile for enterprise |
| **Wayland Portal Permissions** | Orta | Yüksek | xdg-desktop-portal-gtk/kde, remember choice |
| **WebRTC CPU encode fallback** | Orta | Orta | libvpx/rav1e software, quality scaling |
| **DERP Relay Costs** | Yüksek | Orta | Self-hosted DERP, peer-to-peer first, bandwidth limits |
| **Code Signing Certificate Cost** | Orta | Düşük | $99/yıl Apple, $200-400/yıl EV (Windows), sigstore free |
| **NAT Traversal Edge Cases** | Yüksek | Orta | Extensive test matrix, Tailscale DERP compat |
| **Mobile Background Limits** | Yüksek | Yüksek | Push notifications, VoIP push, background modes |
| **Taslak kodun "bitmiş" sanılması** | Yüksek | Yüksek | Bu belgedeki durum sütunu; taslak sınıflar log'da "stub" yazıyor, testler gerçek davranışı doğrulamalı |

---

## 📦 Monorepo Yapısı

Şu an depoda olanlar ✅, planlanıp henüz olmayanlar ⬜ ile işaretli:

```
uzak-ekran/
├── apps/
│   ├── agent-windows/         ✅ C# .NET 8 Windows ajanı (asıl ajan)
│   │   ├── src/               Capture, Encode, Input, Network, Synergy, FileTransfer,
│   │   │                      Mesh (meshd.exe'yi başlatır), Recording,
│   │   │                      WakeOnLan, Print, Updater, Core, Agent (exe)
│   │   ├── tests/             Encode, FileTransfer, Input, Mesh, Synergy testleri
│   │   └── taslak/            Kenara alınmış taslak kod (derlenmez)
│   ├── agent-macos/           🧱 Swift iskeleti
│   ├── control-plane/         ✅ Go REST + gRPC + Socket.IO sinyal sunucusu + mesh API
│   ├── derp/                  ✅ Go DERP röle + STUN
│   ├── meshd/                 ✅ Go mesh VPN servisi (wireguard-go) + `meshctl` + saha testi betikleri
│   ├── panel/                 ✅ Next.js 14 + React 18 + Zustand + Tailwind
│   ├── deploy/, deploy-single/  Dağıtım örnek ayarları
│   ├── mobile-ios/            ⬜
│   └── mobile-android/        ⬜
├── packages/
│   └── (wireguard, capture, encode, crypto, ...)  ⬜ planlanan paylaşımlı paketler
├── infra/
│   ├── docker/                ✅ docker-compose + Prometheus/Grafana/Loki ayarları
│   ├── k8s/                   ⬜
│   └── terraform/             ⬜
├── docs/                      ✅ Mesh VPN güvenlik/platform notları, ADR 003 ve 004
└── .github/workflows/         ✅ CI (ajan, panel, Go, Docker) + ağ simülasyonu
```

---

## 🛠️ Teknoloji Stack Özeti

| Katman | Plan | Gerçekleşen | Gerekçe |
|--------|------|-------------|---------|
| **Agent Core** | Rust | **C# / .NET 8** (Windows), Swift iskeleti (macOS) | Windows API'lerine (WGC, MediaFoundation, SendInput) doğrudan erişim |
| **Control Plane** | Go | **Go** (Gin, gRPC, Socket.IO) | gRPC first-class, concurrency, Tailscale ekosistemi uyumu |
| **DERP Relay** | Go | **Go** | Tailscale DERP kod tabanı uyumlu |
| **Panel/Web** | TypeScript + React + Next.js | **Next.js 14 + React 18 + Zustand + Tailwind** | Type safety, SSR, PWA, WebRTC API erişimi |
| **CLI** | Go | 🟡 **Go** `meshctl` (`status`, `ping`, `metrics`; login/yönetim yok) | Control plane ile paylaşılan proto, single binary |
| **Mobile** | Swift / Kotlin | ⬜ Yok | Native platform APIs (NetworkExtension, MediaProjection) |
| **Build** | Turborepo + Nix | **npm workspaces + Turborepo**, `dotnet`, `go` | Hermetic builds, remote caching, cross-compilation |
| **CI/CD** | GitHub Actions + cosign/sigstore | **GitHub Actions** (imzalama yok) | Keyless signing, SLSA provenance |
| **Observability** | OpenTelemetry + Prometheus + Grafana | Control plane'de **OpenTelemetry + Prometheus**; compose'da Grafana/Loki | Vendor-neutral, rich ecosystem |
| **Testing** | cargo nextest / go test / playwright / detox | **xUnit**, **Jest**, `node --test`, `go test` | Fast, parallel, flaky detection |

---

## 📊 Başarı Metrikleri (KPIs)

| Metrik | MVP (Faz 1-2) | v1.0 (Faz 5) | v2.0 (Faz 7) |
|--------|---------------|--------------|--------------|
| **Platform Support** | Win/Linux/macOS | + Web | + iOS/Android |
| **P2P Success Rate** | > 90% | > 95% | > 98% |
| **Median Latency (LAN)** | < 50ms | < 30ms | < 20ms |
| **Median Latency (WAN)** | < 200ms | < 120ms | < 80ms |
| **Concurrent Sessions** | 10 | 1000 | 10000 |
| **Update Rollout Time** | Manual | < 1 hour | < 15 min |
| **Crash-free Sessions** | > 99% | > 99.9% | > 99.99% |
| **Binary Size (agent)** | < 50 MB | < 30 MB | < 20 MB |
| **RAM Usage (idle)** | < 100 MB | < 50 MB | < 30 MB |

> Bu metrikler henüz düzenli ölçülmüyor. Mesh için ilk ölçüm 12 Aralık saha testinde: P2P iki
> düzende de kuruldu (tek deneme, oran yok), mesh ping gecikmesi LAN'da ~5,6 ms, farklı NAT
> arasında ~115 ms (uzak masaüstü gecikmesi değil). Not: Windows ajanı şu an self-contained tek dosya EXE
> olarak dağıtılıyor ve MVP'deki 50 MB hedefinin üstünde.

---

## 💰 Maliyet Tahmini (Self-Hosted)

| Bileşen | Aylık (Küçük Takım 10-50 cihaz) | Aylık (Orta 100-500 cihaz) |
|---------|----------------------------------|----------------------------|
| **Control Plane** | $5-10 (1 vCPU, 2GB RAM) | $20-50 (managed DB + HA) |
| **DERP Relays** | $0 (Tailscale public DERP) | $50-200 (kendi DERP: 5-10 region) |
| **Object Storage** | $1-5 (updates, recordings) | $20-100 |
| **CDN** | $0 (GitHub Releases) | $10-50 |
| **Code Signing** | $0 (sigstore) / $300/yıl (EV) | $300-500/yıl |
| **TOTAL** | **~$6-15/ay** | **~$100-400/ay** |

---

## 🔗 Referans Implementasyonlar & Kütüphaneler

| Alan | Kütüphane/Proje | Lisans | Notlar |
|------|-----------------|--------|--------|
| **WireGuard Userspace** | `boringtun` (Cloudflare), `wireguard-go` (Tailscale) | BSD/MIT | Rust/Go seçeneği |
| **TUN Drivers** | `wintun` (Windows), `tun` (Linux), `NetworkExtension` (macOS) | GPL/MIT/Apache | Agent ile bundle |
| **Screen Capture** | `windows-graphics-capture` (Rust), `pipewire` (Rust), `ScreenCaptureKit` (Swift) | MIT/Apache | Platform native |
| **Video Encode** | `ffmpeg-next` / `rav1e` / `vpx` (Rust), `VideoToolbox` / `MediaFoundation` / `VA-API` | LGPL/MIT | HW encode critical |
| **WebRTC** | `webrtc-rs` (Rust), `gstreamer-webrtc` (Rust), `pion` (Go), **SIPSorcery** (C#, kullanılıyor) | MIT/BSD | DataChannel + MediaStream |
| **Input Injection** | `enigo` (Rust), `uinput` (Linux), `CGEvent` (macOS) | MIT/Apache | Cross-platform abstraction |
| **Synergy Protocol** | `synergy-core` (reference), `barrier` (fork) | GPLv2 | Clean-room impl needed |
| **Delta Updates** | `bsdiff` / `zstd` / `courgette` | BSD/Apache | Binary diffing |
| **Code Signing** | `cosign` / `sigstore` / `notation` | Apache | Keyless, transparency log |

---

## 📝 Bu belge nasıl güncel tutulur

1. Bir faz görevi master'a girince ilgili satırın **Durum** sütununu güncelleyin.
2. Faz bittiğinde başlıktaki durum işaretini ve **Gerçekleşen** tarihini yazın.
3. Kalan süre tahminlerini her faz bitişinde gözden geçirin.
4. README'deki "Geliştirme Aşamaları" listesini bu belgeyle aynı tutun.

---

*İlk taslak: Claude (Anthropic) — 2025-11-25*
*Son güncelleme: 26 Aralık 2026 (H.264 saha sonucu, panelden güncelleme; CI test tablosu 19 Aralık'tan). Bu belge canlıdır; her aşamada güncellenecektir.*
