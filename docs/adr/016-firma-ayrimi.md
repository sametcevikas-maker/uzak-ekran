# ADR-016: Firmalar birbirini görmez, hesap yalnız izin verilen bilgisayara bağlanır

**Durum**: Kabul edildi — 27 Aralık 2026
**Kod**: `apps/control-plane/internal/companies`, `internal/access`, `internal/auth/accounts.go`, `main.go` (sinyal), `UzakEkran.Agent.Network/SessionAccess.cs`, `apps/panel/src/components/AccountsSection.tsx`, `CompaniesSection.tsx`

---

## Bağlam

Panele eklenen her hesap bütün bilgisayarları görüyor, bağlanıyor, siliyor, yeni bilgisayar için anahtar üretiyordu. Tek kişilik kullanımda sorun değil; ikinci bir kişiye hesap açılınca ya da aynı sunucuyu iki firma kullanınca kabul edilemez.

## Kararlar

### Bir hesap ve bir bilgisayar tek bir firmaya aittir

| Rol | Kapsam | Bilgisayara bağlanır | Yönetir |
|---|---|---|---|
| Sunucu yöneticisi (`admin`) | Bütün firmalar | Hepsine | Firmalar, hesaplar, bilgisayarlar, erişim kuralları |
| Firma yöneticisi (`company_admin`) | Kendi firması | Firmanın hepsine | Kendi firmasının hesapları ve bilgisayarları |
| Kullanıcı (`member`) | Kendi firması | Yalnız izin verilenlere (ya da "hepsi") | Hiçbir şey |
| Yalnız toplantı (`meeting`) | Kendi firması | Hiçbirine | Hiçbir şey |

- `main` ("Ana firma") hep vardır. Var olan bilgisayar ve hesaplar oraya aittir ve bugünkü erişimini korur.
- Yeni kullanıcıya bilgisayar seçilmezse hiçbirini görmez.
- `admin` yalnız ana firmada verilir: sunucuyu işletenin rolüdür, müşterinin değil.
- Hesabı ve bilgisayarı başka firmaya yalnız sunucu yöneticisi taşır. Taşınan hesap eski firmasındaki bilgisayar izinlerini, taşınan bilgisayar ona verilmiş izinleri kaybeder. Sunucu yöneticisi olan hesap ana firmadan ancak başka bir yetkiyle çıkar. Taşınan hesabın eski sohbetleri kalır.
- Hesabın adını onu yöneten değiştirir. Yönetici kendi hesabının yalnız adını değiştirebilir.
- İçinde hesap ya da bilgisayar olan firma silinmez.

### Bilgisayarın firması kayıt anahtarından gelir

Tek kullanımlık anahtar ([ADR-006](006-tek-kullanimlik-kayit-anahtari.md)) bir firmaya aittir; onunla kaydolan bilgisayar ve telefon o firmaya girer. Firma bilgisayarın açık anahtarına yazılır, düğüm adına değil: silinip geri alınan bilgisayar aynı firmaya döner. Ortak anahtar (`UZEK_ENROLLMENT_KEY`) ana firmanındır, **müşteriye verilmez**.

### İzin her istekte sunucunun kaydından okunur

Token'da firma ya da izin taşınmaz: token 15 dakika yaşar, izin ise hemen kalkmalıdır. Bilgisayarın token'ı adına değil anahtarına bağlıdır; bilgisayar silinince, adını başkası alsa da, geçmez. Bu bağdan önce verilmiş token bir kez reddedilir, ajan kendiliğinden yeniden kaydolur.

- `/nodes/:id…` yolları: görünmeyen bilgisayar 404, görünen ama yönetilemeyen 403. Silmek, ajanı güncellemek, etiketlemek, mesh onayı ve oturum kaydını silmek yönetim işidir.
- **Sinyal**: kullanıcı yalnız izinli bilgisayara, bilgisayar yalnız ona izni olan kullanıcıya mesaj yollar. Göndereni sunucu yazar. Bilgisayardan bilgisayara sinyal kapalıdır: herhangi bir ajan token'ı başka bir bilgisayarın ekranını açabiliyordu (yalnız anahtarsız geliştirme kipinde açık).
- **Mesh**: kurallar ne derse desin, iki bilgisayar aynı firmadaysa birbirini görür.
- **Sohbet, toplantı daveti, kişi listesi**: aynı firma. Toplantıya kodla girmek herkese açık kalır (müşteriyle görüşme); yöneten dışarıdan gelenleri tek tek alıyorsa başka firmanın hesabı da kapıda bekler ([ADR-018](018-misafir-linki.md)). Orada başka firmadan gelen, kendi iş arkadaşları dışında kimsenin e-postasını görmez.
- **Uyandırma**: paketi yalnız aynı firmanın bilgisayarı yollar.
- **Özel mod**: ana firma dışındaki bilgisayarda yalnız sunucu yöneticisinin yazdığı adres kullanılır. Ajanın bildirdiği adrese gidilseydi bir müşteri ajanı sunucuyu kendi ağındaki başka adreslere bağlatabilirdi. Kendi üye olanların ([ADR-017](017-uyelik-ve-id-ile-izin.md)) bilgisayarına sunucu yöneticisi de adres yazamaz; onlarda özel mod yoktur.

### İzin kalkınca açık oturum da kapanır

Görüntü sunucudan geçmediği için sinyali kesmek yetmez. Biri bir bilgisayarı kaybedince (izin, hesap silme, taşıma, bilgisayarı silme) sunucu o bilgisayarın ajanına `allowed-users` yollar: bilgisayarı şimdi kullanabilecek hesaplar. Ajan listede olmayan kişinin oturumunu kapatır. Liste ajan bağlanınca da gider, çünkü izin ajan bağlı değilken kalkmış olabilir. Özel mod tünelleri ve kayıt bağlantıları sunucuda kapanır.

Liste yalnız kapatmak için kullanılır, ajan onu saklamaz: yeni oturuma sinyali geçirip geçirmemekle sunucu karar verir.

### Bilgisayarda hangi hesabın açık olduğu görünür, ama yetki vermez

Kartta bilgisayar adının altında, o bilgisayardaki Uzak Ekran penceresinde ([ADR-015](015-masaustu-penceresi.md)) giriş yapmış hesabın adı ve e-postası yazar.

```
ajan ──yerel boru: düğüm adı + saat, bilgisayarın anahtarıyla imzalı──► pencere ──► sayfa ──PUT /nodes/:id/account, kullanıcının token'ı──► sunucu
```

- Hesabı kullanıcının token'ı, bilgisayarı ajanın imzası kanıtlar. İmza 5 dakika geçerlidir ve kayıt imzasından ayrı bir ön ekle atılır (`uzak-ekran-window`), birbirinin yerine kullanılamaz.
- Başında oturduğu bilgisayara uzaktan bağlanma izni olmayan kişi de görünür; bu yüzden yol `use` grubunda değildir.
- Başka firmanın hesabı yalnız sunucu yöneticisine gösterilir.
- Çıkış yapılınca kalkar. Pencere 15 dakikada bir yineler: sunucuya o an ulaşılamamış ya da bilgisayarı başka biri kullanmış olabilir.
- Bilgi yalnız gösterilir. Erişim buna bağlanacaksa ayrıca karar verilmelidir: bilgisayarda program çalıştırabilen herkes imza alabilir.

### Saklama: önceki sürüme dönülünce erişim genişlemesin

Önceki control plane `panel_users` satırındaki herkesi her bilgisayara bağlar. Bu yüzden orada yalnız ana firmanın "bütün bilgisayarlar" hesapları durur. Kısıtlı hesaplar ve öbür firmalar ayrı satırdadır (`company_users`): eski sürüm onları tanımaz, giremezler. Firmalar ve eşlemeler `companies` satırındadır; veritabanı sürümü değişmedi. Geri dönülen sürüm bilgisayarları ayırmaz: başka firmanın bilgisayarları ana firmanın hesaplarına görünür.

## Sınırlar

- Aynı sunucuyu kullanan firmalar arasındaki ayrım yazılımdadır; sunucuyu işleten her şeyi görür.
- `allowed-users` iletisini eski ajanlar tanımaz: o ajan güncellenene kadar, izni kalkan kişinin açık oturumu kendisi kapatana kadar sürer (yenisini açamaz).
- Açık hesap yalnız Windows penceresinden bilinir; panel o bilgisayarda tarayıcıda açılırsa ya da ajan eskiyse kartta bir şey yazmaz. Pencere çıkış yapmadan kapatılırsa son hesap yazmaya devam eder.
- Süren bir sohbet ve toplantı, firma ayrımından önce başladıysa sürer.
- Kısıtlı kullanıcı için ayrıntılı yetki yoktur (yalnız izle, dosya yok gibi).
- Hangi hesabın ne zaman bağlandığı yalnız sunucu günlüğündedir; panelde denetim kaydı yoktur.
