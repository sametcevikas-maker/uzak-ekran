# Control plane kalıcı depolama

Control plane durumunu bir SQLite dosyasında tutar ([ADR-005](adr/005-control-plane-kalici-depolama.md)).
Ek servis gerekmez.

## Ne saklanır, ne saklanmaz

| Saklanır | Nerede |
|----------|--------|
| Düğüm kaydı: kimlik, açık anahtar, ad, ana makine adı, işletim sistemi, sürüm, **panelden verilen etiketler**, yetenekler, son görülme | `nodes` tablosu |
| Tek kullanımlık kayıt anahtarları: SHA-256 özeti, etiketi, süresi, kimin ürettiği ve kullandığı (anahtarın kendisi **saklanmaz**) | `enrollment_keys` tablosu |
| Panelden silinip engellenen bilgisayarların açık anahtarları | `blocked_nodes` tablosu |
| Panelden kaydedilen politika (ACL kuralları, `tag_owners`, subnet router, exit node) | `settings` tablosu, `policy` anahtarı |
| Panelden eklenen giriş hesapları (parola özetiyle) | `settings` tablosu (`panel_users`); "yalnız toplantı" hesapları (`meeting_users`) ve bilgisayarları kısıtlı ya da başka firmadan olanlar (`company_users`) ayrı satırda: eski sürüm onları tanımaz, giremezler |
| İki adımlı girişi açık hesaplar: doğrulama uygulamasının sırrı, kurtarma kodlarının SHA-256 özeti ([ADR-022](adr/022-iki-adimli-giris.md)) | `settings` tablosu, `two_factor` anahtarı; okunamazsa control plane açılmaz |
| Firmalar; hangi bilgisayarın ve anahtarın hangi firmanın olduğu | `settings` tablosu, `companies` anahtarı |
| Hesap ve bilgisayar ID'leri, bağlanma istekleri ve başka hesaplara verilen izinler | `settings` tablosu, `sharing` anahtarı (ADR-017); üyelik kodları saklanmaz |
| Hangi bilgisayardaki pencerede hangi hesabın açık olduğu | `settings` tablosu, `signed_in` anahtarı; yalnız gösterilir |
| Toplantılar, kimlerin çağrıldığı ve yazışmaları ([ADR-010](adr/010-toplanti.md)) | ayrı dosya: `uzek.db`'nin yanında `meetings.db` |
| Toplantıların süresi, tekrarı, iptal edilen günleri; telefon takvimi adresleri ([ADR-014](adr/014-takvim.md)) | ayrı dosya: `calendar.db` |
| Toplantı ve arama kayıtları ([ADR-013](adr/013-toplanti-kaydi.md)) | aynı yerde `meeting-recordings/` klasörü, kayıt başına bir `.webm` ve bir `.json` |
| Toplantıların misafir linkleri; içeri alınan misafirlerin adı ve giriş izninin SHA-256 özeti ([ADR-018](adr/018-misafir-linki.md)) | ayrı dosya: `guests.db`; misafirler toplantı bitince, en geç 12 saatte silinir |
| Sohbetler, mesajlar, aramaların kaydı ([ADR-011](adr/011-sohbet.md)) | ayrı dosya: `chat.db` |
| Bildirim açılan cihazlar ve sunucunun bildirim anahtarı ([ADR-020](adr/020-bildirimler.md)) | ayrı dosya: `push.db`; kaybolursa cihazlar panel açılınca yeniden kaydolur |
| Sohbette gönderilen dosyalar | aynı yerde `chat-files/` klasörü; yedeklerken `chat.db` ile birlikte alın |

| Saklanmaz | Neden |
|-----------|-------|
| Yönetici hesabı, JWT sırrı, ortak kayıt anahtarı | config.yaml / ortam değişkenleri |
| Yanlış şifre ve kod sayaçları | bellekte; yeniden başlatınca sıfırlanır |
| Mesh adresleri, düğüm anahtarları, mesh onayları | `mesh.state_file` (kendi JSON dosyası; değişmedi) |
| Çevrim içi durumu, uç noktalar | geçici; ajan bağlanınca yeniden dolar |

Açılışta kayıtlı düğümlerin hepsi **çevrim dışı** yüklenir, ajan bağlanınca çevrim içi olur.
Kayıt defteri artık yeniden başlatmada boşalmadığı için bir düğüm kimliği hep ilk kaydolduğu
açık anahtarla birlikte bilinir: aynı kimlikle başka anahtar ya da imzasız kayıt reddedilir
(`node_id_taken`, `signature_required`), mesh onayları da yeniden başlatmadan sonra düşmez.

## Ayar

```yaml
storage:
  path: "/app/data/uzek.db"   # Docker config'inde böyle; geliştirmede "data/uzek.db"
```

`UZEK_DB_PATH` aynı ayarı ortamdan verir ve config'i ezer. **Boş bırakılırsa** eski davranış:
her şey bellekte, açılışta uyarı yazılır, yeniden başlatmada kaybolur.

Docker'da dosya `control-plane-data` biriminde (`/app/data`), `mesh-state.json` ile yan yana.
Dosya yalnız sahibinin okuyacağı kiple (0600) açılır.

Açılış logu hangi kaynağın kullanıldığını söyler:

```
Database ready  path=/app/data/uzek.db nodes=3 policy_from=config.yaml
```

## Politika önceliği

`policy.default_acl` (config.yaml) yalnız **ilk değerdir**. Panelden (ya da `PUT /api/v1/policy`
ile) bir kez politika kaydedilince o değer veritabanına yazılır ve sonraki açılışlarda
**config.yaml'daki politika bölümü yok sayılır** (`policy_from=database ...`). Config'e
dönmek için control plane'i durdurup kayıtlı politikayı silin, sonra yeniden başlatın:

```bash
docker compose stop control-plane
docker compose run --rm control-plane -config /app/config.yaml -reset-saved-policy
docker compose start control-plane
```

Veritabanındaki politika kaydedildiğinde geçerliydi ama sonra kurallar sıkılaştıysa (doğrulama
başarısız olursa) kullanılmaz: control plane config.yaml'daki politikayla açılır ve nedenini loga
yazar. Kaydedilemeyen bir politika uygulanmaz, panele hata döner.

## Yedek ve geri yükleme

Kiralık sunucuda `sudo ./sunucu.sh yedekle` ve `geri-yukle` kullanılır ([SUNUCU_KURULUMU.md](SUNUCU_KURULUMU.md)).
Control plane çalışırken tutarlı kopya: `/app/control-plane -config /app/config.yaml -backup <klasör>`.

SQLite WAL kipinde çalışır ve imajda `sqlite3` yok; en basit yol control plane'i kısa süre
durdurup birimdeki dosyaları kopyalamaktır (`uzek.db`, `meetings.db`, `calendar.db`,
`guests.db`, `chat.db`, `push.db`; varsa yanlarındaki `-wal` ve `-shm` dosyalarıyla birlikte). Sohbet dosyaları ve toplantı
kayıtları klasördedir; onlar büyük olabilir, yer varsa ekleyin:

```bash
docker compose stop control-plane
docker run --rm -v docker_control-plane-data:/data -v "$PWD":/yedek alpine \
  sh -c 'cp /data/*.db* /yedek/; cp -r /data/chat-files /data/meeting-recordings /yedek/'
docker compose start control-plane
```

(Birim adındaki önek compose proje adına bağlıdır; `docker volume ls` ile bakın.) Geri yüklemek
için aynı komutun tersi. Dosya silinirse control plane boş bir veritabanıyla açılır: panel
etiketleri, panelden kaydedilen politika, bekleyen tek kullanımlık anahtarlar ve **engellenen
bilgisayarlar listesi** gider. Ortak anahtar (`UZEK_ENROLLMENT_KEY`) açıksa ve ajanların ayarında
varsa ajanlar kendiliğinden yeniden kaydolur; kapalıysa her bilgisayara yeni bir tek kullanımlık
anahtar girmek gerekir, bu yüzden ortak anahtarı kapatmadan önce düzenli yedek alın.

## Sürüm ve geri alma

Şema sürümü dosyanın içinde (`PRAGMA user_version`; şu an 2: tek kullanımlık anahtarlar ve
engellenen bilgisayarlar eklendi, ADR-006). Yeni bir control plane eski dosyayı kendisi
yükseltir. **Eski** bir control plane sürümü daha yeni şemalı dosyayı açmaz
(`database schema is newer than this control plane`); geri dönmek gerekirse yükseltmeden önce
alınmış yedeği geri koyun ya da `storage.path`'i boşaltıp bellek kipinde açın.
