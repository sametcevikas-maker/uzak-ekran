# ADR-005: Control plane kalıcı depolama — SQLite

**Durum**: Önerildi — 20 Aralık 2026 (kullanıcı kalıcı depolamaya başlanmasını istedi ve "PostgreSQL ya da SQLite" seçimini bıraktı; bu ADR SQLite'ı öneriyor, itiraz edilirse arayüzler PostgreSQL'e geçişe hazır)
**Kod**: `apps/control-plane/internal/store`

---

## Bağlam

Control plane'in durumu bellekte; yeniden başlayınca şunlar kayboluyor:

| Veri | Şimdi | Yeniden başlatınca |
|------|-------|--------------------|
| Düğüm kaydı (`node.Registry`: kimlik, açık anahtar, ad, etiketler, son görülme) | bellek | boşalır; ajanlar yeniden kaydolur |
| Panelden verilen etiketler (`SetTags`) | bellek | **kaybolur** (mesh ACL'si etiketlere güveniyor) |
| Panelden kaydedilen ACL/politika (`policy.Engine.UpdatePolicy`) | bellek | config.yaml'daki değere döner |
| Mesh adresleri, düğüm anahtarları, onaylar (`mesh.Store`) | `mesh.state_file` (JSON) | korunur |
| Kullanıcılar, JWT sırrı | config / ortam | config'ten yeniden okunur |

Asıl sorun güvenlik tarafında: "bu düğüm kimliği bu açık anahtara bağlı" bilgisi her açılışta siliniyor. Bir düğüm kimliği için ilk gelen anahtar kabul ediliyor ve mesh onayı da kimliğe bağlı olduğu için (`mesh.NodeMeta.Identity`) bir yeniden başlatmadan sonra onaylı düğümler yeniden onay bekleyebiliyor. Tek kullanımlık ya da süreli kayıt anahtarı da bu bilgi kalıcı olmadan yapılamaz: ajanlar her başlatmada aynı anahtarla yeniden kaydoluyor.

Docker compose dosyasında PostgreSQL ve Redis tanımlı ama hiçbir şey kullanmıyor.

## Karar

**Gömülü SQLite**, saf Go sürücüsüyle (`modernc.org/sqlite`, CGO yok).

Gerekçe:

- Control plane **tek örnek**: düğüm kaydı süreç belleğinde, ajan WebSocket'leri ve Socket.IO aynı süreçte. Birden çok örneğe ölçeklemek zaten başka bir iş (paylaşılan oda/oturum durumu gerekir); PostgreSQL'in ek getirisi şimdi yok.
- Ek bir servis yok. Sunucu PC zayıf (Celeron, WSL 4 GB); bir PostgreSQL konteyneri bellek ve bakım yükü. SQLite dosyası zaten var olan `control-plane-data` birimine gider (`mesh-state.json` ile yan yana).
- Dockerfile `CGO_ENABLED=0` ile derliyor; saf Go sürücü bunu bozmuyor.
- Veri küçük (düğüm başına bir satır) ve yazma seyrek.

Elenenler: **PostgreSQL** (ek servis, tek örnekte gereksiz), **bbolt/JSON dosyası** (sorgu ve şema sürümü yok; `mesh-state.json` modeli büyüdükçe zorlaşıyor), **Redis** (kalıcılık amaç değil).

## Ne saklanır

1. `nodes`: kayıt defteri satırları. Açılışta hepsi **çevrim dışı** yüklenir; ajanlar bağlanınca `Touch` ile çevrim içi olur.
2. `settings`: anahtar/değer. Şimdilik tek anahtar `policy` (panelden kaydedilen ACL, `tag_owners`, subnet router, exit node; JSON).
3. Şema sürümü `PRAGMA user_version`; sürümlü, yalnız ileri göçler. Dosya bu ikiliden daha yeni bir şemayla yazılmışsa control plane açılmaz (sessizce eski kodla bozmaz).

Saklanmayanlar (bilerek): kullanıcılar ve JWT sırrı (config/ortam), mesh durumu (kendi JSON dosyası çalışıyor; SQLite'a taşımak ayrı, isteğe bağlı iş), uç noktalar ve çevrim içi bilgisi (geçici).

## Yazma kuralları

- Kimlik, ad, ana makine adı, etiket, yetenek ve meta veri değişince satır hemen yazılır (aynı kilit altında; seyrek ve milisaniye altı).
- `last_seen` her sinyal mesajında değişir; her seferinde yazmak yerine bellekte "kirli" işaretlenir, **dakikada bir** toplu yazılır ve kapanışta bir kez daha.
- Yazma hatası kaydı düşürmez: loga yazılır, bellek bu süreç için doğru kabul edilir (erişilebilirlik > dayanıklılık). Politika kaydı bunun dışında: kaydedilemeyen politika uygulanmaz ve panele hata döner, çünkü kullanıcı "kaydedildi" sanmamalı.
- Tek bağlantı (`SetMaxOpenConns(1)`), WAL, `synchronous=NORMAL`, `busy_timeout`.

## Politika önceliği (davranış değişikliği)

`policy.default_acl` (config.yaml) **başlangıç değeri**dir. Panelden bir kez politika kaydedilince veritabanındaki değer geçerli olur ve config.yaml'daki bölüm yok sayılır; açılışta hangisinin kullanıldığı loga yazılır. Aksi halde panel düzenlemeleri her yeniden başlatmada kaybolurdu. Config'e dönmek için `control-plane -reset-saved-policy` kayıtlı politikayı siler (kullanım ve yedek: [KALICI_DEPOLAMA.md](../KALICI_DEPOLAMA.md)).

## Yapılandırma

`storage.path` (config.yaml) ya da `UZEK_DB_PATH`. **Boş**: eski davranış (hepsi bellekte, açılışta uyarı). Docker config'i `/app/data/uzek.db` kullanır. Yedek: control plane durdurulup `.db` (varsa `-wal` ve `-shm`) dosyalarının birlikte kopyalanması; imajda `sqlite3` yok.

## Sonuçlar

- Yeniden başlatma düğüm kimliği ↔ açık anahtar bağlamasını korur; imzasız yeniden kayıt reddi ve mesh onayı artık açılışlar arasında da geçerli.
- Panel etiketleri ve ACL düzenlemeleri kalıcı olur.
- **Sonraki iş** (bu ADR kapsamında değil): tek kullanımlık/süreli kayıt anahtarı artık yapılabilir (kullanılmış anahtar tablosu + düğümün imzalı yeniden kaydı); iptal listesi (panelden silinen ajanın kendini yeniden kaydetmesi).
- PostgreSQL'e geçiş gerekirse `node.Persister` ve `policy.SettingsStore` arayüzlerinin yeni bir uygulaması yeter; kayıt defteri ve politika motoru SQLite'ı bilmez.
