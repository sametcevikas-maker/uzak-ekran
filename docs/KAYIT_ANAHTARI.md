# Ajan kaydı ve kayıt anahtarı

Her ajan (Windows ajanı ya da tek başına çalışan `meshd`) control plane'e
`POST /api/v1/register` ile kaydolur ve karşılığında düğüm token'ı alır. Kayıt ajanın P-256
makine anahtarıyla imzalanır. Sunucu kaydı şu durumlarda kabul eder:

- **Bilgisayar zaten kayıtlıysa:** kimliği ve açık anahtarı eşleşir, imzası doğruysa kayıt
  anahtarı gerekmez.
- **Yeni bilgisayar, tek kullanımlık anahtarla:** panelde üretilen `UZK-...` anahtarı bir
  bilgisayarı kaydeder, sonra geçersiz olur.
- **Yeni bilgisayar, ortak anahtarla:** ajanın gönderdiği anahtar control plane'deki
  `UZEK_ENROLLMENT_KEY` ile aynıdır. Süresi dolmaz ve her bilgisayarda aynıdır. Onunla kaydolan
  bilgisayar ana firmanındır: ortak anahtarı başka bir firmaya vermeyin
  ([ADR-016](adr/016-firma-ayrimi.md)).

Panelden silinen bilgisayar **engellenir** ve ortak anahtarla da dönemez. Tasarım:
[ADR-006](adr/006-tek-kullanimlik-kayit-anahtari.md).

## Tek kullanımlık anahtarla bilgisayar eklemek

1. Panelde **Cihaz Kaydı** sayfasında **Yeni anahtar**'a basın (ana sayfadaki "Yeni bilgisayar
   ekle" de aynı pencereyi açar). İsterseniz hangi bilgisayar için olduğunu yazın, süreyi seçin
   (1 saat, 24 saat, 7 gün). Birden çok firma varsa bilgisayarın hangi firmaya gireceğini seçin.
2. Anahtar yalnız o an görünür; sunucu yalnız SHA-256 özetini saklar. Penceredeki hazır komutu
   yeni bilgisayarda çalıştırın:
   ```powershell
   .\kur.cmd -ControlPlaneUrl http://SUNUCU:8080 -KayitAnahtari UZK-...
   ```
   Linux'ta anahtarı `/etc/uzakmesh/meshd.json` içinde `enrollment_key`'e yazın.
3. Bilgisayar kaydolunca anahtar "Kullanıldı" olur ve listede hangi bilgisayarın kullandığı
   görünür. Ajanın ayarında kalması zararsızdır: bir daha kimseyi kaydetmez.

Bilgisayarın başındaysanız anahtar üretmeniz gerekmez: `.\kur.cmd -ControlPlaneUrl http://SUNUCU:8080 -Eposta
siz@ornek.com` panel şifrenizi sorar ve anahtarı kendisi alır ([ADR-017](adr/017-uyelik-ve-id-ile-izin.md)). Hesap
bilgisayar ekleyebilmelidir (firma ya da sunucu yöneticisi).

Kullanılmamış anahtarı aynı sayfada **İptal et** ile geçersiz kılabilirsiniz. Elle yazarken
büyük/küçük harf, tire ve boşluk fark etmez.

Tek kullanımlık anahtar kalıcı depolama ister (`storage.path`,
[KALICI_DEPOLAMA.md](KALICI_DEPOLAMA.md)); Docker kurulumunda açıktır.

API (firma ya da sunucu yöneticisinin token'ıyla):

| İstek | İş |
|-------|----|
| `POST /api/v1/enrollment-keys` `{"label":"...","expires_in":86400,"company":"..."}` | Anahtar üretir (saniye; 5 dakika - 30 gün, varsayılan 24 saat; firma verilmezse üretenin firması). Anahtar yalnız bu cevapta döner |
| `GET /api/v1/enrollment-keys` | Anahtarları durumlarıyla listeler; kullanılmış ve geçersizler 90 gün kalır |
| `DELETE /api/v1/enrollment-keys/:id` | Kullanılmamış anahtarı iptal eder |
| `DELETE /api/v1/nodes/:id` | Bilgisayarı siler ve engeller |
| `GET /api/v1/blocked-nodes`, `DELETE /api/v1/blocked-nodes/:id` | Engellileri listeler, engeli kaldırır |

## Bilgisayarı silmek ve geri almak

**Cihaz Kaydı** sayfasında **Sil** bilgisayarın kaydını siler, sunucuyla bağlantısını kapatır ve
makine anahtarını engeller: ajan çalışmaya devam etse de 403 `node_blocked` alır. O an
açık olan görüntü oturumunu ajan kapatır (27 Aralık 2026'dan eski ajanda kapatılana kadar sürer).

Geri almak için aynı sayfada **Engeli kaldır**'a basın ya da bilgisayara yeni bir tek kullanımlık
anahtar girin. Engeli kalkan ajan anahtar istemeden, imzasıyla döner (etiketleri ve mesh onayını
yeniden verin). Bu birkaç dakika sürebilir; bu sürümden önceki Windows ajanı 403'te
durduğu için elle yeniden başlatılmalıdır.

Engel makine anahtarına bağlıdır. Ortak anahtarı bilen biri yeni bir makine anahtarı üretip başka
bir kimlikle kaydolabilir; bunu önlemek için ortak anahtarı kapatın (aşağıda).

## Kayıt modları

Control plane açılışta kayıt modunu loga yazar ve `/healthz` cevabındaki
`enrollment` alanında gösterir:

| Mod | Ne zaman | Yeni bilgisayar |
|-----|----------|-----------------|
| `key` | `UZEK_ENROLLMENT_KEY` (ya da `auth.enrollment_key`) dolu | Ortak anahtarla ya da (kalıcı depolama varsa) tek kullanımlık anahtarla kaydolur |
| `one_time` | Ortak anahtar boş, kalıcı depolama açık | Yalnız tek kullanımlık anahtarla kaydolur |
| `closed` | Ortak anahtar boş, kalıcı depolama yok (**config'siz varsayılan**) | Hiçbir ajan kaydolamaz: 503 `enrollment_closed`. Logda `Node registration is CLOSED` hatası |
| `open` | Ortak anahtar boş ve `UZEK_ALLOW_OPEN_ENROLLMENT=true` (ya da `auth.allow_open_enrollment: true`) | Anahtarsız kayıt kabul edilir. **Yalnızca geliştirme için**: sunucuya ulaşan herkes düğüm kaydedebilir |

Ortak anahtar tanımlıysa `allow_open_enrollment` yok sayılır. Mesh VPN `key` ve `one_time`
modlarında çalışır; `open` modda kapalıdır (`mesh_disabled`; mesh için ayrı bayrak:
`mesh.allow_open_enrollment`).

## Ortak anahtar: sunucu ayarı

Ortak anahtar isteğe bağlıdır. En az 16 karakter olmalı, başında/sonunda boşluk olmamalı;
değilse control plane açılmaz (`Invalid enrollment key`). Üretmek için:

```bash
openssl rand -hex 24
```

```powershell
# openssl yoksa (PowerShell)
-join ((1..24) | ForEach-Object { '{0:x2}' -f (Get-Random -Maximum 256) })
```

Docker ile: `infra/docker/.env` içinde `UZEK_ENROLLMENT_KEY=<anahtar>`, sonra
`docker compose up -d control-plane`. Anahtarı depoya (config.yaml dahil) yazmayın; `.env`
git'e girmez.

## Ajan ayarı

Tek kullanımlık ya da ortak anahtar ajanın ayarına aynı yoldan girer:

- **Windows ajanı, yeni kurulum:** ilk çalıştırma sihirbazı anahtarı sorar (boş geçilemez,
  3 deneme), sonra sunucuya bir kayıt dener; anahtar reddedilirse yeniden sorar. Ortamda
  `UZEK_ENROLLMENT_KEY` varsa sormadan onu kullanır.
- **Windows ajanı, var olan kurulum:**
  ```powershell
  .\UzakEkran.Agent.exe register --enrollment-key <anahtar> --save
  ```
  Anahtarı sunucuda dener, kabul edilirse `appsettings.json`'a `Agent:EnrollmentKey` olarak
  yazar (diğer ayarlar korunur). Ajan çalışırken de çalışır; ajan anahtarı açılışta okuduğu
  için sonra yeniden başlatılmalıdır. Elle düzenlemek de olur: `appsettings.json` içinde
  `"Agent"` bölümündeki `EnrollmentKey` (sihirbazın yazdığı dosyada `enrollmentKey`)
  alanı. Aynı alanı iki farklı yazımla eklemeyin: ajan açılmaz.
- **Ortam değişkeni:** `UZEK_ENROLLMENT_KEY`, `Agent:EnrollmentKey` boşsa onun yerine geçer.
- **meshd (Linux/macOS):** `/etc/uzakmesh/meshd.json` içinde `enrollment_key` (ya da
  `UZEK_ENROLLMENT_KEY`).

## Hata mesajları

| Sunucu cevabı | Ajanın durumu | Ajanın yazdığı | Ajan ne yapar | Çözüm |
|---------------|---------------|----------------|---------------|-------|
| 401 `enrollment_key`, ajanda anahtar yok | `EnrollmentKeyMissing` | "Kayıt anahtarı girilmemiş..." | Durur | Panelden anahtar alıp ajana girin (`register ... --save`) |
| 401 `enrollment_key`, ajanda anahtar var | `EnrollmentKeyRejected` | Neden (`reason`): anahtar yanlış (`unknown`), kullanılmış (`used`), süresi dolmuş (`expired`) ya da iptal edilmiş (`revoked`) | Durur | Panelden yeni anahtar alın |
| 403 `node_blocked` | `NodeBlocked` | "Bu bilgisayar panelden silinmiş..." | 5 sn'den 2 dk'ya artan aralıkla yeniden dener | Panelde engeli kaldırın ya da yeni bir tek kullanımlık anahtar girin |
| 503 `enrollment_closed` | `EnrollmentClosed` | "Sunucu yeni cihaz kaydı almıyor..." | 5 sn'den 2 dk'ya artan aralıkla yeniden dener | Sunucuda `storage.path` ya da `UZEK_ENROLLMENT_KEY` tanımlayın |

meshd aynı durumlarda hatanın sonuna ne yapılacağını ekler (`set enrollment_key in
meshd.json...`, `administrator must set UZEK_ENROLLMENT_KEY`) ve yeniden dener. Bu sürümden
önceki ajanlar 503'ü "sunucuya ulaşılamadı" sayıp yeniden dener; 401'de durur.

## Ortak anahtarı değiştirmek ya da kapatmak

Kalıcı depolama açıksa kayıtlı bilgisayarlar imzalarıyla tanınır; ortak anahtar yalnız yeni
bilgisayar eklerken kullanılır. Bu yüzden:

- **Değiştirmek:** `.env`'de yeni değeri yazıp `docker compose up -d control-plane` yeterli.
  Kayıtlı ajanların ayarını güncellemek gerekmez.
- **Kapatmak:** panelde bütün bilgisayarların göründüğünü doğrulayın, `.env`'deki
  `UZEK_ENROLLMENT_KEY` satırını boşaltıp `docker compose up -d control-plane` çalıştırın.
  `/healthz` `"enrollment":"one_time"` gösterir. Ortak anahtar kapalıyken veritabanı kaybolursa
  her bilgisayara yeni bir tek kullanımlık anahtar girmek gerekir: önce
  [yedek](KALICI_DEPOLAMA.md#yedek-ve-geri-yükleme) alın.

Kalıcı depolama yoksa control plane her yeniden başlatmada düğüm listesini unutur ve ajanlar o
anki ortak anahtarla yeniden kaydolur: önce sunucudaki, hemen ardından ajanlardaki anahtarı
değiştirin. Arada yeniden başlayan ajan "anahtar yanlış" deyip durur ve elle başlatılmalıdır.

Ortak anahtar ele geçtiyse değiştirin ya da kapatın ve tanımadığınız bilgisayarları panelden silin.

## Önceki sürümden yükseltmek

Çalışan ajanlara ve `.env`'e dokunmak gerekmez; eski ajan sürümleri de çalışır.

1. **Yedek:** veritabanının kopyasını alın ([adımlar](KALICI_DEPOLAMA.md#yedek-ve-geri-yükleme)).
   Yeni sürüm şemayı 2'ye yükseltir ve eski control plane bu dosyayı açmaz.
2. **Control plane ve paneli** yeni sürümle birlikte derleyip başlatın
   (`docker compose up -d --build --no-deps control-plane panel`).
3. **Doğrulayın:** logda `Database ready ... nodes=<bilgisayar sayısı>`, panelde bilgisayarlar
   çevrimiçi, **Cihaz Kaydı** sayfası açılıyor.
4. **Geri alma:** eski imajlar + yedek veritabanı.

## Anahtarsız çalışan bir kurulumu geçirmek

Aralık 2026 öncesi sürümler anahtar boşken herkesi kaydediyordu. Bu sürüme anahtarsız yükseltilen bir sunucu
kaydı kapatır ve yeniden başlayan ajanlar bağlanamaz. Kesintisiz geçiş sırası:

1. **Yedek:** `infra/docker/.env` dosyasının kopyasını alın.
2. **Anahtarı üretin** (yukarıdaki komut).
3. **Ajanlara yazın ve ajanları yeniden başlatın.** Anahtarı olmayan eski sunucu, ajanın
   gönderdiği anahtarı yok sayar; bu adım hiçbir şeyi bozmaz. Yeni ajan sürümünde
   `register --enrollment-key <anahtar> --save`, eski sürümde `appsettings.json`'u elle
   düzenleyin. Linux'ta `meshd.json` + `systemctl restart uzakmesh`.
4. **Sunucuya anahtarı verin:** `.env`'e `UZEK_ENROLLMENT_KEY=<anahtar>`, sonra
   `docker compose up -d control-plane` (bu sürümün imajıyla). Control plane yeniden
   başlayınca ajanlar yeni anahtarla kendiliğinden yeniden kaydolur.
5. **Doğrulayın:**
   - `curl http://<sunucu>:8080/healthz` → `"enrollment":"key"`
   - control plane logu: `Node registration requires the enrollment key`
   - anahtarsız deneme reddedilmeli:
     `curl -i -X POST -H 'Content-Type: application/json' -d '{"node_id":"deneme","public_key":"x"}' http://<sunucu>:8080/api/v1/register`
     → `401`, `"code":"enrollment_key"`
   - panelde ajanlar çevrimiçi; ajan logunda `Node ... registered`.
6. **Geri alma:** `.env`'i yedekten geri koyup `docker compose up -d control-plane`. Bu
   sürümde anahtarsız çalışmak gerekirse geçici olarak `UZEK_ALLOW_OPEN_ENROLLMENT=true`
   (geliştirme modu, herkese açık kayıt).

İsteğe bağlı sıkılaştırma: Windows ajanı ve meshd kaydı her zaman imzalar; eski, imzasız
istemci kalmadıysa `UZEK_REQUIRE_NODE_SIGNATURE=true` ile imzasız kayıtlar da reddedilir.
