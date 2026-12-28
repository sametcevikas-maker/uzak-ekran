# ADR-018: Hesabı olmayan misafir toplantıya linkle girer, yöneten içeri alır

**Durum**: Taslak — 28 Aralık 2026
**Kod**: `apps/control-plane/internal/meetings/guests.go`, `internal/store/guests.go`, `apps/panel/src/app/misafir`, `src/components/meeting/GuestMeeting.tsx`, `GuestAccess.tsx`, `src/lib/guests.ts`

---

## Bağlam

Toplantıya katılmak için panelde hesap gerekiyordu ([ADR-010](010-toplanti.md)); "yalnız toplantı" hesabı da önceden açılıp şifresi gönderilen bir hesaptır. Müşteri ya da aday gibi bir kez gelecek kişi için fazla iştir. İstenen: programı kullanmayan biri bir linke basıp adını yazarak katılsın. Aynı sunucuda uzak bilgisayarlar, başka firmalar ve kayıtlar da olduğu için, linki bulan bir yabancının bunların hiçbirine yaklaşamaması gerekir.

## Kararlar

### Ayrı ve kapalı başlayan bir link

- Her toplantının misafir linki ayrıca açılır; açılmadıkça yoktur. Yalnız toplantıyı yöneten (açan kişi, firmasının yöneticisi) açar ve kapatır. Aramaların misafiri olmaz.
- Toplantının kodu (`abc-defg-hij`) misafire bir şey açmaz: o, hesabı olanlar içindir ve kısadır. Misafir linkindeki sır 24 rastgele bayttır.
- Adres `<panel>/misafir#<sır>`. `#`'ten sonrasını tarayıcı sunucuya yollamaz: sır erişim günlüklerine ve `Referer` başlığına düşmez. Panel onu istek gövdesinde gönderir.
- Kapatılan link bir daha çalışmaz, yeniden açınca başka bir sır üretilir. İçeridekiler kalır, kapıda bekleyenler gider.
- Süresi yoktur: tekrarlayan toplantının daveti her tarihte geçerli kalsın. Toplantı silinince ya da açan hesap silinince link bir şey açmaz.

### Kapıda bekleme

Varsayılan olarak yöneten her misafiri tek tek içeri alır. Gelen, odadaki yönetene hemen, panelin geri kalanında en geç bir liste yenilemesinde haber verilir. Yöneten bunu kapatırsa misafir, içeride **hesabı olan** biri varken doğrudan girer; boş odada misafirler buluşamaz. Bir misafir çıkarılınca bekleme kendiliğinden geri açılır: link hâlâ o kişinin elindedir.

Kapı hesabı olan yabancılar için de geçerlidir: bekleme açıkken ya da o toplantıdan bir misafir çıkarılmışken başka firmanın hesabı toplantı koduyla giremez, misafir linkini kullanır. Daha önce girmiş olan döner. Toplantının kodunu misafir ancak içeri alınınca öğrenir.

Bekleyenler yalnız bellekte durur; 90 saniye ses vermeyen unutulur. Control plane yeniden başlarsa sayfa kendiliğinden yeniden kapıyı çalar.

### Misafir hesap değildir

| | Misafir hesabı açmak | İmzalı JWT | Toplantıya özel izin (seçilen) |
|---|---|---|---|
| Var olan yollar misafiri | hesap sanır; her biri ayrı ayrı kapatılmalı | türüne bakıp reddetmeli, unutulan yol açık kalır | tanımaz |
| Geri almak | hesabı silmek | süresini beklemek ya da liste tutmak | kaydı silmek |
| Sonra kalan | kişi listesinde yabancılar | — | yazışmadaki adı |

İzin `guest_<kimlik>.<sır>` biçimindedir, sunucuda yalnız SHA-256 özeti durur. Onu yalnız `/api/v1/guests/…` altındaki yollar tanır; token doğrulayan hiçbir yol kabul etmez. Tek toplantı için ve 12 saat geçerlidir; toplantı bitince, en geç süresi dolunca adıyla birlikte silinir. Yeni eklenen bir yol misafire kendiliğinden açılamaz.

`guests.db` ayrı dosyadır: önceki sürüme dönülürse linkler çalışmaz, toplantılar etkilenmez.

### Odada ne yapabilir

| Yapar | Yapamaz |
|---|---|
| Görüntü, ses ve ekran gönderir, izler | Paylaşılan bilgisayarı kontrol etmek ya da istemek, kendi bilgisayarını paylaşmak |
| İçeri alındıktan sonra yazılanları okur, yazar (dakikada 30) | Önce yazılanları, kayıtları, e-postaları, kişi listesini görmek |
| El kaldırır | Tepki göndermek, toplantının kodunu kopyalamak |

- LiveKit izni `canPublishData: false`: kontrol isteği, fare ve klavye odanın veri kanalından gider ([ADR-010](010-toplanti.md)) ve misafirden gelen veriyi LiveKit kimseye iletmez. Paneldeki eksik düğme değil, bu kural korur. El kaldırma ve yazışma bu yüzden sunucudan geçer; tepkiler geçmediği için yoktur.
- Adının sonuna **(misafir)** yazısını sunucu koyar; görünmeyen yön ve biçim karakterleri atılır. Kendi yazdığı ad kimseyi hesabı olan biri gibi göstermez.
- Katılanların e-postaları LiveKit üst verisinden çıkarıldı: odadaki her tarayıcı onu alıyordu. Hesabı olanlar `GET /meetings/:id/emails` ile okur.
- Görüntü bağlantısı her kurulduğunda control plane iznin sürdüğüne yeniden bakar; çıkarılan misafir elindeki LiveKit token'ıyla dönemez.

### Kötüye kullanım

Aynı adres bir toplantının kapısını saatte 30 kez çalar; kapıda 20, içeride 100 misafir olabilir. Linki bilmeyen hiçbir istek toplantının var olup olmadığını öğrenemez. Sayfa arama motorlarına kapalıdır.

KVKK aydınlatma metni konduysa ([ADR-017](017-uyelik-ve-id-ile-izin.md)) misafir de adını yazdığı sayfada görür; taslağında misafirler için ayrı bir madde vardır.

## Sınırlar

- Misafirin kim olduğu doğrulanmaz; adını kendisi yazar.
- Misafir panel adresine ve LiveKit'in yayınladığı IP'ye ulaşabilmelidir. Bu tasarım bir ağı dışarıya açmaz.
- Hesabı olan herkes çıkınca içerideki misafirler konuşmayı sürdürebilir; toplantı bitirilince ya da 12 saatte sona erer.
- Hesapların odadaki kimliği e-postanın özetinden türer: birinin e-postasını tahmin eden misafir, o kişinin içeride olup olmadığını doğrulayabilir.
- Misafire hatırlatma ya da takvim dosyası gitmez; daveti yöneten kendisi gönderir.

## Doğrulama

Konteynerde gerçek LiveKit 1.14.1, control plane ve panelle, biri telefon boyutunda ayrı tarayıcı oturumlarında denendi: kapıda bekleme, içeri alma, geri çevirme, vazgeçme, karşılıklı görüntü ve ses, ekran paylaşımı, yazışma, el kaldırma, sayfa yenileme, control plane'in toplantı sırasında yeniden başlaması, çıkarma, beklemesiz giriş, linki kapatma, toplantıyı bitirme. Panel atlanıp LiveKit'e misafir izniyle doğrudan bağlanıldı: gönderilen veri kimseye ulaşmadı, ad değiştirilemedi. Misafir izni toplantı, bilgisayar, sohbet ve hesap yollarında reddedildi. Kamera ve mikrofon sahteydi; gerçek cihazda ve internet üzerinden denenmedi.
