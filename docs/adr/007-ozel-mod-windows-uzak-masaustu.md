# ADR-007: Özel mod, Windows Uzak Masaüstü üzerinden

**Durum**: Kabul edildi — 23 Aralık 2026 (yöntem: kullanıcı kararı)
**Kod**: `apps/control-plane/internal/desktop`, `apps/panel/src/components/PrivateDesktop.tsx` ve `PrivateScreen.tsx`, `apps/panel/src/lib/private*.ts`, `apps/agent-windows/src/UzakEkran.Agent.Network/RemoteDesktop.cs`

---

## Bağlam

Normal bağlantı bilgisayarın kendi ekranını yakalar: başındaki kişi her şeyi görür, fareyi ve klavyeyi kullanabilir. Ajan kullanıcının oturumunda çalıştığı için Windows giriş ekranındaki bir bilgisayara da bağlanılamaz.

İstenen, bağlanırken seçilen ikinci bir mod:

- Bilgisayarın kendi ekranı açılış (kilit) ekranında kalsın; başındaki kişi izleyemesin, karışamasın.
- Bilgisayar giriş ekranındayken de bağlanılsın.
- Normal bağlantı hiç değişmesin.

## Seçenekler

| | Windows Uzak Masaüstü | Kendi ekran karartmamız |
|---|---|---|
| Karşı ekran | Windows'un kendi kilit ekranı | Üstte siyah pencere ya da sanal ekran; hata olursa görüntü açığa çıkar |
| Başındaki kişinin klavye/faresi | Kilit ekranına gider, parola ister | `BlockInput`: Ctrl+Alt+Del kaldırır, ajan çökerse açılır |
| Giriş ekranında bağlanma | Var | SYSTEM servisi, güvenli masaüstünü yakalama ve kimlik bilgisi sağlayıcısı yazmak gerekir |
| Windows Home | **Yok** | Olurdu |
| Görüntü | Sunucudan geçer, normal moddan daha az akıcı (sonradan: [ajan varsa normal modun videosu](#akıcı-görüntü-normal-modun-videosu)) | Normal modla aynı |

**Karar:** Windows Uzak Masaüstü (RDP). Gizliliği ve kilidi Windows sağlar; yanlış yapılırsa ekranı açığa çıkaracak bir parçayı biz yazmayız.

## Mimari

```
tarayıcı ──WebSocket (Guacamole)──► control plane ──TCP──► guacd ──RDP (NLA)──► Windows
   ▲                                                                                │
   └──────────── WebRTC (H.264), varsa: ajanın aynı oturumdan yakaladığı görüntü ───┘
```

- Tarayıcı RDP konuşamaz. [Apache Guacamole](https://guacamole.apache.org/)'nin `guacd` vekili RDP'yi tarayıcının çizebildiği bir protokole çevirir; panel `guacamole-common-js` ile çizer. Guacamole'nin Java web uygulaması kullanılmaz: onun yaptığı el sıkışma ve tünel control plane'dedir, böylece tek giriş ve tek yetki denetimi kalır.
- Oturumu açan, kilidi tutan ve girdiyi taşıyan yol RDP'dir; ajan gerekmez. Bu yüzden ajanın çalışmadığı giriş ekranında da bağlanılır. Ajan varsa yalnız görüntüyü iyileştirir ([Akıcı görüntü](#akıcı-görüntü-normal-modun-videosu)).

### Bağlantı

1. Panel `POST /api/v1/nodes/:id/desktop/sessions` ile Windows kullanıcısını ve parolasını gövdede gönderir.
2. Sunucu bilgisayarın adreslerini dener ve **30 saniyelik, tek kullanımlık bilet** verir.
3. Panel tüneli biletle açar: `GET /api/v1/desktop/tunnel?ticket=…`. Parola adreste ve logda görünmez; tarayıcı WebSocket'e başlık ekleyemediği için bilet gerekir.
4. Sunucu guacd ile el sıkışır, parolayı ona verir ve sonra iki yönü olduğu gibi aktarır.

### Bilgisayarın adresi

Ajan her bağlantısında `desktop-info` gönderir: Uzak Masaüstü açık mı, Windows sürümü destekliyor mu, port ve adresler (Tailscale önce; ağ geçidi olmayan sanal ağlar atlanır). Yalnız okur, **Uzak Masaüstü'nü ajan açmaz**. Bilgi düğüm kaydında (SQLite `metadata`) kalır; giriş ekranındaki, ajanı çalışmayan bilgisayar da bununla bulunur. Panelden elle adres de yazılabilir (`PUT /nodes/:id/desktop`).

### Oturumun sonu

- Panel oturum kapanırken **Kilitli bırak** ile **Normal bağlantıya geç** arasında seçtirir.
- **Kilitli bırak** ya da bağlantının kopması: Windows oturumu açık ama bağlantısız kalır, bilgisayar **kilitli kalır**. Programlar çalışmaya devam eder.
- Ajan o oturumda çalıştığı için, biri bilgisayarda oturum açana kadar normal mod görüntü alamaz. Ajan bunu `input` kanalından bildirir (`0x31`, ekran var mı, oturum Uzak Masaüstü'nde mi); panel yerine geçen desen yerine "Bilgisayarın ekranı kilitli" der ve **Özel bağlan** düğmesini gösterir. **Normal bağlantıya geç** bunun içindir: sunucu ajana `desktop-release` gönderir, ajan oturumu `tscon <oturum> /dest:console` ile ekrana geri verir. Ekran o anda **kilitsiz** açılır; panel önce bunu söyleyip onay ister. Ajan sonucu `tscon`'un kapanmasından değil oturumun ekrana geçmesinden anlar: sahada `tscon` ekran geri geldikten sonra birkaç saniye daha çalıştı ve başarılı bir geri verme hata sayıldı.

## Güvenlik

| Risk | Önlem |
|------|-------|
| guacd'de kimlik doğrulama yok; ulaşan herkes ağdaki her yere bağlantı açtırabilir | Portu yayınlanmaz, yalnız control plane'in bulunduğu ayrı bir Docker ağındadır (`guacd-network`), yetkileri düşürülmüştür |
| Windows'un RDP sertifikası kendinden imzalı, doğrulanamaz (`ignore-cert`) | NLA zorunlu: parola gönderilmeden önce iki taraf birbirini parolayı bildiğini kanıtlayarak, sertifikaya bağlı biçimde doğrular (CredSSP). `security: any` bu korumayı kaldırır |
| Panel üzerinden rastgele adrese bağlanma | Hedef istekten değil düğüm kaydından gelir; adresi yalnız panel kullanıcısı ya da imzayla kayıtlı ajan yazar. Döngü (elle yazılan hariç), çok noktaya yayın ve link-local adresler ajandan kabul edilmez |
| Parolanın sızması | Veritabanına, loga, adrese yazılmaz; bilet kullanılınca ya da süresi dolunca bellekten düşer. Tarayıcı yalnız kullanıcı adını hatırlar |
| Ekranın yanlışlıkla kilitsiz açılması | Sunucu `desktop-release`'i yalnız o kullanıcının açık özel oturumu varken gönderir; ajan da oturumunun o anda gerçekten Uzak Masaüstü'nde açık olduğuna bakar. Bağlantısız (kilitli) oturum asla ekrana verilmez |
| Panel http ile açılıyor | Tailscale dışında kullanılmamalı: parola tarayıcıdan sunucuya bu bağlantıyla gider. İnternete açılacaksa önce TLS gerekir |

## Akıcı görüntü: normal modun videosu

guacd'nin görüntüsü işlemcide, tek çekirdekte resim resim sıkıştırılır ve sunucudan geçer. Oysa ajan, özel mod kendi Windows oturumunu devraldığında o oturumun ekranını yakalayabilir (sahada 1280×720'de 30 fps ölçüldü). Panel bu yüzden özel oturum açılınca arkada normal modun WebRTC bağlantısını da kurar ve videosunu guacd'nin resminin **üstüne** koyar. Fare, klavye, ses ve pano RDP'den gider.

- Video yalnız ajan `0x31 1 1` bildirirken görünür: ekranı yakalayabiliyor **ve** oturumu o anda Uzak Masaüstü'nde açık. Giriş ekranında, yönetici izni penceresinde (UAC), bağlantı koptuğunda ya da eski ajanda alttaki guacd resmi kalır. 20 saniye sonra ajan hâlâ bu oturumda değilse bağlantı kapatılır, boşuna yakalamasın.
- Video görünürken panel guacd'nin her resmini 500 ms geç onaylar. guacd bunu yavaş istemci sayıp hızını düşürür. Konteynerde aynı videoyla: 63 → 4 güncelleme/sn, 30,7 → 0,7 Mbps, guacd %75 → %32 çekirdek. Video gidince onaylar hemen gönderilir, resim kaldığı yerden sürer.
- Fare imlecini tarayıcı çizer; ajan bu sırada kareye imleç koymaz.
- **Normal bağlantıya geç** açık bağlantıyı devralır, yeniden kurmaz.
- Ajanın video sınırı (ör. 720p) burada da geçerlidir; daha büyük masaüstünde yazılar guacd'nin resminden yumuşak görünür. Araç çubuğundaki **Akıcı görüntü** düğmesi bunun için kapatılabilir.
- Yetki normal modla aynıdır: videoyu, o bilgisayara normal bağlanabilen panel kullanıcısı alır.

## guacd'nin resmi: JPEG, WebP değil

guacd her görüntü güncellemesini tek çekirdekte sıkıştırır; hangi biçimi kullanacağını panelin desteklediğini söylediği listeden seçer. Aynı videoyu (1280×720 oturumda 960×540, xrdp) konteynerde ölçtük:

| Panelin listesi | Güncelleme/sn | Güncelleme başına guacd | Hat |
|---|---|---|---|
| WebP, JPEG, PNG | 27 | 37 ms | 12,9 Mbps |
| **JPEG, PNG** | **53** | **17 ms** | 28,6 Mbps |

Bu yüzden panel WebP istemez. Güncelleme başına veri yaklaşık %15 artar; hat yetmezse guacd kendisi yavaşlar. guacd'nin H.264 yolu yoktur.

## Açılış süresi

Sahada dört oturumda guacd'nin bağlanmasından Windows'un oturumu devretmesine kadar 3,7-6,7 saniye geçti; bunun sunucu ve guacd payı 10-15 ms'dir. Süre Windows'un işidir: parola denetimi, geçici oturum, asıl oturumun devri. Ajan ekranı kaybettikten sonraki 15 saniye boyunca yarım saniyede bir (sonra 3 saniyede bir) yeniden dener, böylece video devirden hemen sonra gelir.

Ajan izleyen yokken ekranı saniyede 30 kez değil **bir kez** kopyalar.

## guacd sürümü: 1.5.5

1.6.0'da imleç katmanı bir kare gönderilmeden serbest bırakılırsa `guac_display_remove_layer` içindeki denetim süreci durdurur ve oturum düşer ([GUACAMOLE-2321](http://www.mail-archive.com/issues@guacamole.apache.org/msg12675.html), [GUACAMOLE-2118](https://issues.apache.org/jira/browse/GUACAMOLE-2118)). Test düzenimizde imleç her değiştiğinde oluyordu; 1.5.5'te olmuyor. Docker Hub'da düzeltilmiş bir sürüm henüz yok (23 Aralık 2026). Yükseltmeden önce imlecin sık değiştiği bir oturumla deneyin.

## Sınırlar

- **Windows Home** uzak masaüstü bağlantısı kabul etmez; panel bunu söyler.
- Windows **PIN** kabul etmez, hesabın parolası gerekir. Microsoft hesabı "parolasız" ise ya da Ayarlar'da "yalnız Windows Hello" açıksa parola ile giriş çalışmayabilir.
- Bilgisayar yeniden başlayıp giriş ekranında beklerken ona ulaşılabilmesi için ağ oturum açılmadan gelmelidir. Tailscale'de bunun adı "unattended"dır ve kapalı gelir.
- Sunucunun kendisi giriş ekranında bekliyorsa (Docker Desktop oturum açılınca başlar) panel de açılmaz.
- Dosya aktarımı normal moddadır; özel modda yalnız metin panosu ve ses vardır.
- Aynı Windows hesabıyla bilgisayarın başında oturum açılırsa oturum oraya geçer ve özel bağlantı kapanır. Bunun için parola ya da PIN gerekir.

## Doğrulama

- Sunucu: sahte guacd ile el sıkışma, tek kullanımlık bilet, yetki, adres seçimi, geri verme (`internal/desktop/desktop_test.go`).
- Panel: anahtar ve pano sırası, oturum sonu, moddan çıkış (`src/__tests__/private`).
- Uçtan uca (konteyner): gerçek guacd 1.5.5, NLA isteyen FreeRDP sunucusu ve xrdp ile Chromium'dan giriş, yanlış parola, fare, Türkçe Q klavye, iki yönlü metin panosu, pencereyle yeniden boyutlandırma ve telefon görünümü. Tuşa basınca görüntünün değişmesi ortanca 38 ms (aynı makinede, ağ gecikmesi yok).
- Sahada (Windows 11 Pro, telefondan): Microsoft hesabının parolasıyla giriş, `tscon` ile ekranın geri verilmesi ve özel oturumda donanım H.264 videosu çalıştı. Hareketli görüntüde 28-30 fps, kodlama 14-17 ms; normal modla aynı düzeyde. Oturum açıldıktan 11 ve 21 saniye sonra ajanın ekranı hazırdı, o ana kadar guacd'nin görüntüsü vardı.
- **Denenmedi:** giriş ekranından bağlanma.
