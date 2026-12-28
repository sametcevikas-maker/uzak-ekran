# ADR-013: Toplantı kaydını control plane, odaya giren gizli bir dinleyiciyle alır

**Durum**: Taslak — 27 Aralık 2026
**Kod**: `apps/control-plane/internal/recorder`, `internal/meetings/recordings.go`, `internal/links`, `apps/panel/src/hooks/useMeetingRecording.ts`, `src/lib/meetingRecordings.ts`, `src/components/meeting/MeetingRecordings.tsx`, `src/components/RecordingPlayer.tsx`

---

## Bağlam

İstenen: toplantılar ([ADR-010](010-toplanti.md)) ve aramalar ([ADR-011](011-sohbet.md)) kaydedilsin, sonra panelde (telefonda da) izlensin. Oturum kaydı ([ADR-009](009-oturum-kaydi.md)) uzak bilgisayarda durur; toplantının böyle bir bilgisayarı yoktur.

## Kararlar

### Hazır kayıt servisi değil, control plane'in içinde bir kaydedici

| | Kendi kaydedicimiz (seçilen) | LiveKit Egress | Yöneticinin tarayıcısı (`MediaRecorder`) |
|---|---|---|---|
| Ek servis | Yok | Egress (başsız Chrome) ve Redis | Yok |
| İşlemci | Görüntü yeniden kodlanmaz; yalnız ses karıştırılır | Sayfayı çizer ve yeniden kodlar | Kaydeden kişinin bilgisayarında kodlanır |
| Görüntü | Aynı anda bir kişi ya da ekran | Herkes yan yana | Ne çizilirse |
| Sekme kapanınca | Sürer | Sürer | Kayıt kaybolur |
| Telefondan başlatma | Olur | Olur | Olmaz ya da güvenilmez |

Bedeli: LiveKit'in sinyal protokolünün gereken kısmı (`signal.go`) ve WebM yazıcısı (`webm.go`) bizim. İkisi de Pion (WebRTC, Opus) üzerinde ve saf Go: imajda cgo ya da ffmpeg yok.

### Kaydedilen: önemli olan görüntü, herkesin sesi

```
LiveKit ──VP8 (olduğu gibi)──► yönetmen: paylaşılan ekran > konuşanın kamerası ──┐
        ──Opus (herkes)──────► çöz, topla, sınırla, tek ses olarak kodla ────────┴─► <kimlik>.webm
```

- Paylaşılan ekran ya da bilgisayar varsa o, yoksa konuşanın kamerası görünür. Konuşan 1,5 saniye konuşunca değişir, görüntü en az 3 saniye kalır; öksürük kesme yaptırmaz. Kamera yoksa "görüntü yok" karesi yazılır.
- Kaydedici yalnız göstereceği görüntüyü ister; öbürleri ona gönderilmez.
- Değişim anları (kim konuşuyor, ne paylaşıldı) kaydın yanında durur; oynatıcı bunları bölüm olarak gösterir.
- Kaydedicinin bağlantısı koparsa bir dakika boyunca yeniden bağlanır.

### Kayıt sürerken herkes bunu görür

Kaydedici LiveKit'e `recorder` izniyle girer. LiveKit bunu odadaki herkese kendisi bildirir (`isRecording`): panel "Kaydediliyor" yazar, başladığında ve sonradan girenlere uyarı gösterir. Bilgi panelin mesajıyla değil sunucuyla geldiği için gizlice kayıt alınamaz. Kaydedicinin kendisi katılanlarda ve kişi sayısında görünmez.

### Kim başlatır, kim izler

| | Toplantı | Arama |
|---|---|---|
| Başlatır, durdurur | Açan ve yönetici, toplantının içindeyken | Aramadaki herkes |
| İzler, indirir | Çağrılanlar ve girenler; açan; yönetici | Aramadakiler (yönetici göremez) |
| Siler | Açan ve yönetici | Aramadakiler |

Çıkarılan kişi süren kaydı izleyemez. Kayıt toplantıdan ayrı durur: toplantı silinince kaydı kalır.

Kayıt, yapıldığı andaki firmanındır: "yönetici" o firmanın yöneticisidir, açan kişi sonradan başka firmaya geçse de. Kendi üye olan birinin firması silinince kayıtları da silinir.

### Dosyalar ve sınırlar

- `meeting-recordings/` klasöründe (`uzek.db`'nin yanında) kayıt başına iki dosya: `<kimlik>.webm` ve `<kimlik>.json` (başlık, izleyebilecekler, süre, bölümler). Veritabanı şeması değişmez, önceki sürüme dönülebilir; o sürüm klasörü görmez.
- Yazılırken de geçerli bir WebM'dir. Control plane kayıt ortasında kapanırsa açılışta dosya tamamlanır ve "yarıda kesildi" olarak listelenir.
- Kayıt şu durumlarda biter: durdurulunca, toplantı bitince, odada 10 saniye kimse kalmayınca, 8 saatte, diskte 2 GB'tan az yer kalınca.
- `<video>` başlık gönderemediği için dosya, sohbet dosyaları gibi süreli imzalı adresle açılır (`internal/links`).

## Sınırlar

- Herkesin yan yana göründüğü bir kayıt yoktur. Yazışma ve tepkiler videoya girmez; yazışma Toplantılar sayfasından okunur.
- Kayıtlar kendiliğinden silinmez ve şifrelenmez; sunucudaki dosyayı okuyabilen izleyebilir.
- Görüntü VP8 olmalı (panel öyle gönderir). Video, kişi değişince boyut değiştirir; oynatıcılar bunu ölçekler.
- WebM, iPhone'da iOS 17.4 ya da yenisini ister.
- Yazıya dökme ve özet yoktur.

## Doğrulama

Gerçek LiveKit 1.14.1, control plane ve panelle konteynerde: kayıt başlatma, herkeste görünen uyarı, sonradan giren, durdurma, izleme (ses dahil), bölümler, indirme, silme, telefon boyutu. Birim testleri: ses karıştırma, kayıp ve sırası bozuk paket, konuşan seçimi, yarıda kesilen dosyanın tamamlanması. Kamera ve mikrofon sahteydi; gerçek telefonda ve uzun bir toplantıda denenmedi.
