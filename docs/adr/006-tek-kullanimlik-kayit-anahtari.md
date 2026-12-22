# ADR-006: Tek kullanımlık, süreli kayıt anahtarı ve silinen cihazın engellenmesi

**Durum**: Kabul edildi — 22 Aralık 2026 (ortak anahtar şimdilik açık kalıyor: kullanıcı kararı)
**Kod**: `apps/control-plane/internal/node` (`enroll.go`, `enrollkeys.go`), `apps/control-plane/internal/store`
**Dayandığı karar**: [ADR-005](005-control-plane-kalici-depolama.md) (düğüm kimliği ↔ açık anahtar bağı artık kalıcı)

---

## Bağlam

Bugün tek bir **ortak anahtar** var (`UZEK_ENROLLMENT_KEY`). Süresi yok, sınırsız kullanılır ve her ajanın `appsettings.json`'unda durur. Sonuçları:

- Tek bir bilgisayardan sızarsa herkes cihaz kaydedebilir; değiştirmek için bütün ajanlara dokunmak gerekir.
- Ajan her açılışta anahtarı yeniden gönderir ve sunucu yeniden denetler. Bu yüzden anahtar tek kullanımlık yapılamıyordu: ikinci açılışta ajan dışarıda kalırdı.
- Silinen bir ajan hâlâ anahtarı bildiği için ilk açılışta kendini yeniden kaydeder.

## Karar

### 1. Anahtar yalnız yeni cihaz içindir

Sunucunun tanıdığı bir cihaz (düğüm kimliği **ve** açık anahtarı kayıtlı) kaydını geçerli imzayla yenilerse kayıt anahtarına bakılmaz. İmza, anahtardan daha güçlü bir kanıttır: özel anahtar cihazdan hiç çıkmaz. Böylece ajanın ayarında kalan kullanılmış, süresi dolmuş ya da eski ortak anahtar zarar vermez.

İstisna: kayıt bilerek kapalıysa (`closed`: ortak anahtar yok, depolama yok) eskisi gibi herkes 503 alır.

### 2. Panelden üretilen tek kullanımlık anahtar

- Biçim `UZK-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX`: 125 bit rastgele, Crockford base32. Küçük harf, boşluk ve eksik tire kabul edilir; `O`/`0` ve `I`/`L`/`1` karışmaz. Bir ekrandan okunup öbürüne yazılabilir.
- **Her anahtar bir cihaz kaydeder ve süresi dolar** (varsayılan 24 saat; 5 dakika – 30 gün).
- Anahtar yalnız üretildiği anda gösterilir. Veritabanında SHA-256 özeti durur (rastgele 125 bit için yavaş özet gerekmez).
- Kullanılmadan önce panelden iptal edilebilir. Kim üretti, ne zaman, hangi cihaz kullandı kayıtlı kalır.
- İmzasız kayıtta kullanılamaz: imzasız bir cihaz sonraki açılışta kendini kanıtlayamaz.

Anahtarı "kullanıldı" yapmak ve cihazı yazmak **tek veritabanı işlemidir**. Aynı anahtarla iki cihaz aynı anda gelirse biri kazanır; yazma başarısız olursa anahtar harcanmaz. Cevap yolda kaybolursa ajan yeniden dener ve 1. kural sayesinde kabul edilir.

Tek kullanımlık anahtar `storage.path` ister. Depolama yoksa yeniden başlatma cihazı da anahtarın kullanıldığını da unuturdu; panel bu durumda anahtar üretmez.

### 3. Silinen cihaz engellenir

Panelden silmek, cihazın **açık anahtarını** engel listesine yazar ve sinyal bağlantısını hemen kapatır. O cihaz yeniden kaydolmak isterse 403 `node_blocked` alır. Geri almanın iki yolu var: panelde "engeli kaldır" ya da o cihazda yeni bir tek kullanımlık anahtar kullanmak. Engeli kaldırılan cihaz eski kimliği ve açık anahtarıyla yeniden kayıtlı sayılır: ajanın ayarında hangi anahtar kalmış olursa olsun imzasıyla döner. Etiketleri ve mesh onayı geri gelmez.

Engel düğüm kimliğine değil açık anahtara bağlıdır: Windows'u yeniden kurulan bir bilgisayar aynı adla, yeni anahtar çiftiyle kaydolabilir.

### 4. Ortak anahtar çalışmaya devam eder

`UZEK_ENROLLMENT_KEY` tanımlı kaldığı sürece yeni cihazlar onunla da kaydolur. Silinip depolama açık bırakılırsa kayıt yalnız tek kullanımlık anahtarla olur (`/healthz` → `"enrollment":"one_time"`), mesh açık kalır.

## `/api/v1/register` sırası

| Cihaz | Anahtar | Sonuç |
|-------|---------|-------|
| Kayıtlı, imza geçerli | ne olursa olsun | 200, anahtar harcanmaz |
| Engelli | geçerli tek kullanımlık | 200, engel kalkar |
| Engelli | başka her şey | 403 `node_blocked` |
| Yeni | ortak anahtar doğru | 200 |
| Yeni, imzalı | geçerli tek kullanımlık | 200, anahtar harcanır |
| Yeni | kullanılmış, süresi dolmuş, iptal edilmiş, yanlış, eksik | 401 `enrollment_key`, `reason` alanında nedeni |

`code` değeri değişmediği için **eski ajanlar da çalışır**; yeni ajan `reason` ile nedeni Türkçe yazar.

## Canlıdaki üç bilgisayarı kilitlemeyen geçiş

1. Veritabanı yedeği alınır (şema 1 → 2; eski control plane yeni şemalı dosyayı açmaz).
2. Yeni control plane ve panel kurulur. `.env` değişmez. Üç ajan zaten kayıtlı ve imzalıdır; **hiçbirine dokunulmaz**.
3. İsteğe bağlı, sonra: üç cihaz da panelde görünüyorken `UZEK_ENROLLMENT_KEY` `.env`'den silinir. Kayıtlı ajanlar çalışmaya devam eder, yeni cihaz yalnız tek kullanımlık anahtarla girer.

Geri alma: eski imaj + 1. adımdaki yedek.

## Sınırlar

- **Ortak anahtar durduğu sürece engel, kötü niyetli birini durdurmaz**: ortak anahtarı bilen biri yeni bir anahtar çifti üretip yeni cihaz gibi kaydolabilir. Engel tam etkisini 3. adımdan sonra gösterir. Mesh onayı (yeni düğüm panelde onaylanana kadar kimseye erişemez) her durumda geçerlidir.
- 3. adımdan sonra veritabanı kaybolursa ajanlar kendiliğinden dönemez; her birine yeni anahtar gerekir. Yedek bu yüzden önemli ([KALICI_DEPOLAMA.md](../KALICI_DEPOLAMA.md)).
- İmza 5 dakika geçerlidir ve sunucu tekrarını ayırt etmez. Düz HTTP'yi dinleyebilen biri zaten cevaptaki token'ı da görür; çözümü TLS'tir, bu ADR'nin konusu değildir.
- Silinen cihazla o an açık olan doğrudan (P2P) görüntü oturumu, kapatılana kadar sürer.

## Elenen seçenekler

- **Ortak anahtarı hemen kaldırmak**: daha sıkı, ama veritabanı kaybolduğunda üç ajan da elle kurtarılır. Kullanıcı şimdilik açık bırakmayı seçti; sonradan `.env`'den tek satır silinerek kapatılır.
- **Çok kullanımlık, süreli anahtar**: üç bilgisayarlık kurulumda gereği yok; tablo sonradan bir sayaç sütunuyla genişler.
- **İmzalı anahtar (JWT)**: "kullanıldı" bilgisi yine veritabanı ister, üstelik elle yazılamayacak kadar uzun.
