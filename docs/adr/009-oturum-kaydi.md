# ADR-009: Oturum kaydı izleyiciye giden akıştan yazılır

**Durum**: Taslak — 26 Aralık 2026
**Kod**: `apps/agent-windows/src/UzakEkran.Agent.Recording`, `UzakEkran.Agent.Network/RecordingMessages.cs` ve `RecordingRequests.cs`, `apps/control-plane/internal/recordings`, `apps/panel/src/lib/recordings.ts`, `RecordingsPanel.tsx`, `RecordingIndicator.tsx`

---

## Bağlam

İstenen (yol haritası 5.1): uzak oturum panelden kaydedilsin, durdurulsun ve kayıt panelde, telefonda da izlenebilsin. Kayıt yalnız kullanıcı başlatınca çalışsın ve sürdüğü ekranda görünsün.

Ajanda 11 Aralık'tan kalan kayıt kodu görüntüyü `ffmpeg.exe`'ye veriyordu. Pakette ffmpeg olmadığı için hata veriyordu ve panelden başlatacak bir yol yoktu.

## Kararlar

### ffmpeg yok: kodlanmış akış doğrudan dosyaya yazılır

| | Var olan akışı yazmak (seçilen) | ffmpeg'i pakete eklemek |
|---|---|---|
| İşlemci | Ek kodlama yok; kareler yalnız kopyalanır | Akışı kopyalatmak da yeter, ama ayrı süreç ve boru ister |
| Paket | Büyümez | On megabaytlarca büyür, GPL/LGPL yükümlülüğü ve güncellemesi gelir |
| Kaliteyi belirleyen | İzleyicinin gördüğü görüntü | Aynı |
| Bakım | MP4 ve WebM kabını kendimiz yazıyoruz (~700 satır, testli) | Dış program: süreç yönetimi, sürüm takibi |

Görüntü zaten kodlanmış olduğundan gereken tek şey onu bir kaba koymaktı: H.264 → **MP4**, VP8 → **WebM**. En zayıf bilgisayar (Celeron) ikinci bir kodlamayı kaldıramaz.

- Kareler `.mp4.part` / `.webm.part` dosyasına, dizin `.idx` dosyasına yazılır; kayıt bitince kap tamamlanır. Ajan çökerse ya da elektrik giderse dosyayı bir sonraki açılışta tamamlar.
- Kayıt tam bir kareyle başlar; ajan başlatınca hemen ister.
- Panelden başka ekran seçilince ya da çözünürlük değişince aynı dosya sürer. Kodlayıcı değişirse (H.264 ↔ VP8) ikinci bir dosya başlar.
- Dosya yazımı ayrı bir iş parçacığındadır. Disk yetişemez ve 64 MB birikirse kayıt "yazılamadı" diye biter; canlı görüntü beklemez.

### Ne zaman kaydeder

- Yalnız paneldeki düğmeyle başlar. Ayarla ya da kendiliğinden başlatma **yoktur**.
- Sürerken panelde kırmızı işaret ve süre görünür: telefonda üst çubuk gizliyken de, özel modda da.
- İzleyicinin gördüğü akış yazıldığından kimse bağlı değilken görüntü yoktur. Bağlantı koparsa kayıt bekler, o süre dosyaya girmez; 2 dakikada dönülmezse biter. Sayfayı yenilemek kaydı bitirmez. Bağlantı penceresini kapatmak **hemen** bitirir.
- Diskte 2 GB'tan az yer kalınca biter. Eski kayıtlar kendiliğinden silinmez.

### Kayıt alındığı bilgisayarda kalır

`C:\ProgramData\UzakEkran\Recordings` (`Agent:Recording:RecordingDirectory`); klasörü ajanın hesabı, SYSTEM ve yöneticiler okur. Sunucuda kopya tutulmaz: sunucunun diski dolmaz, ekran görüntüsü ikinci bir yerde birikmez. Karşılığında izlemek için o bilgisayarın açık olması gerekir; saklamak isteyen indirir.

```
tarayıcı ──GET (Range)──► control plane ──WS recording-request {id, offset, length}──► ajan
         ◄────video─────                ◄──────POST /recordings/answers/{id}──────────
```

Sunucu dosyayı ajandan 256 KB'tan 2 MB'a büyüyen parçalarla ister ve tarayıcıya aralıklı (Range) yanıt olarak verir; dosyanın tamamı sunucuya inmeden herhangi bir ana atlanabilir.

Video tarayıcıya panelin sunucusundan değil **doğrudan control plane'den** gider (sinyal bağlantısı gibi). Next.js'in ara sunucusu 30 saniye veri akmayan aktarımı tarayıcıya bildirmeden bırakıyor; duraklatılan video bir daha ilerlemiyordu.

## Güvenlik

- Listelemek, silmek ve bağlantı almak panel girişi ister. `<video>` başlık gönderemediği için oynatıcı, sunucunun verdiği rastgele (256 bit) bir bağlantıyı kullanır: yalnız bir kaydı okutur, son kullanımdan 2 saat sonra ya da sunucu yeniden başlayınca geçersiz olur. Süresi içinde bağlantıyı bilen girişsiz izleyebilir.
- `recording-request` yalnız sunucudan gelir: sunucu ajanlar arasında bu türü aktarmaz. Yanıtı yalnız istenen ajan verebilir.
- Kayıt kimliği yalnız `yyyyMMdd-HHmmss` biçimindedir; ajan başka adı dosya yoluna çevirmez.
- Kayıtta ekranda görünen her şey vardır. Klavye ve fare kaydedilmez.

## Sınırlar

- **Ses yok**: ses Opus olarak gidiyor, iPhone MP4 içinde Opus çalmıyor. Gerekirse AAC izi eklenir.
- Uzak bilgisayarın **kendi ekranında** kayıt işareti çıkmaz; işaret paneldedir.
- VP8 ile alınan kayıt WebM'dir: iPhone'da Safari 17.4 ya da yenisi ister. Donanım kodlayıcısı olan bilgisayarlarda kayıt H.264 MP4'tür.
- Fare imleci yalnız ajan onu görüntüye çiziyorsa kayıtta vardır (`Agent:Capture:CursorCapture`, varsayılan açık).
- Özel modda yalnız **Akıcı görüntü** açıkken kaydedilir; Windows Uzak Masaüstü'nün kendi görüntüsü ajandan geçmez.
- Gerçek Windows bilgisayarında ve gerçek iPhone'da denenmedi. Konteynerde gerçek ajan kitaplığı, control plane, panel ve Chromium ile (telefon öykünmesi dahil) uçtan uca denendi.
