# ADR-008: Ajan panelden kendini günceller

**Durum**: Taslak — 25 Aralık 2026 (istek: "PC'ler kendini güncellesin", kullanıcı kararı)

---

## Bağlam

Ajandaki her değişiklik üç bilgisayara elle kurulum istiyor: paket indirmek, paylaşıma kopyalamak, `kur.cmd` çalıştırıp yönetici onayı vermek. PCASZYHOME'daki "UzakEkran Kurulum" görevi yalnız o bilgisayarı kapsıyor ve paketi yine başka birinin indirip koymasını istiyor.

İstenen: paneldeki bilgisayar kartında sürümü görmek ve **tek düğmeyle** güncellemek. Uzaktaki bilgisayara bir daha erişemez hale gelmemek şart: bozuk bir sürüm kendiliğinden geri alınmalı.

## Kararlar

### Paket kaynağı: GitHub Releases, kaynağı master CI'ı ile kanıtlı

master'a birleşen her değişiklik, bütün CI işleri geçince `agent-v1.0.<N>` adlı bir release yayınlar (`N` = CI koşu numarası). Ajan da aynı `1.0.<N>` sürümüyle derlenir. Release'in tek dosyası, o koşunun `uzakekran-agent-win-x64` artifact zip'idir (içinde paket zip'i ve `.sha256`), bayt bayt aynısı.

- Depo herkese açık: release indirmek token istemez. (Actions artifact'ı indirmek token ister; bilgisayarlara token dağıtmak istemiyoruz.) Koşu ve artifact **bilgileri** ise tokensız okunur.
- Güncelleyici release'e güvenmez, **CI koşusuna** güvenir: indirdiği dosyanın SHA-256'sı, `.github/workflows/ci.yml`'in master push'unda başarıyla biten, numarası `N` olan koşusunun artifact özetiyle aynı olmalı ve o commit master'da olmalı. Depoya yazabilen biri elle ya da bir daldaki workflow ile release açsa da bu denetimlerden geçemez; geçmesi için kodu önce master'a (PR ve zorunlu kontrollerden) sokması gerekir.
- İmza anahtarı yoktur: güvenilecek sır, saklanacak anahtar yok.
- Pakette sır yoktur: ayar şablonu boştur (`paketle.ps1` yer tutucuları siler).
- CI'da varsayılan yetki yalnız okumadır (`contents: read`); yalnız release işi yazabilir ve hiçbir şey derlemez.
- `ci.yml` yeniden adlandırılırsa koşu numarası sıfırlanır; sürüme ek sayı eklemek gerekir. Var olan release'in üstüne yazılmaz.

Seçilmeyenler: paketi control plane'in sunması (bağlantı HTTP, paketi sunucuya yine elle koymak gerekir ve control plane'i ele geçiren istediği programı bütün bilgisayarlarda yönetici olarak çalıştırır); ayrı bir imza anahtarı (GitHub ayarlarında elle sır yönetmek gerekir, CI koşusu denetimi aynı güveni veriyor).

### Tetik: panelde düğme, sunucu yalnız sürüm numarası gönderir

```
panel "Güncelle" ──► control plane ──WS {"type":"update","version":"1.0.N"}──► ajan
                                                                              │ zamanlanmış görev
GitHub Releases ◄──── indir, doğrula ──── guncelle.ps1 (yönetici) ◄───────────┘
```

- Ajana **adres ya da dosya gönderilmez**, yalnız sürüm numarası. İndirme adresi `guncelle.ps1` içinde sabittir. Bu kanaldan control plane'i ele geçiren en fazla resmi, daha yeni bir sürüme geçirebilir. (Aynı sunucu yetkili ajanın uzaktan denetimine zaten aracılık ediyor; bu kanal ona yeni bir şey eklemiyor.)
- `update` yalnız sunucudan gelir: sunucu ajanlar arasında bu türü aktarmaz, panel soketlerinin ilettiği iletinin türünü ve `peerId`'sini kendisi yazar; ajan da yalnız sinyal soketinden gelen ve `peerId` taşımayan `update` iletisini kabul eder (bağlı bir eşin veri kanalından yazdığı sayılmaz).
- **Geri sürüme dönülmez**: istenen sürüm kuruludan büyük değilse reddedilir. Release'in numarası koşunun numarasıyla eşleşmek zorunda olduğundan eski paket yeni numarayla sunulamaz.
- Kendiliğinden güncelleme yoktur; her güncelleme panel kullanıcısının tıklamasıdır (ajan yeniden başlar, açık oturum kesilir).

### Kurulum: SYSTEM altında ayrı zamanlanmış görev

`kur.ps1` ajanı durdurur; güncelleyici ajanın görevi içinde çalışsaydı onunla birlikte ölürdü. `kur.ps1` bu yüzden ikinci bir görev kaydeder: **"UzakEkran Guncelle"**, `%ProgramFiles%\UzakEkran\guncelle.ps1`, **SYSTEM** hesabıyla. SYSTEM görevi kullanıcının ortam değişkenlerini almaz (yükseltilmiş PowerShell'e `COR_PROFILER` ile kod yükletme yolu kapanır) ve oturum açılmadan açılışta da çalışır. Ajan sürüm numarasını `%ProgramFiles%\UzakEkran\guncelleme\istek.json` dosyasına yazıp görevi başlatır. `guncelleme\` yalnız SYSTEM ve yöneticilere açıktır (yedekte özel anahtar var).

`guncelle.ps1` sırasıyla:

1. İsteği okur: yalnız `^1\.0\.\d+$`, kuruludan büyük, 10 dakikadan taze.
2. Release'i, koşuyu ve artifact özetini GitHub API'den alır, yukarıdaki denetimleri yapar.
3. Dosyayı korumalı klasöre indirir, SHA-256'sını karşılaştırır, açar; exe'nin sürümü de `1.0.N` olmalı.
4. **Yedek:** exe, betikler, `appsettings.json` ve ajan görevinin tanımı önce geçici klasöre kopyalanır, özetleri doğrulanır, klasör yeniden adlandırılır ve ancak sonra durum dosyasına `yedek-hazir` yazılır. Geri alma yalnız bu durumdan yapılır (yarım yedek geri konmaz).
5. Yeni paketin `kur.ps1`'ini ayrı süreçte, 5 dakika sınırıyla çalıştırır; takılırsa süreç ağacı kapatılır. Güncellemede `kur.ps1` kayıt denemesi yapmaz, güncelleyiciyi ve görevini değiştirmez.
6. **Sağlık denetimi:** `saglik.json` önceden silinir. Yeni ajan sunucuya bağlanıp ondan yanıt alınca yazar (sürüm ve süreç numarasıyla). 5 dakikada yazmazsa ya da o süreç 60 saniye dayanmazsa geri alınır. Ekran görüntüsü şartı yoktur (ekran kilitli olabilir).
7. Geri alma **eski** güncelleyicinin koduyla yapılır: yedekteki dosyalar ve görev tanımı geri konur, eski ajan başlatılır. Sağlık geçince yeni `guncelle.ps1` yerine konur.
8. Sonucu `guncelleme\sonuc.json` dosyasına yazar; çalışan ajan sunucuya bildirir, panel gösterir. Yedek bir sonraki güncellemeye kadar durur.

Güncelleme yarıda kesilirse (elektrik, yeniden başlatma) görev açılışta çalışır ve yarım kalmış güncellemeyi yedekten geri alır.

## Güvenlik

Güven kökü **master dalıdır**: oraya kod sokabilen, bilgisayarlarda yönetici olarak kod çalıştırabilir.

| Risk | Önlem |
|---|---|
| Control plane ya da panel ele geçirildi | Bu kanaldan yalnız sürüm numarası gider; yalnız resmi, daha yeni release kurulur |
| Ağda araya girme | GitHub'a HTTPS; SHA-256 özeti |
| Depoya yazabilen biri sahte release açtı | Özet, master'daki başarılı CI koşusunun artifact özetiyle eşleşmeli |
| Bilgisayardaki yönetici olmayan bir program | İstek, betik, indirme ve yedek korumalı klasörde; görev SYSTEM'e ait, yönetici olmayan başlatamaz; programlar tam yolla çağrılır |
| Bozuk ya da takılan sürüm uzaktaki bilgisayarı erişilmez bırakır | Süre sınırı, sağlık denetimi, kendiliğinden geri alma, açılışta tamamlama |
| Arka arkaya istek | Görev tek kopya çalışır (`IgnoreNew`) |

**Kalan riskler**

- GitHub hesabı ele geçirilirse bütün bilgisayarlar etkilenir; hesapta iki adımlı doğrulama açık olmalı. master korumasında onay sayısı 0: depoya yazma yetkisi olan, kontrolleri geçen bir PR'ı birleştirebilir.
- Ajan görevi (güncelleyiciden bağımsız, önceden beri) kullanıcı hesabıyla yükseltilmiş çalışır. Aynı hesapta çalışan kötü niyetli bir program için Windows'un UAC'si bir güvenlik sınırı değildir.

## Sınırlar

- Kodda duran eski `UzakEkran.Agent.Updater` (kullanıcının geçici klasörüne indiren, imza yoksa denetlemeyen taslak) silinir.
- Her bilgisayara **bir kez daha elle kurulum** gerekir: eski ajan "update" iletisini bilmez.
- Ajan yönetici olarak ve `%ProgramFiles%\UzakEkran` altında çalışmıyorsa güncellenemez; panel nedenini yazar.
- Gözetimsiz bilgisayar (PCASZYHOME) en son güncellenmeli: önce başında olunan bir bilgisayarda görülsün.
- Sunucu (control plane, panel, DERP) bununla güncellenmez.
- Güncelleme sırasında ajan yarım dakika kadar kapalıdır.
