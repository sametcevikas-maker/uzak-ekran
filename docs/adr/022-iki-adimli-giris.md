# ADR-022: İki adımlı giriş ve hesap başına şifre deneme sınırı

**Durum**: Kabul edildi — 31 Aralık 2026
**Kod**: `apps/control-plane/internal/auth` (`signin.go`, `twofactor.go`, `totp.go`), `apps/panel/src/lib/twoFactor.ts`, `TwoFactorSettings.tsx`, `SecondStep.tsx`
**Kullanımı**: [KULLANIM_KILAVUZU.md](../../KULLANIM_KILAVUZU.md#9a-iki-adımlı-giriş)

---

## Bağlam

Panel hesabına giren, o hesabın bilgisayarlarını uzaktan kullanır. [ADR-019](019-kiralik-sunucu.md) internete açılmadan önce iki eksik saymıştı:

- Şifreyi öğrenen ya da başka bir sızıntıda bulan herkes girebiliyordu.
- Deneme sınırı adres + e-posta başınaydı (15 dakikada 5). Çok adresi olan biri tek hesaba istediği kadar şifre deneyebiliyordu.

## Kararlar

### İkinci adım: doğrulama uygulaması (TOTP)

RFC 6238: SHA-1, 6 hane, 30 saniye. Google Authenticator, Microsoft Authenticator, iPhone'un Şifreler uygulaması ve benzerleri okur. Seçilmeyenler:

- **SMS**: her mesaj para, numara çalınabilir.
- **E-postayla kod**: posta ayarı ister, birçok kurulumda yok. Şifre de postayla yenilenebildiği için posta hesabı çalınınca iki adım bire iner.
- **Passkey (WebAuthn)**: oltalamaya karşı daha iyi, ama https ve sabit bir alan adı ister. Alan adı kesinleşince ikinci adıma eklenebilir; akış (`ticket`) buna uygun.

### Nasıl girilir

```
POST /auth/login {email, password}
   ├─ ikinci adım yok ─► 200, oturum
   └─ var ─────────────► 202 {two_factor, ticket}
                            POST /auth/login/code {ticket, code} ─► 200, oturum
```

- `ticket` 10 dakikalık imzalı bir token'dır, başka hiçbir yolda geçmez. Şifre değişirse geçersiz olur.
- Kod bir önceki ve bir sonraki 30 saniyede de geçer (telefonun saati kayabilir), ama bir kez kullanılır.
- Postayla yenilenen şifre ikinci adımı atlatmaz, kod yine sorulur.
- İsteğe bağlıdır, her hesap kendisi açar. Sunucu ayarındaki yönetici ve "yalnız toplantı" hesabı da açabilir.
- Açmak, kapatmak ve yeni kurtarma kodu almak şifreyi yeniden ister. Açık bırakılmış bir panel ikinci adımı kaldıramaz.
- Açınca var olan oturumlar kapanmaz. İçeride başkası olabilirse şifre de değiştirilmeli: o, bütün oturumları kapatır. Panel kurtarma kodlarını gösterirken bunu söyler. Sunucu ayarındaki yöneticinin oturumlarını ise ancak yeni bir `UZEK_JWT_SECRET` kapatır (herkesinkini).

### Telefon kaybolursa

1. Açarken 10 kurtarma kodu bir kez gösterilir. Her biri bir kez, uygulamanın kodu yerine geçer. Sunucu yalnız SHA-256 özetini saklar; kodlar 50 bit rastgele olduğu için yavaş özet gerekmez.
2. Kodlar da yoksa hesabı yöneten kişi **Ayarlar → Giriş hesapları**'ndan kapatır.
3. Sunucu ayarındaki yönetici hesabını yalnız sunucunun başındaki kişi kapatır:

```bash
sudo ./sunucu.sh iki-adimi-kapat [e-posta]      # kiralık sunucu

docker compose stop control-plane               # infra/docker
docker compose run --rm control-plane -config /app/config.yaml -two-factor-off siz@ornek.com
docker compose start control-plane
```

Control plane çalışırken yapılan değişikliği görmez ve üzerine yazar, bu yüzden önce durdurulur.

### Deneme sınırları

| Ne | Sınır |
|---|---|
| Bir adresten (ya da tanınan cihazdan) bir e-postaya yanlış şifre | 15 dakikada 5 |
| Bir e-postaya **tanınmayan bütün cihazlardan toplam** yanlış şifre | 24 saatte 20 |
| Tanınan her cihazdan yanlış şifre | 24 saatte 20, kendi sayacı; bir hesabın tanınan cihazlarının toplamı 60 |
| Bir adresten (ya da tanınan cihazdan) toplam giriş, doğrular dahil | 15 dakikada 60 |
| Bir hesapta yanlış kod, hangi cihazdan olursa olsun | 24 saatte 20, şifre değişince yeniden 20; toplamı 60 |
| "Şifremi unuttum" kodu | 8 hane; kod başına 5 deneme, bir e-postaya saatte 3 kod |

- **Yabancılar sahibini kilitleyemez.** Yalnız e-posta başına sınır konsaydı, e-postanızı bilen biri günde 20 yanlış denemeyle sizi dışarıda bırakırdı. Giriş yapmış cihaz bir çerezle tanınır (`uzek_device_<hesap>`, HttpOnly, SameSite=Strict, 1 yıl) ve kendi sayacı olur. Çerez hiçbir şeye izin vermez, şifre yine gerekir. Oturum yenilenirken de verilir: bu sürümden önce giriş yapmış cihazlar kendiliğinden tanınır.
- Çerez kopyalanabilir ama deneme hakkını çoğaltmaz: oturum yenileyen biri kendine istediği kadar "cihaz" yapabilir, bu yüzden toplamı da sınırlıdır. Eski şifreyle tanınmış cihazların hepsi tek cihaz sayılır.
- Şifre yenileme kodu 6 haneden 8'e çıktı. Kodu isteyen hesabın sahibi olmayabilir: 6 haneyle günde 360 tahmin yılda %12 tutardı, 8 haneyle %0,1.
- Deneme sayacı şifreye bakılmadan artar, doğruysa geri alınır: aynı anda gönderilen istekler sınırı aşamaz.
- Hesabı olmayan e-posta da aynı biçimde sayılır ve reddedilir. Sınır, hesabın var olup olmadığını söylemez.
- Günde 20 deneme bir yılda 7.300 şifre eder; bilinen şifre listelerinin ilk birkaç bini. En az 10 haneli, listede olmayan bir şifre bununla bulunmaz.
- Günlük 20 kod, bir milyon koddan üçünün geçtiği bir pencerede: şifreyi bilen birinin bir yılda şansı %2. İlk günün sonunda sahibine haber gider.
- Sınır dolunca ve ikinci adım açılıp kapanınca hesabın sahibine posta gider (`UZEK_SMTP_*` ayarlıysa; sınırlar için günde en çok bir).

### Nerede durur

`settings` tablosunun `two_factor` satırında, hesaplardan ayrı.

- Hesap satırlarına yazılsaydı önceki sürüm ilk kayıtta onu silerdi; sunucu ayarındaki yöneticinin ise satırı yok.
- Bu satır okunamazsa control plane **açılmaz**. Açılsaydı herkes yalnız şifreyle girerdi.
- Uygulamanın sırrı düz metin durur: kodu hesaplamak için sırrın kendisi gerekir. Şifrelemek yalnız anahtarı başka yerde duran bir kurulumda işe yarar; anahtar `.env`'de olur, yedekle birlikte taşınmaz ve geri yüklenen yedekte kimse giremezdi. Yedeği ele geçiren biri yine de şifreyi kırmak zorundadır.

### Önceki sürüme dönülürse

Eski control plane satırı yok sayar: herkes yalnız şifreyle girer, kimse kilitlenmez. Yeniden bu sürüme geçince ikinci adım geri gelir.

### Şifreyle giren betikler

`kur.cmd -Eposta` ve `sunucu.sh` ikinci adım açıksa kodu sorar. Kod sorulduğu için terminalden çalıştırılmaları gerekir.

## Gözden geçirme

31 Aralık'ta bağımsız bir gözden geçirme yapıldı: ikinci adımı atlatan yol bulunmadı (oturum yenileme, şifre sıfırlama ve değiştirme, üyelik, hesap silip ekleme, biletin başka yolda kullanılması, 200 eşzamanlı istekte aynı kod). Bulunan sınır eksikleri (çoğaltılan cihaz çerezi, şifre değiştirerek sıfırlanan kod sayacı) yukarıdaki toplamlarla kapatıldı.

## Panel imajı kilit dosyasıyla derlenir

ADR-019'daki öbür eksik: panel imajı bağımlılıkları kilitsiz kuruyordu, her derleme npm'deki en yeni sürümü alırdı. Kilit depo kökünde olduğu için derleme klasörü artık depo köküdür ve `npm ci` kullanılır:

```bash
docker build -t uzakekran-panel -f apps/panel/Dockerfile .
```

`docker compose build panel` değişmedi. İmaja girecek dosyaları `apps/panel/Dockerfile.dockerignore` seçer (BuildKit ister; Docker 23'ten beri varsayılan).

## Sınırlar

- TOTP oltalamayı durdurmaz: sahte bir panele şifreyi ve kodu yazan kişinin oturumu çalınabilir.
- Oturum çalan biri (cihaza giren, tarayıcı deposunu okuyan) ikinci adıma takılmaz.
- Bütün hesaplara zorunlu tutma seçeneği yok.
- Sınır dolmuşken sahibi yeni bir cihazdan 24 saate kadar giremez. Tanınan cihazından girer ya da posta ayarlıysa **Şifremi unuttum**'u kullanır. E-postayı bilen biri onu da saatlik sınırına kadar doldurabilir; tanınan cihazlar yine etkilenmez.
- `sunucu.sh` ve `kur.cmd` çerez tutmaz, hep yeni cihazdır. Sınır doluysa sunucuda `docker compose restart control-plane` sayaçları sıfırlar.
- Adres başına sınırlar, önünde Caddy olmayan kurulumda uydurma `X-Forwarded-For` başlığıyla aşılabilir: panel başlığı olduğu gibi iletiyor. Hesap başına sınırlar bundan etkilenmez. Kiralık sunucu paketinde Caddy başlığı kendisi yazar.
- Şifreyi bilen biri yanlış kodlarla sayacı doldurursa sahibi de o gün yeni oturum açamaz; şifresini değiştirince hemen girer.
- Sayaçlar bellektedir, control plane yeniden başlayınca sıfırlanır.
- Yan yana iki control plane'in sayaçları ayrı olur; bugün tek örnek çalışıyor ([ADR-005](005-control-plane-kalici-depolama.md)).
