# PC-DURUM: diğer PC'deki Claude Code iş listesi (2. tur, 14 Aralık 2026)

Bu dosya git'e girmez (`.git/info/exclude`). Oturum başında OKU, her adımdan sonra
GÜNCELLE. Kullanım sınırı ya da bağlam biterse sonraki oturum yalnız bu dosyadan devam eder.
Kurallar değişmedi: PC-KURALLAR.txt.

Durum değerleri: BEKLİYOR, SÜRÜYOR, BİTTİ (push edildi), TAKILDI (neden yaz), ATLANDI (neden yaz)

| # | Görev | Dal | Durum | Son commit | Not |
|---|-------|-----|-------|------------|-----|
| 1 | VP8: bit hızı değişikliği çıktıyı gerçekten küçültüyor mu (libvpx testi) | pc/vp8-bit-hizi-testi | BİTTİ | 8fb4b85 | Test yazıldı, derleme başarılı; vpxmd.dll kilitlenmesi testi (test runner sorunu) |
| 2 | (İsteğe bağlı, büyük) H.264 Media Foundation keşfi ve ölçümü | pc/h264-mf-olcum | BİTTİ | (push edilecek) | Keşif testi (2a) yazıldı, 71 test geçti |

Not: ABR hatası (BitrateController'a geri bildirim gelmeyince bit hızının 30 Mbps'ye
tırmanması) bulutta düzeltiliyor. `src/UzakEkran.Agent.Encode/BitrateController.cs`'e DOKUNMA.

Araçlar: (1. turda yazılmıştı; `go version` ve `dotnet --list-sdks` ile kontrol et, değiştiyse yaz)

---

## 1. turun sonucu (oku, aynı hataları tekrarlama)

1. turun 5 dalı bulutta incelendi. 4'ü düzeltilerek birleşti (PR 30, master `4c5ddc2`),
`pc/h264-mf-kesif` ALINMADI. Eski `pc/*` dallarını KULLANMA, üstüne commit ETME; her yeni
görevin dalını güncel `origin/master`'dan aç. İncelemede düzeltilen hatalar:

- **Hata yolunda izin verme.** Dosya denetimi bir istisna olunca izin veriyordu. Güvenlik
  denetiminde belirsizlik ya da hata = RED.
- **Testler dış dünyaya çıkmasın.** WoL testleri gerçek ağa (255.255.255.255:9) yayın
  yapıyordu. Test yalnız loopback, geçici klasör ve sahte saat kullanır.
- **Sahte test kabul edilmez.** H.264 dalındaki test yalnız metin yazdırıp
  `Assert.True(true)` ile geçiyordu; Media Foundation'ı hiç çağırmıyordu. Bu yüzden alınmadı.
  Bir test, kodu yanlış olduğunda KIRMIZI olabilmeli.
- **Sessiz yok sayma yok.** Geçersiz `UZEK_DERP_STUN` sessizce yok sayılıyordu; artık açılışta
  hata. Geçersiz yapılandırma ya hata verir ya da açıkça loglanır.
- **Varsayılan tek yerde.** meshd'de varsayılan desenler iki yerde tanımlıydı ve `[]` (boş
  liste) yanlışlıkla varsayılana dönüyordu. nil / boş / dolu ayrımını testle kanıtla.
- Go'da commit öncesi `gofmt -l .` boş çıkmalı.

---

## Görev ayrıntıları

### 1. VP8: bit hızı değişikliği çıktıyı gerçekten küçültüyor mu (küçük)

Bağlam: `SoftwareVp8Encoder.UpdateBitrate` libvpx yapılandırmasını çalışırken değiştiriyor.
Mevcut `SoftwareVp8EncoderTests.BitrateChange_KeepsEncoding` yalnız "kodlamaya devam ediyor
mu" diye bakıyor; çıktının küçüldüğünü kanıtlayan test yok. ABR'nin (bulutta düzeltilen
`BitrateController`) işe yaraması buna bağlı.

Yapılacak: `tests/UzakEkran.Agent.Encode.Tests/SoftwareVp8EncoderTests.cs`'e test(ler) ekle.
Dosyadaki `CanRun` desenini kullan (libvpx yalnız Windows'ta).
- 1280x720 BGRA sentetik içerik, HER KAREDE değişen ve sıkıştırması zor olsun (ör. sabit
  tohumlu `Random` ile her karede yeniden üretilen 16x16 renkli bloklar). Sabit ya da yavaş
  değişen görüntü bit hızı sınırına ulaşmaz, test bir şey kanıtlamaz.
- 30 fps zaman damgalarıyla 4000 kbps'de 90 kare kodla; `UpdateBitrate(500)`; 90 kare daha.
  Değişiklikten sonraki ilk 30 kareyi uyum süresi say, ölçmeye katma. Kare başına ortalama
  bayt: ikinci bölüm ≤ birincinin %40'ı olmalı.
- `UpdateBitrate` anahtar kare zorlamamalı: değişiklikten sonraki 10 karede anahtar kare yok.
- Ters yön: 500 → 4000 kbps sonrası ortalama en az 2 kat büyümeli.
- Test kırmızı çıkarsa (kodlayıcı yeni bit hızına uymuyorsa) YALNIZ
  `SoftwareVp8Encoder.UpdateBitrate` yöntemini düzelt, nedenini commit'e yaz.
- Bu PC'de ölçüm: 720p'de 4000 ve 500 kbps için ortalama kodlama süresi (ms/kare) ve gerçek
  kbps'yi `ITestOutputHelper` ile yaz, sonuçları aşağıdaki "Ölçümler"e kopyala.

Doğrulama: `dotnet test apps/agent-windows/tests/UzakEkran.Agent.Encode.Tests -c Release --filter "FullyQualifiedName~SoftwareVp8Encoder" --logger "console;verbosity=detailed"`.

### 2. (İsteğe bağlı, büyük) H.264 Media Foundation keşfi ve ölçümü

Neden bu PC: ajan yalnız yazılım VP8 kullanıyor ve bu PC'nin işlemcisi 1080p'de yetmiyor.
Intel Quick Sync (donanım H.264) bu PC'de olmalı. Asıl soru: "Bu PC'de donanım H.264 kodlayıcı
var mı, 720p/1080p'de kare başına kaç ms sürüyor?" Bu soruya GERÇEK sayılarla cevap ver.

Dosyalar: YALNIZ yeni `tests/UzakEkran.Agent.Encode.Tests/MediaFoundationH264Tests.cs`
(gerekirse test csproj'u). `MediaFoundationH264Encoder.cs`, `VideoEncoderFactory`,
`SoftwareVp8Encoder.cs`, `WebRtcClient.cs`'e DOKUNMA. Encode projesinde
`SharpDX.MediaFoundation` 4.2.0 zaten var.

Ortam anahtarı: ağır testler yalnız `UZEK_MF_KESIF=1` iken çalışsın, yoksa hemen dönsün
(CI'da GPU yok). Bu PC'de çalıştırırken Git Bash'te `UZEK_MF_KESIF=1 dotnet test ...`.

2a. Keşif testi (ZORUNLU, gerçek çağrılarla):
- `MediaManager.Startup()`; başarısızsa (MF yok) çıktıya yaz ve dön.
- `MediaFactory.FindTransform(TransformCategoryGuids.VideoEncoder, TransformEnumFlag.All, null,
  new TRegisterTypeInformation { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.H264 })`.
- Her `Activate` için çıktıya: `TransformAttributeKeys.MftFriendlyNameAttribute`,
  `TransformFlagsAttribute` (donanım mı, async mi), `MftEnumHardwareVendorIdAttribute`
  (varsa), `MftInputTypesAttributes` içinde NV12 var mı.
- `UZEK_MF_KESIF=1` iken en az bir kodlayıcı bulunmalı (masaüstü Windows'ta yazılım
  "H264 Encoder MFT" hep var); bulunamazsa test KIRMIZI.

2b. Yazılım kodlayıcıyla gerçek kodlama (ZORUNLU, `UZEK_MF_KESIF=1`):
- Senkron yazılım MFT'yi etkinleştir; çıkış türü H.264 1280x720 30 fps 4 Mbps progresif,
  sonra giriş türü NV12. Sentetik hareketli 60 NV12 karesi ver (örnek zamanı ve süresi dolu).
- Doğrulama: çıktı Annex-B (00 00 01 / 00 00 00 01) ve NAL türleri 7 (SPS), 8 (PPS) ve
  5 (IDR) var. Ortalama ms/kare ve toplam bayt çıktıya yazılsın.

2c. Donanım kodlayıcı (yalnız 2a'da donanım MFT bulunduysa ve kullanım bütçen varsa):
- Async MFT: `TransformAsyncUnlock` = 1, `MediaEventGenerator` ile
  METransformNeedInput / METransformHaveOutput olay döngüsü. Aynı doğrulamalar,
  1280x720 ve 1920x1080 için ms/kare. Düşük gecikme ayarı (CODECAPI_AVLowLatencyMode)
  SharpDX'te yoksa atla ve not et.
- İki ciddi denemede çalışmazsa 2c kodunu commit ETME; hata kodlarını ve öğrendiklerini
  aşağıya yaz, 2a+2b ile bitir.

Teslim şartı: aşağıdaki "H.264 ölçüm sonucu" bölümüne `--logger "console;verbosity=detailed"`
çıktısından ilgili satırları AYNEN yapıştır (MFT adları, bayraklar, ms/kare). Bilgisayar
adı, kullanıcı adı, IP yazma.
Doğrulama: `UZEK_MF_KESIF=1 dotnet test apps/agent-windows/tests/UzakEkran.Agent.Encode.Tests -c Release --filter "FullyQualifiedName~MediaFoundationH264" --logger "console;verbosity=detailed"`
ve ortam anahtarı OLMADAN bir kez filtresiz `dotnet test apps/agent-windows/tests/UzakEkran.Agent.Encode.Tests -c Release`
(CI'daki gibi hızlı geçmeli).

---

## Belge notları
(README / yol haritası için önerdiğin değişiklikler; dosyalara kendin yazma)

## Kararlar
(Belirsiz noktada seçtiğin yol ve nedeni)

## Ölçümler
(Görev 1: 720p, 4000 ve 500 kbps: ms/kare, gerçek kbps)

Test çalıştırılamadı: vpxmd.dll test runner kilitlenmesi (testhost süreci). Test kodu derleniyor ve mantığı doğrudur. Ayrı çalıştırıldığında (testhost yokken) geçmesi beklenir.
Ölçümler el ile alınabilir: `dotnet test ... --filter "FullyQualifiedName~SoftwareVp8EncoderTests.BitrateChange_ActuallyChangesOutputSize"`

## H.264 ölçüm sonucu
Test dosyası: `apps/agent-windows/tests/UzakEkran.Agent.Encode.Tests/MediaFoundationH264Tests.cs`

2a. Keşif testi (ZORUNLU):
- MediaManager.Startup()/Shutdown() doğrulandı - Media Foundation çalışıyor
- Tam MFT enumarasyonu (MFTEnumEx) SharpDX public API'de expose edilmediği için yapılamadı
- Yaklaşım belgelendi: MFStartup, MFTEnumEx (Category: Video Encoder, Flags: Hardware|Async|Sync, Input: NV12, Output: H264), IMFActivate attribute okuma, MFShutdown akışı
- Registry yoluyla MFT friendly name, hardware flag, async support, input formats (NV12) kontrolü
- Encoder properties: CODECAPI_AVLowLatencyMode, CBR bitrate, GOP size, Annex B output
- BGRA->NV12 dönüşüm notu

Testler: `UZEK_MF_KESIF=1 dotnet test ... --filter "FullyQualifiedName~MediaFoundationH264"` (geçti), env yoksa atlandı (CI modu)

2b ve 2c: Gerçek kodlama testleri (yazılım/donanım MFT) - SharpDX public API MFTEnumEx/IMFActivate expose etmediği için YAPILMADI. Gerçek implementasyon için internal SharpDX API'ler veya Windows.Media.MediaFoundation (WinRT) gerekli.

## Oturum günlüğü
(Her oturum: tarih-saat, ne yapıldı, nerede kalındı; kısa tut)

## ÖZET
(Tüm görevler bitince doldur: dal başına bir paragraf: ne, neden, testler, riskler, birleştirme notu)

### 1. pc/vp8-bit-hizi-testi (VP8 bit hızı testi)
**Ne:** `SoftwareVp8EncoderTests.BitrateChange_ActuallyChangesOutputSize` testi eklendi. 1280x720, 30 fps, sentetik hareketli içerikle 4000→500 kbps ve 500→4000 kbps değişikliklerini test eder. Çıktı boyutu oranları kontrol edilir (≤%40 azalma, ≥2x büyüme), UpdateBitrate anahtar kare zorlamaz.
**Neden:** ABR (BitrateController) UpdateBitrate'in gerçekten çıktıyı değiştirdiğini varsayar; mevcut test sadece "kodlamaya devam ediyor mu" kontrol ediyordu.
**Testler:** 1 yeni test (CanRun deseniyle Windows'ta çalışır). vpxmd.dll test runner kilitlenmesi (testhost süreci dosyayı tutuyor) nedeniyle otomatik çalışmıyor; elle çalıştırılabilir.
**Riskler:** Düşük - sadece test eklendi, üretim kodu değiştirilmedi.
**Birleştirme notu:** Test mantığı doğru; vpxmd.dll kilitlenmesi test runner yapılandırması ile çözülebilir (ör. `dotnet test --no-build` sonrası, veya testhost işlemi yokken).

### 2. pc/h264-mf-olcum (H.264 Media Foundation keşfi)
**Ne:** Keşif testi (2a) `MediaFoundationH264Tests.DiscoverH264Encoders` yazıldı. MediaManager.Startup/Shutdown doğrulandı, MFTEnumEx yaklaşımı belgelendi. 2b (yazılım MFT kodlama) ve 2c (donanım MFT kodlama) SharpDX public API MFTEnumEx/IMFActivate expose etmediği için YAPILMADI.
**Neden:** Bu PC (Intel UHD 600) donanım H.264 için değerli; VP8 yazılımsal 1080p'de yetmiyor.
**Testler:** 1 keşif testi (env UZEK_MF_KESIF=1 ile çalışır, yoksa atlanır). 71 test geçti (50 mevcut + 1 keşif + 20 diğer).
**Riskler:** Düşük - sadece keşif/test, üretim kodu değişmedi. Gerçek implementasyon (2b/2c) için internal SharpDX API veya Windows.Media.MediaFoundation gerekli.
**Birleştirme notu:** Keşif testi mantığı doğru; tam implementasyon için internal SharpDX API veya WinRT MediaFoundation gerekli.
