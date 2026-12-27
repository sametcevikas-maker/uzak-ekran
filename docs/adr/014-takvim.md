# ADR-014: Takvim ve tekrarlayan toplantılar control plane'de, telefon takvimine iCalendar ile

**Durum**: Taslak — 27 Aralık 2026
**Kod**: `apps/control-plane/internal/calendar`, `internal/store/calendar.go`, `internal/meetings/calendar.go`, `apps/panel/src/lib/calendar.ts`, `src/components/meeting/CalendarView.tsx`, `PlanForm.tsx`, `CalendarFeed.tsx`

---

## Bağlam

[ADR-010](010-toplanti.md)'daki planlama tek bir saatti. İstenen: haftalık görünüm, tekrarlayan toplantılar, sonradan değiştirme ve toplantıların telefonun kendi takviminde görünmesi.

## Kararlar

### Tekrarlayan toplantı tek toplantıdır

Her hafta için ayrı toplantı açılmaz: link, yazışma ve çağrılanlar bütün tarihler için aynıdır. Kural saklanır, tarihler istenince hesaplanır.

```
başlangıç · süre · saat dilimi · her N gün/hafta/ay · günler · son gün · iptal edilen tarihler
```

- Saat, seçildiği yerin saatinde sabittir (`Europe/Istanbul` gibi): yaz saati değişince toplantı kaymaz. Dilim verisi ikiliye gömülüdür.
- Ayın 29-31'indeki toplantı kısa aylarda son güne gelir.
- Bir tarihi iptal etmek öbürlerini etkilemez, geri alınabilir.
- Tekrarlayan toplantıyı **herkes için bitirmek** yalnız o günü bitirir. Çıkarılan kişi, sonraki tarihten 15 dakika önce yeniden girebilir.
- Hesabı yalnız control plane yapar; panel ona sorar. Panel, liste ve telefon takvimi aynı tarihleri gösterir.

### Telefon takvimine iki yol

| | Takvime ekle | Takvim adresi |
|---|---|---|
| Ne | Bir toplantının `.ics` dosyası | Kişinin bütün toplantıları; takvim uygulaması arada bir okur |
| Değişiklik | Geçmez, yeniden eklenir | Kendiliğinden geçer |
| Nasıl açılır | 6 saat geçerli imzalı adres | Rastgele 24 baytlık gizli adres |

Takvim uygulamaları giriş yapamadığı için adresin kendisi anahtardır. Bilen kişi toplantıların adını, saatini ve linkini görür; toplantıya girmek yine hesap ister. Adres yenilenir ya da kapatılır, hesap silinince ölür. Günlüklere yazılmaz.

Google ya da Microsoft hesabına bağlanmak seçilmedi: her ikisi de uygulama kaydı, herkese açık adres ve hesap izni ister; iCalendar ise iPhone, Google, Outlook ve Thunderbird'ün hepsinde açılır.

### Ayrı veritabanı dosyası

Kurallar ve takvim adresleri `calendar.db`'dedir, `meetings.db`'nin şeması değişmez. Önceki sürüme dönülürse toplantılar ilk tarihleriyle görünür; kural, yeni sürüme geçince yerindedir.

## Sınırlar

- Takvim adresini telefon kendisi okur: sunucuya ulaşamadığı sürece (VPN kapalı) eski hali görünür. Google Takvim adresi kendi sunucularından okuduğu için yalnız sunucu internete açıksa çalışır; "Takvime ekle" her durumda çalışır.
- Ne sıklıkta okunacağına telefon karar verir; dosya bir saat önerir.
- Tek bir tarihin saati değiştirilemez; iptal edilip ayrıca planlanır.
- Kabul/ret yanıtı, e-postayla davet ve kişisel takvimdeki meşgul saatleri görme yoktur.
- Panel kapalıyken uyarı gelmez; telefon takvimine eklenen toplantı 10 dakika önce telefonun kendi uyarısını verir.

## Doğrulama

300 rastgele kural, üretilen iCalendar dosyası bağımsız bir kitaplıkla (`recurring_ical_events`) okunarak karşılaştırıldı: 299'u aynı. Kalan biri, saatlerin geri alındığı gece iki kez yaşanan saate denk gelen toplantıdır; kitaplık öbür saati seçer. Panel, konteynerde gerçek control plane ile masaüstü ve telefon boyutunda denendi. Gerçek iPhone'da abonelik ve `.ics` açma denenmedi.
