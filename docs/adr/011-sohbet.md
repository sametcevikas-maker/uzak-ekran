# ADR-011: Kalıcı sohbet control plane'de, aramalar toplantının üzerinden

**Durum**: Taslak — 26 Aralık 2026
**Kod**: `apps/control-plane/internal/chat`, `internal/store/chat.go`, `apps/panel/src/components/chat`, `src/store/chat.ts`, `src/hooks/useChatConnection.ts`, `src/lib/chat.ts`, `src/lib/calls.ts`

---

## Bağlam

İstenen: panel hesapları birbirini listede görsün, birebir ve grup hâlinde yazışsın, dosya göndersin, karşı tarafı çaldırarak arasın. [ADR-010](010-toplanti.md)'daki yazışma bir toplantıya bağlıdır ve onunla biter.

## Kararlar

### Hazır bir sohbet sunucusu değil, control plane'in bir parçası

| | Control plane'de (seçilen) | Matrix (Synapse) | Mattermost / Rocket.Chat |
|---|---|---|---|
| Hesaplar | Panelin hesapları | Eşitlemek gerekir | Eşitlemek gerekir |
| Ek servis | Yok | Sunucu + PostgreSQL | Sunucu + veritabanı |
| Arayüz | Panelin içinde | İstemci kitaplığıyla yazılır | Kendi arayüzü, iframe |
| Arama, uçtan uca şifreleme, sunucular arası sohbet | Yok | Var | Kısmen |

Bir sunucudaki az sayıda hesap için gereken (kişiler, sohbetler, mesajlar, dosyalar) birkaç tablo. Sunucular arası sohbet istenirse Matrix yeniden düşünülür.

### Değişiklikler ayrı bir WebSocket'ten gelir

```
tarayıcı ──HTTP /api/v1/chat…──► control plane ──► chat.db, chat-files/
         ◄─WS /api/v1/chat/live── (değişen sohbet, kişiye göre)
```

- Panelin Socket.IO bağlantısı bilgisayarların sinyali içindir ve "yalnız toplantı" hesabını almaz. O kapıyı aralamak yerine ayrı bir bağlantı açıldı. `/api/v1` altında olduğu için https'i dağıtan sunucuda yeni bir yol gerekmez.
- Token adrese yazılmaz (adresler günlüklere düşer); ilk mesajla gider.
- Sunucu "şu değişti" demez, sohbetin o kişinin göreceği son hâlini yollar. Panel bağlanınca her şeyi bir kez okur, sonrasını dinler; arada gelenleri sıraya koyar. Hesap eklenince, silinince ya da yetkisi değişince firmasındaki panellere kişi listesi yeniden gider.
- İki taraf da 25 saniyede bir ses duyar. WebSocket geçmeyen bir ağda panel her deneme aralığında (en çok 15 sn) listeyi yeniden okur.

### Kim neyi görür

- Bir sohbeti yalnız içindekiler görür; başkasına, yöneticiye de "yok" denir.
- Gruba sonradan eklenen, eklendiği andan sonrasını görür. Çıkan ya da çıkarılan hiçbir şey göremez.
- "Yalnız toplantı" hesabı kişi listesini göremez, sohbet ve grup açamaz; kendisine açılan sohbette yazar, dosya gönderir, arar.
- Mesajı yalnız yazan düzeltir ve siler. Silinen mesajın metni ve dosyaları sunucudan da silinir, yerinde "Mesaj silindi" kalır.
- Hesabı silinenin yazdıkları durur; onunla olan sohbette artık yazılamaz.

### Dosyalar sunucuda, veritabanının yanında

Alıcı o anda çevrim dışı olabilir; bilgisayarlar arasındaki aktarım (Faz 4) ise iki ucun da açık olmasını ister. Dosyalar `chat-files/` klasöründe rastgele adla durur. Sınırlar: dosya başına 1 GB, toplam 20 GB (`UZEK_CHAT_MAX_FILE_MB`, `UZEK_CHAT_MAX_TOTAL_MB`). Gönderilmeyen dosya bir gün sonra silinir.

- Yükleme ve indirme panelin ara sunucusundan değil doğrudan control plane'den geçer: ara sunucu 30 saniye duran aktarımı bırakır.
- `<img>` ve indirme başlık gönderemez; dosya, 6 saat geçerli imzalı bir adresle açılır.
- Dosyalar panelin kendi adresinden sunulduğu için tarayıcıda yalnız resim, video ve ses açılır; HTML, SVG ve PDF dâhil gerisi indirilir. Yanıt `nosniff` ve `sandbox` taşır.

### Arama, listede görünmeyen bir toplantıdır

Arama LiveKit odası, izin ve oda ekranı için ADR-010'un tamamını kullanır. Eklenen: çaldırma, yanıtlama, reddetme ve sohbette kalan arama satırı.

- Aramaya yalnız sohbetin içindekiler girer; kodu bilmek yetmez.
- 45 saniye çalar. Yanıtlanmazsa ya da arayan vazgeçerse karşı tarafta "Cevapsız arama" okunmamış sayılır.
- İki kişilik arama biri kapatınca, grup araması herkes ayrılınca biter. Tarayıcı habersiz kapanırsa sunucu LiveKit'e sorar ve 20 saniye sonra bitirir.
- İki kişi aynı anda birbirini ararsa tek arama olur.
- Süren aramalar control plane yeniden başlayınca veritabanından geri alınır.

### Ayrı veritabanı dosyası

`chat.db`, `meetings.db` ile aynı nedenle ayrıdır: önceki sürüme dönülebilsin. Eski sürüm dosyayı görmez.

## Sınırlar

- Panel kapalıyken arama çalmaz, bildirim gelmez. Panel arka plandayken bilgisayarda tarayıcı bildirimi çıkar; telefonda ekran kapanınca tarayıcı bağlantıyı keser. Bunun için Web Push ya da masaüstü uygulaması gerekir.
- Uçtan uca şifreleme yoktur; mesajlar ve dosyalar sunucuda okunabilir durur.
- Mesajlarda arama, "yazıyor…" bilgisi, yanıtlama ve tepki yoktur.
- Mesajlar kendiliğinden silinmez.
- Tek control plane: kimin çevrim içi olduğu bellektedir.

## Doğrulama

Gerçek LiveKit, control plane ve panelle konteynerde üç Chromium ile denendi (iki masaüstü, biri telefon boyutunda "yalnız toplantı" hesabı): yazışma, okundu bilgisi, resim ve 30 MB dosya (bayt bayt aynı), düzeltme, silme, grup, sesli arama, reddetme, vazgeçme, üç kişilik görüntülü grup araması, arama köşedeyken yazışma, http adresi, control plane'in yeniden başlaması. Kamera ve mikrofon sahteydi. Gerçek telefonda, Safari'de ve gerçek ağda denenmedi.
