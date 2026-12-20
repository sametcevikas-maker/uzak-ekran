# Ajan kaydı ve kayıt anahtarı

Her ajan (Windows ajanı ya da tek başına çalışan `meshd`) control plane'e
`POST /api/v1/register` ile kaydolur ve karşılığında düğüm token'ı alır. Kaydı
yalnızca **kayıt anahtarını** bilen ajanlar yapabilir: control plane'deki
`UZEK_ENROLLMENT_KEY` değeri, ajanın `X-Enrollment-Key` başlığında gönderdiği
değerle aynı olmalıdır. Kayıt ayrıca ajanın P-256 makine anahtarıyla imzalanır
(ayrıntı: `apps/control-plane/internal/node/enroll.go`).

## Kayıt modları

Control plane açılışta kayıt modunu loga yazar ve `/healthz` cevabındaki
`enrollment` alanında gösterir:

| Mod | Ne zaman | `/register` davranışı |
|-----|----------|-----------------------|
| `key` | `UZEK_ENROLLMENT_KEY` (ya da `auth.enrollment_key`) dolu | Anahtarı doğru olan kaydolur; eksik ya da yanlış anahtar 401 |
| `closed` | Anahtar boş (**varsayılan**) | Hiçbir ajan kaydolamaz: 503 `enrollment_closed`. Logda `Node registration is CLOSED` hatası |
| `open` | Anahtar boş ve `UZEK_ALLOW_OPEN_ENROLLMENT=true` (ya da `auth.allow_open_enrollment: true`) | Anahtarsız kayıt kabul edilir. **Yalnızca geliştirme için**: sunucuya ulaşan herkes düğüm kaydedebilir |

Anahtar tanımlıysa `allow_open_enrollment` yok sayılır. Mesh VPN ayrıca anahtar ister:
anahtar yoksa mesh kapalıdır (`mesh_disabled`), kayıt açık modda olsa bile
(mesh için ayrı bayrak: `mesh.allow_open_enrollment`).

## Sunucu ayarı

Anahtar en az 16 karakter olmalı ve başında/sonunda boşluk olmamalı; değilse control
plane açılmaz (`Invalid enrollment key`). Üretmek için:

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

Aynı anahtar her ajanın ayarına girer:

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
| 401 `enrollment_key`, ajanda anahtar yok | `EnrollmentKeyMissing` | "Kayıt anahtarı girilmemiş..." | Durur | Anahtarı ajana girin (`register ... --save`) |
| 401 `enrollment_key`, ajanda anahtar var | `EnrollmentKeyRejected` | "Kayıt anahtarı yanlış..." | Durur | Ajandaki anahtarı sunucudakiyle eşitleyin |
| 503 `enrollment_closed` | `EnrollmentClosed` | "Sunucu yeni cihaz kaydı almıyor..." | 5 sn'den 2 dk'ya artan aralıkla yeniden dener | Sunucuya `UZEK_ENROLLMENT_KEY` tanımlayın; ajan kendiliğinden kaydolur |

meshd aynı durumlarda hatanın sonuna ne yapılacağını ekler (`set enrollment_key in
meshd.json...`, `administrator must set UZEK_ENROLLMENT_KEY`) ve yeniden dener. Bu sürümden
önceki ajanlar 503'ü "sunucuya ulaşılamadı" sayıp yeniden dener; 401'de durur.

## Anahtarı değiştirmek

`storage.path` ayarlı değilse control plane düğüm listesini bellekte tutar: her yeniden
başlatmada ajanlar yeniden kaydolur ve o an sunucudaki anahtarı göndermeleri gerekir.
Ayarlıysa ([KALICI_DEPOLAMA.md](KALICI_DEPOLAMA.md)) kayıtlı düğümler ve açık anahtarları
yeniden başlatmadan sonra da bilinir; ama ajanlar her kayıtta anahtarı yine gönderir ve sunucu
yine denetler, bu yüzden aşağıdaki sıra geçerli kalır. Anahtarı değiştirirken önce sunucuyu, hemen
ardından ajanları güncelleyin; arada yeniden başlayan ajan "anahtar yanlış" deyip durur ve
anahtar düzelince elle başlatılmalıdır. Anahtar ele geçtiyse değiştirin ve panelden tanımadığınız
düğümleri silin.

## Anahtarsız çalışan bir kurulumu geçirmek

Eski sürümler anahtar boşken herkesi kaydediyordu. Bu sürüme anahtarsız yükseltilen bir sunucu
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
