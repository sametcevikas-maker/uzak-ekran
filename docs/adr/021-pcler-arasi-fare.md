# ADR-021: Fare ve klavye ekran kenarından öbür bilgisayara geçer (KVM)

**Durum**: Kabul edildi — 28 Aralık 2026
**Kod**: `apps/control-plane/internal/kvm`, `UzakEkran.Agent.Synergy`, `UzakEkran.Agent.Network/KvmLinks.cs`, `apps/panel/src/components/KvmView.tsx`

---

## Bağlam

Yan yana duran bilgisayarları tek fare ve klavyeyle kullanmak: imleç bir ekranın kenarını geçince öbür bilgisayarda devam eder, klavye de onu izler. Faz 3'te yazılan parça (`SynergyManager`) bunu yapmıyordu:

- Ajan geçişi kendi panel bağlantısına yazıyordu, panel öbür ajana aktarmıyordu. Fare aynı bilgisayarın öbür kenarına zıplıyordu.
- İmlecin yeri 16 ms'de bir soruluyordu; yerel fare ve klavye tutulmadığı için aynı tuş iki bilgisayarda birden çalışırdı.
- Düzen ancak panelden iki bilgisayara da bağlıyken gönderilebiliyordu ve o tarayıcıda duruyordu.

O kod (`packages/synergy` ve paneldeki karşılığıyla birlikte) kaldırıldı, yerine aşağıdaki yazıldı.

## Kararlar

### Fareyi tutan bilgisayar her şeye karar verir

```
fare/klavye ─► kanca (WH_MOUSE_LL, WH_KEYBOARD_LL) ─► KvmController ─► bağlantı ─► öbür ajan ─► SendInput
```

- Kanca yalnız bilgisayarın masada komşusu varsa kurulur. İmleç komşunun ekranındayken fare ve klavye olayları Windows'a hiç verilmez, öbür bilgisayara gider.
- İmlecin öbür ekrandaki yerini fareyi tutan bilgisayar hesaplar: öbür ajan ekranlarının boyutunu bildirir, konum mutlak gider. Kaybolan bir hareket paketini sonraki düzeltir.
- Geçmek için kenara 12 piksel daha itmek gerekir; köşelerin 24 pikselinde geçilmez. Yoksa kapat düğmesine ya da kaydırma çubuğuna giden fare öbür bilgisayara kaçar.
- Fare düğmesi basılıyken (sürüklerken) geçilmez.
- Yalnız gerçek fare ve klavye sayılır. Uzak ekrandan gelen girdi komşu bilgisayara geçmez.
- Konum kenar boyunca oranla taşınır: 1080 satırlık ekranın ortası 1440 satırlığın ortasına gelir, kenarda geçilmeyen yer kalmaz.
- Tuşlar tarama koduyla gider, harfe karşıdaki klavye düzeni çevirir. Ses ve medya tuşları yerelde kalır.
- `Ctrl+Alt+Shift+M` geçişi o bilgisayarda durdurur, imleç öbür taraftaysa geri getirir; yeniden basınca açar.

Ekranı kilitli ya da yönetici sorusu (UAC) açık bilgisayara geçilmez: Windows oraya girdi yollatmaz. Geçildikten sonra kilitlenirse, bağlantı koparsa ya da 3 saniye ses gelmezse imleç kendi bilgisayarına döner ve öbür tarafta basılı kalan tuşlar bırakılır.

Susan bilgisayarla bağlantı kapatılmaz, 10 saniye beklenir. İlk sürüm 1,5 saniyede kapatıp yeniden kuruyordu; biri Wi-Fi'da olan iki gerçek PC arasında bu 18 dakikada 6 kez oldu ve her biri fareyi 2-3 saniye daha geri getirmedi. Ses gelince ajanın günlüğüne kaç milisaniye sustuğu ve kaç paketin kaybolduğu yazılır: hiç kaybolmadıysa yol ya da bilgisayarlardan biri yalnız duraklamıştır.

### Bilgisayarlar doğrudan konuşur, sunucu yalnız buluşturur

İki ajan arasında kendi WebRTC bağlantısı kurulur (panel oturumundan ayrı). Olaylar **veri kanalından değil, SRTP ile şifrelenen bir RTP izinden** gider.

| Yol (aynı makinede, SIPSorcery 10.0.17) | Ortanca | %95 | En çok |
|---|---|---|---|
| WebRTC veri kanalı (SCTP) | 12,8 ms | 24 ms | 25 ms |
| RTP izi (SRTP) | 0,2 ms | 0,4 ms | 18 ms |

SIPSorcery'nin SCTP göndericisi paketleri 25 ms'de bir yolluyor ve kaybolan paketi en erken 1 saniye sonra yineliyor: fare saniyede 40 kez kıpırdar, Wi-Fi'de bir kayıpta donardı. RTP'nin eksiği güvencedir, onu `EventStream` ekler: tuş, düğme ve geçiş olayları sıra numarası taşır, onaylanana kadar her pakette yinelenir ve sırayla uygulanır. Hareketin yalnız sonuncusu önemlidir, yinelenmez.

Değerlendirilen ve seçilmeyen yollar:

- **Sunucu üzerinden aktarma**: her zaman çalışır ama her hareket iki kez ağdan geçer; kiralık sunucuyla 40-100 ms olur. Doğrudan yol bulunamazsa özellik çalışmaz, yavaş çalışmaz.
- **Kendi UDP protokolümüz**: şifreleme, anahtar değişimi ve NAT delmeyi yeniden yazmak gerekirdi.
- **Mesh ağı üzerinden**: mesh her bilgisayarda kurulu değil. Kuruluysa ICE onun adresini de dener.

### Kimin yanında kimin durduğu bilgisayarların bilgisidir

Düzen sunucuda, `settings` tablosunun `kvm_desks` satırında bilgisayar başına durur; hesaba ait değildir. Aynı bilgisayarları kullanan iki hesap aynı masayı görür ve değiştirir. Tablo eklenmedi: önceki sürüme dönülürse satır yok sayılır.

- `PUT /api/v1/kvm` yalnız çağıranın kullanabildiği (`MayUse`) bilgisayarları değiştirir; göremediği bilgisayarlar olduğu gibi kalır, yalnız onunkilere bakan komşulukları kalkar. Kimlikle (ID) verilen izin yetmez.
- Komşular aynı firmadan olmalıdır. Başka firmaya taşınan ya da silinen bilgisayar masadan kalkar.
- Ajan bağlanınca `kvm-info` ile ekranlarını bildirir, sunucu ona `kvm-desk` ile kendi masasını yollar: komşu zinciriyle ulaşılan bilgisayarlar ve hangilerinin bağlı olduğu. `kvm-info` yollamayan (eski) ajana hiçbir şey gitmez, panel güncellenmesi gerektiğini yazar.
- Bilgisayardan bilgisayara sinyal ADR-016'da kapatılmıştı. Yalnız `kvm-signal` için, yalnız aynı masadaki açık bilgisayarlar arasında açılır; her iletide yeniden denetlenir. Bu ileti ekran oturumu başlatamaz: ajan onu ayrı bir bağlantıya verir.

Masa kapatılınca ya da bilgisayar masadan çıkınca ajanlar bağlantıyı kendileri kapatır; olaylar sunucudan geçmediği için sinyali kesmek yetmez.

### Kopyalanan şey masadaki bütün bilgisayarlara gider

28 Aralık'ta iki gerçek bilgisayarla ilk denemede eksikliği hissedildi: `Ctrl+C` bir bilgisayarda, `Ctrl+V` öbüründe yapılıyor.

- Panelin ortak panosunu taşıyan `ClipboardSyncService` ve iletileri olduğu gibi kullanılır; `KvmLinks` onları bağlantının **veri kanalından** yollar. Yukarıdaki 25 ms burada önemsizdir ve büyük bir resim fareyi bekletmez: 1 MB resim giderken farenin gecikmesi değişmedi (ortanca 1,4 ms).
- Kopyalar kopyalamadan hemen sonra gider, geçişi beklemez: geçince yapıştırılan şey hazır olmalıdır. Yazı ~0,2 saniyede, 1 MB resim ~4 saniyede varır (SIPSorcery 10.0.17'nin SCTP göndericisi saniyede ~250 KB'ı aşmıyor).
- En yeni kopya kazanır. Resim yoldayken yeni bir şey kopyalanırsa kalanı gönderilmez; öbür bilgisayarda bir şey kopyalanırsa yarım gelen resim atılır.
- Alan bilgisayar aldığını kimseye aktarmaz, kopyalayan herkese kendisi yollar. Panelden gelen kopya da masaya geçmez.
- Parola yöneticilerinin gizli işaretlediği kopyalar gönderilmez. `Ctrl+Alt+Shift+M` ile geçişi durduran bilgisayar pano da almaz ve vermez. `Agent:Clipboard:Enabled` kapalıysa hiçbiri çalışmaz.
- Eski sürümle uyumludur: kanal açmayan ya da onu tanımayan ajanla fare çalışır, pano geçmez.

## Sınırlar

- Bir bilgisayarın başındaki kişi, masadaki öbür bilgisayarları da kullanır. Panelde bunun için ayrı onay yoktur: iki bilgisayarı da kullanabilen biri onları yan yana koymuştur.
- Doğrudan yol gerekir (aynı ağ, Tailscale ya da mesh). Panel oturumlarının TURN sunucusu ajanlar arasında kullanılmaz.
- Ajan yönetici olarak çalışmıyorsa, yönetici olarak açılmış bir pencere öndeyken Windows kancaya haber vermez. `kur.ps1` ile kurulan ajan yönetici olarak çalışır.
- `Ctrl+Alt+Del` hep fareyi tutan bilgisayarda çalışır, Windows onu kancaya vermez. `Win+L` için de aynısını bekliyoruz, gerçek PC'de denenmedi.
- Windows Uzak Masaüstü ile açılmış oturumda geçiş çalışmaz; o oturumun faresi zaten başka bir bilgisayardan gelir.
- Bir ekranın her kenarında tek komşu olur. Aynı kenara iki bilgisayar konursa kenarı uzun olan kazanır, öbürüne onun üzerinden geçilir; hiçbir yerden ulaşılamayan bilgisayarı sayfa yazar.
- Ham fare hareketi okuyan oyunlar mutlak konumu beklemez; onlarda öbür bilgisayardan oynamak düzgün çalışmayabilir.
- Kopyalanan dosyalar öbür bilgisayara geçmez, yalnız yazı (HTML ve RTF ile) ve resim. Bağlantı yokken kopyalanan şey bağlanınca gönderilmez, yeniden kopyalamak yeter.
