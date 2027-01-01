# ADR-010: Toplantılar LiveKit üzerinden, izin control plane'den

**Durum**: Taslak — 26 Aralık 2026
**Kod**: `apps/control-plane/internal/meetings`, `internal/store/meetings.go`, `apps/panel/src/components/meeting`, `src/hooks/useMeeting*.ts`, `src/lib/meetings.ts`, `src/lib/controlPlane.ts`

---

## Bağlam

İstenen: panelde görüntülü ve sesli toplantı, ekran paylaşımı ve yazışma; kullanıcı bilgisayarlarını yönettiği programdan çıkmadan toplantı yapabilsin, telefondan da katılabilsin.

Panelin bugünkü WebRTC bağlantısı bir ajan ile bir tarayıcı arasındadır. Toplantıda herkes herkesi görür.

## Kararlar

### Görüntü ve sesi LiveKit dağıtır

| | LiveKit (seçilen) | Tarayıcılar arasında doğrudan (mesh) | Kendi SFU'muz (Pion) | Jitsi |
|---|---|---|---|---|
| Kişi başına gönderim | 1 | Kişi sayısı − 1: ev bağlantısında 4-5 kişide tıkanır | 1 | 1 |
| Zayıf bağlantıya küçük görüntü | Var (simulcast, dynacast) | Yok | Yazmak gerekir | Var |
| Kurulum | Tek Go ikilisi, veritabanı yok | Gerekmez | Gerekmez | 4 servis (Java, XMPP) |
| Arayüz | Bizim; panelin içinde | Bizim | Bizim | Kendi arayüzü, iframe |
| Lisans | Apache-2.0 | — | MIT | Apache-2.0 |

Ajan görüntüsü buna taşınmadı: orada tek izleyici ve en düşük gecikme hedefleniyor, araya sunucu girmesi kazanç getirmez.

LiveKit'in Go SDK'sı eklenmedi. Gereken üç şey (HS256 ile imzalı izin, yedi RoomService çağrısı, sinyalin aktarılması) ~200 satır; SDK protobuf ve Pion'u da getiriyordu.

### Kimin girebileceğine control plane karar verir

```
tarayıcı ──POST /meetings/:id/join──► control plane        (hesap, toplantı, çıkarılmış mı)
         ◄──── 10 dk geçerli izin ───
tarayıcı ──WS /livekit/rtc──► control plane ──► LiveKit :7880   (sinyal; izin yeniden denetlenir)
tarayıcı ◄══ UDP 7882 / TCP 7881 ══► LiveKit                    (görüntü ve ses, DTLS-SRTP)
```

- LiveKit'in 7880 portu yönetim komutlarını da alır, bu yüzden **yayınlanmaz**. Control plane yalnız sinyalin dört yolunu geçirir ve her bağlantıda izni, toplantının sürüp sürmediğini ve hesabın hâlâ var olduğunu denetler.
- Toplantı kodu (`abc-defg-hij`) rastgeledir ve hesabı olan herkesi içeri alır; yöneten dışarıdan gelenleri kapıda karşılıyorsa başka firmanın hesabı da kapıdan geçer ([ADR-018](018-misafir-linki.md)). Davet, toplantıyı kişinin listesine ekler; kilit değildir.
- Toplantıyı açan ve yönetici hesabı yönetir: susturur, çıkarır, bitirir, siler. Çıkarılan kişi toplantı bitene kadar giremez (bellekte tutulur; control plane yeniden başlarsa unutulur) ve o andan sonra yazılanları okuyamaz.
- Tarayıcı kendi adını, e-postasını ve yönetici olup olmadığını değiştiremez; bunlar izindedir. El kaldırma da bu yüzden sunucudan geçer.

### Yazışma sunucudan geçer

Mesaj control plane'e gönderilir, saklanır, sonra LiveKit ile odaya yayılır. Odadaki herkes veri gönderebildiği için panel yalnız **göndereni olmayan** (sunucudan gelen) mesajı gösterir; başkasının adına yazılamaz. Sonradan giren öncekileri okur, toplantı bitince de okunur. Tepkiler (👍) saklanmaz, doğrudan gider.

### Toplantıda bilgisayar paylaşma ve kontrol verme

```
uzak bilgisayar ◄══ oturum (ajan ↔ tarayıcı) ══► paylaşanın paneli ══ekran izi "computer:<ad>"══► LiveKit ══► herkes
       ▲                                              │  yalnız izin verilen kişinin fare ve klavyesi
       └──────────────────────────────────────────────┴◄── veri kanalı "computer-input" ◄── o kişi
```

- Bilgisayarla tek oturum paylaşanınkidir. Kontrol eden kişi bilgisayara bağlanmaz, adresini ve iznini görmez; "yalnız toplantı" hesabı da kontrol isteyebilir.
- Aynı anda bir kişi kontrol eder. İzni paylaşan verir ve istediği an geri alır; kontrol geçince basılı kalan tuşlar bırakılır.
- Komutu kimin gönderdiğini LiveKit söyler, mesajın içindekine bakılmaz. Paylaşan panel izinli kişi dışındakini atar.
- Konum, görüntünün oranı olarak gider: LiveKit zayıf bağlantıya küçük görüntü yollayabilir.
- Görüntü paylaşanın tarayıcısından geçer: paylaşan ayrılırsa ya da sekmeyi kapatırsa biter. Bilgisayarın görüntüsünü doğrudan LiveKit'e göndermek ajana ikinci bir bağlantı ve kodlama getirirdi.

### "Yalnız toplantı" hesabı

O güne kadar her panel hesabı bütün bilgisayarlara bağlanabiliyordu. Toplantıya çağrılan kişiye bunu vermemek için `meeting` rolü eklendi: token'ının türü (`KindMeeting`) ayrıdır, `RequireKind(KindUser)` isteyen her yol ve Socket.IO onu geri çevirir. Yeni bir yol eklenirse varsayılan olarak kapalıdır.

### Ayrı veritabanı dosyası

Toplantılar `uzek.db`'nin yanında `meetings.db`'de durur. Eski bir control plane, tanımadığı şema sürümünü açmaz (ADR-005); tablo `uzek.db`'ye eklenseydi önceki sürüme dönülemezdi. Aynı nedenle "yalnız toplantı" hesapları ayrı bir ayar satırındadır: eski sürüm onları görmez, tam yetkili üye sanmaz.

### Arka planı tarayıcı bulanıklaştırır

Toplantı ve aramada kişi kendi kamerasının arka planını bulanıklaştırabilir. Görüntü cihazdan bulanık çıkar; sunucu ve karşıdakiler net arka planı hiç almaz.

- LiveKit'in `@livekit/track-processors` paketi kullanılır: MediaPipe görüntüde kişiyi bulur (`selfie_segmenter` modeli, Apache-2.0), ekran kartı gerisini bulanıklaştırır. Yalnız açıldığında yüklenir.
- Model ve WebAssembly dosyalarını panel kendisi verir (`/mediapipe/…`, `scripts/mediapipe.mjs`); paketin varsayılanı olan jsDelivr ve Google adreslerine gidilmez.
- **Bulanıklaştırma istenmişse net görüntü gönderilmez.** Kamera, ilk bulanık kare çıktıktan sonra yayınlanır. Başlamazsa (dosyalar inmezse, ekran kartı olmazsa, 30 sn içinde kare çıkmazsa) kamera açılmaz ve kişiye söylenir. Kapalı kameraya sonradan açılırsa eski kamera değil yenisi yayınlanır. Toplantı sürerken açılırken o ana kadar giden net görüntü sürer.
- Safari'de (iPhone) görüntü akışı API'leri olmadığından paket `canvas.captureStream` yolunu kullanır. WebGL2'si olmayan eski tarayıcılarda (iOS 17 öncesi) düğme görünmez.
- Seçim cihazda saklanır. Bir kare 50 ms'den uzun sürüyorsa bir kez uyarı gösterilir.
- Hazır resimli arka plan yoktur.

### https gerekir

Tarayıcılar kamera, mikrofon ve ekran paylaşımını yalnız https'te (ve `localhost`'ta) açar. Http ile açılan panelde toplantıya izleyerek ve yazarak katılınır; panel nedenini söyler ve https adresine bağlantı verir (`UZEK_PUBLIC_PANEL_URL`).

Https sayfası, imaja derlenmiş `http://…:8080` adresine bağlanamaz. Panel https ile açıldığında control plane'i **kendi adresinde** arar; https'i veren sunucu dört yolu dağıtmalıdır: `/` → panel, `/socket.io`, `/api/v1` ve `/livekit` → control plane. Tek imaj iki adreste de çalışır.

## Sınırlar

- Uçtan uca şifreleme yoktur: görüntü ve ses tarayıcı ile LiveKit arasında şifrelidir, sunucu açıp dağıtır.
- Tek LiveKit sunucusu. Yayılan tek IP (`node_ip`) olduğundan katılanların hepsi o adrese ulaşabilmelidir.
- Arka plan bulanıklaştırma saç ve parmak kenarlarında kusurlu olabilir; gizlilik için tam güvence değildir. Hesapsız misafir [ADR-018](018-misafir-linki.md)'dedir.
- Kayıt [ADR-013](013-toplanti-kaydi.md)'te, tekrarlayan toplantılar ve takvim [ADR-014](014-takvim.md)'tedir.
- iPhone ve iPad'de tarayıcıdan ekran paylaşılamaz (izlenir).
- Bilgisayarın sesi, toplantının kendi sesini geri göndermemek için yalnız tarayıcı bunu ayırabiliyorsa paylaşılır (`restrictOwnAudio`); öbürlerinde sekme sesi paylaşılır.

## Doğrulama

Gerçek LiveKit 1.14.1, control plane ve panelle konteynerde, üç Chromium (biri telefon boyutunda, biri "yalnız toplantı" hesabıyla) ile denendi: karşılıklı görüntü ve ses, ekran paylaşımı, yazışma, el kaldırma, susturma, çıkarma, sayfa yenileme, http'den izleme, https yönlendirmesi. Control plane ve LiveKit toplantı sırasında yeniden başlatıldı; katılanlar kendiliğinden geri döndü. Kamera ve mikrofon sahteydi. Bilgisayar paylaşma gerçek `WebRtcClient` ile, sahte bir ekranla denendi; gerçek Windows bilgisayarla denenmedi.

Bulanıklaştırma (2 Ocak 2027) aynı düzenekte, bir kişi fotoğrafından yapılan sahte kamerayla denendi: karşı tarafa giden her karede arka planın bulanık, kişinin net olduğu; kamera kapatıp açma, sayfa yenileme, Safari'nin `canvas` yolu, dar telefon ekranı ve modelin yüklenememesi. Ekran kartı yazılımla taklit edildi (SwiftShader); **gerçek iPhone'da, gerçek kamerayla ve Windows penceresinde denenmedi.**
