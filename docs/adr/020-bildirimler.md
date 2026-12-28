# ADR-020: Kapalı panele arama ve mesaj Web Push ile, içeriği şifreli bildirilir

**Durum**: Taslak — 28 Aralık 2026
**Kod**: `apps/control-plane/internal/push`, `internal/chat/push.go`, `internal/store/push.go`, `apps/panel/public/sw.js`, `src/lib/push.ts`, `src/components/PushSettings.tsx`

---

## Bağlam

Panel açıkken aramayı ve mesajı kendisi haber verir ([ADR-011](011-sohbet.md)); Windows'ta program bunu pencere kapalıyken de yapar ([ADR-015](015-masaustu-penceresi.md)). Telefonda ise ekran kapanınca tarayıcı sayfayı uyutur ve bağlantısını keser: arama çalmaz. İstenen: telefon cepteyken de arama ve mesaj duyulsun. Uyuyan telefona ancak onu yapan firmanın hizmeti (Apple, Google) ulaşabilir; yani haber dışarıdan birinin elinden geçer.

## Kararlar

### Yol: Web Push

| | Web Push (seçilen) | Kendi telefon uygulamamız | E-posta ya da SMS |
|---|---|---|---|
| iPhone | iOS 16.4+, ana ekrana eklenen panelde | Apple geliştirici hesabı ve mağaza onayı ister | çalışır |
| Arama gibi çalar mı | Hayır, bildirim sesi çıkar | Evet (CallKit) | Hayır |
| Aracı ne görür | Hangi cihaza, ne zaman; içeriği görmez | içerik ayrıca şifrelenmeli | içeriğin tamamını |
| İş | sunucuda bir paket, panelde bir dosya | ayrı bir uygulama | posta hizmeti ayarı |

Kendi uygulamamız çıkarsa çalan arama orada yapılır; sunucunun kime ne zaman haber vereceğine dair kısmı aynı kalır.

### Aracı içeriği görmez, kilitli ekran da az gösterir

- Bildirim, tarayıcının ürettiği anahtarla sunucuda şifrelenir (RFC 8291) ve yalnız o tarayıcıda açılır. Boyutu 1024 baytın katına tamamlanır: kısa mesajla uzun mesaj ayırt edilmez. Bildirimin konusu (`Topic`) özet olarak gider.
- Aracı şunu öğrenir: bu sunucudan bu cihaza şu saatte bir şey gitti. Bunu önlemenin yolu yoktur.
- Şifre aracıya karşıdır; kilitli ekranı yanınızdaki de okur. Bu yüzden varsayılan olarak yalnız kimin yazdığı görünür ("Ayşe: Yeni mesaj"). Metin, cihaz başına ayrıca açılır.
- Cihazın adresini bilen ona istek yollayabilir. Adres günlüklere yazılmaz ve panele geri verilmez.

### Sunucu yalnız bilinen hizmetlere gönderir

Adresi tarayıcı bildirir, sunucu oraya istek atar. Uydurma bir adresle sunucuya iç ağda istek attırılmasın diye yalnız `fcm.googleapis.com`, `*.push.apple.com`, `*.push.services.mozilla.com` ve `*.notify.windows.com` kabul edilir; yönlendirme izlenmez. Hesap başına en çok 20 cihaz tutulur.

### Panel açıksa sessiz kalır

Aynı mesajı hem sayfa hem bildirim söylemesin diye sayfa sunucuya durumunu bildirir: görünüyor ya da arkadayken haber verebiliyor (`here`). Telefon habersiz uyuyabildiği için sunucu buna güvenmez, sayfaya sorar; yanıt gelmezse orada kimse yok sayar.

| | Ne zaman gider | Ne kadar geçerli |
|---|---|---|
| Mesaj | Açık panel yoksa hemen; varsa 5 saniyede okunmadıysa öbür cihazlara | 3 gün |
| Arama | Hemen; çalarken 15 saniyede bir yeniden. Uyuduğunu söylemeden uyuyan telefona ~3 saniyede | çaldığı sürece |
| Aramanın sonu | "Cevapsız arama" (sesli), "başka bir cihazda yanıtlandı / reddedildi" (sessiz) | 1 gün |

Arama tekrarlanır, çünkü bildirim bir kez ses çıkarır ve cepteki telefonda kaçabilir. Bir sohbetin ve bir aramanın yalnız son bildirimi durur; yenisi eskisinin yerine geçer.

### iPhone'a göre alınan önlemler

- Mesaj Safari'nin bildirimsel biçimindedir (`web_push: 8030`): sayfanın kodu (`sw.js`) çalışmasa da bildirimi Safari kendisi gösterir. Sessiz geçilen bildirimler aboneliği düşürttüğü için her gelen gösterilir.
- Safari bu biçimdeki mesajda önce `sw.js`'e sorar ve o bitene kadar bekler. Bitmezse bildirimi kendisi de göstermez, yaklaşık iki saniye sonra atar. Bu sırada `setAppBadge` hiç yanıt vermiyor, `showNotification` da `navigate` istiyor (WebKit 2.52.6 kaynağı: `WorkerNavigator.cpp`, `ServiceWorkerRegistration.cpp`). İlk sürüm `setAppBadge`'i beklediği için iPhone'da hiçbir bildirim görünmedi. Bu yüzden `sw.js` simgedeki sayıyı beklemez, öbür yanıtlara en çok 0,3 saniye verir.
- iOS aynı etiketli eski bildirimi kaldırmıyor (bugs.webkit.org 258922); `sw.js` onu önce kendisi kapatır.
- Bildirime dokunmanın sayfaya ulaşmadığı durumlar bildirilmiş. Çalan arama, panel nasıl açılırsa açılsın ekrana gelir; dokunuş yalnız sohbeti seçer.
- "Deneme gönder" bildirimin cihaza ulaşıp ulaşmadığını da yazar (`sw.js` geldiğini not eder). Ulaşmış ama görünmemişse neden cihazın ayarlarındadır.
- Abonelik haftalar içinde düşebiliyor. Panel her bağlandığında kendini yeniden bildirir.

### Ne zaman biter

Cihazda kapatınca, oturumu kapatınca, hesap silinince, şifre değişince ve aracı "bu cihaz yok" deyince. Şifre değişince hâlâ girişli olan panel, bağlanınca kendini yeniden ekler. Aynı tarayıcıda başka biri giriş yaparsa öncekinin bildirimleri oraya gelmez.

### Ayar istemez, ayrı dosyada durur

`UZEK_PUBLIC_PANEL_URL` ve veritabanı varsa açıktır; tarayıcılar https dışında bildirim vermez. Sunucunun anahtarı ilk açılışta üretilir ve cihazlarla birlikte `push.db`'de durur. Önceki sürüm dosyayı görmez. Dosya kaybolursa cihazlar panel açılınca yeni anahtarla yeniden kaydolur.

`sw.js` sayfanın yüklenmesine karışmaz (`fetch` dinlemez): eski bir panel önbellekte takılı kalamaz.

## Sınırlar

- iPhone telefon gibi çalmaz: bildirim sesi çıkar, 15 saniyede bir yinelenir. Bildirimin üstünde yanıtla/reddet düğmesi yoktur. Bu, kendi uygulamamızı ister.
- Bildirim telefona internetten gelir, panel ise adresine ulaşılabiliyorsa açılır: panel yalnız Tailscale ağındaysa dokununca Tailscale açık olmalıdır.
- Panel 7 gün hiç açılmazsa oturum düşer: bildirim gelmeye devam eder, dokununca giriş istenir.
- iPhone'da bildirime dokununca adresi Safari kendisi açar; panel açıksa da yeniden yüklenebilir. O sırada telefondaki panelden yapılan görüşme kopabilir. Öbür tarayıcılarda açık panel yeniden yüklenmeden sohbete geçer.
- Başka cihazda okunan, düzeltilen ya da silinen mesajın bildirimi telefonda panel açılana kadar durur.
- Çalarken control plane yeniden başlarsa o aramanın tekrarı ve "cevapsız" bildirimi gitmez.
- Toplantı saati, misafirin kapıda beklemesi ve ID ile bağlanma isteği bildirilmez.
- Sunucunun yukarıdaki hizmetlere 443'ten çıkabilmesi gerekir.

## Doğrulama

- Şifreleme RFC 8291'in örneğiyle bayt bayt aynı.
- Gerçek control plane, LiveKit ve panelle konteynerde, iPhone gibi davranan Chromium'da uçtan uca: panel açık, arkada, kapalı ve habersiz uyumuşken mesaj ve arama; tekrar, cevapsız arama, bilgisayarda yanıtlama, dokununca sohbetin sayfa yeniden yüklenmeden açılması, hizmetin hata vermesi, control plane'in yeniden başlaması, oturum kapatma. Apple'ın hizmetinin yerine imzayı denetleyip mesajı ayrı bir kodla çözen bir taklidi kullanıldı; bildirim sunucudan 25-40 ms'de çıktı.
- Gerçek iPhone'da ilk sürüm denendi: Apple mesajları kabul etti, telefon göstermedi (nedeni yukarıda). Chromium `setAppBadge`'e yanıt verdiği için denemelerde görünmemişti; `serviceWorker.test.ts` artık Safari'nin bu davranışını taklit ediyor ve eski `sw.js` ile düşüyor.
- **Düzeltilmiş sürüm gerçek iPhone'da henüz denenmedi**, Google'ın hizmetiyle de denenmedi.
