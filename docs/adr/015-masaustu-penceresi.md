# ADR-015: Windows'ta panelin kendi penceresi ajanın exe'sinde, WebView2 ile

**Durum**: Taslak — 27 Aralık 2026
**Kod**: `apps/agent-windows/src/UzakEkran.Agent.Desktop`, `kur.ps1` ("UzakEkran Pencere" görevi), `apps/panel/src/lib/desktop.ts`, `src/hooks/useDesktop.ts`, `src/lib/outside.ts`, `GET /api/v1/panel`

---

## Bağlam

Panel bir tarayıcı sekmesidir: sekme kapanınca arama çalmaz, mesaj haber verilmez ([ADR-011](011-sohbet.md)). İstenen: bilgisayar başındaki kişi uzak bilgisayarları, sohbeti, aramaları ve toplantıları tek programdan kullansın; pencereyi kapatsa da araması çalsın.

## Kararlar

### Ajanın içinde bir pencere, Windows'un tarayıcı bileşeniyle

| | Ajanın exe'sinde WebView2 (seçilen) | Electron | Tauri | Yalnız tarayıcı (PWA + Web Push) |
|---|---|---|---|---|
| İndirme | Yok: ajanla gelir | 100 MB'ın üstünde ek program | Küçük, ama ayrı program | Yok |
| Tarayıcının güvenlik güncellemesi | Windows | Biz | Windows | Tarayıcı |
| Kurulum ve güncelleme | Var olan ([ADR-008](008-ajan-kendini-gunceller.md)) | Yeni | Yeni | Yok |
| Dil | C# (var) | JavaScript | Rust (yeni) | — |
| Kapalıyken arama | Program çalar, yanıtlanana dek | Program çalar | Program çalar | Tek bir bildirim; tarayıcı ve Google/Microsoft/Mozilla aktarıcısı ister |

`UzakEkran.Agent.exe panel` pencereyi açar. Uzak ekran, sohbet ve toplantı panelin kendisidir; ikinci bir arayüz yazılmaz. Web Push, telefon için sonradan eklenebilir.

### Pencere kapanır, sayfa sürer

```
control plane ──WebSocket──► gizli sayfa ──durum (arama, okunmamış, meşgul)──► program: zil, küçük arama penceresi, bildirim
                                        ◄──yanıtla / reddet───────────────────
```

- Çarpıya basmak pencereyi gizler, sayfa yüklü kalır. Gizli sayfanın zamanlayıcıları yavaşlar ama WebSocket mesajları beklemez.
- **Zili program çalar.** Tarayıcı, dokunulmamış sayfanın sesini kısabilir. Küçük pencere öbür programdan klavyeyi almaz, 90 saniyede kendiliğinden susar.
- Sayfa her değişiklikte durumun tamamını yollar; kaçan ya da yinelenen mesaj sorun olmaz. Sayfa giderse zil de susar.
- Toplantı ya da uzak ekran açıkken çarpı yalnız küçültür, "Çık" sorar.
- Giriş yapılmamışsa arama gelemez; program bunu bir kez haber verir.

### Pencere yönetici değildir

Ajan yönetici yetkisiyle çalışır, pencere web sayfası gösterir. Bu yüzden ayrı süreçtir ve ayrı görevle (`RunLevel Limited`) başlar. Aralarındaki tek konuşma, pencerenin hangi bilgisayarda olduğunu ajandan imzalı öğrenmesidir ([ADR-016](016-firma-ayrimi.md)); ajan yanıt vermese de pencere çalışır.

- Mikrofon, kamera, bildirim ve pano izni yalnız panelin adresine sorulmadan verilir. Başka adrese giden bağlantı varsayılan tarayıcıda açılır, program yalnız panelden gelen mesajı dinler.
- Oturum ve ayarlar `%LOCALAPPDATA%\UzakEkran` altındadır (kullanıcıya özel).
- Chromium anahtarı (`--…`) kullanılmaz: Microsoft bunları üründe önermiyor. İzinler `SetPermissionStateAsync` ile verilir. WebView2'nin kurulu sürümü bir izin türünü tanımıyorsa saklamak tarayıcıyı kapatır (158'de `LocalNetwork` böyle); yeni türler yalnız tarayıcı sorunca verilir.
- WebView2 denetimi, içinde olduğu pencerenin gizlendiğini fark etmez ve sayfa kendini görünüyor sanır (açık sohbete gelen mesaj okunmuş olurdu). Bu yüzden önce sayfanın denetimi, sonra pencere gizlenir.

### Adres elle yazılmaz

`kur.ps1` sunucunun adresini exe'nin yanına (`pencere.json`) yazar. İlk açılışta program `GET /api/v1/panel` ile o sunucunun panel adresini (`UZEK_PUBLIC_PANEL_URL`) öğrenip önerir. Http yazılırsa https adresi aranır: mikrofon ve kamera yalnız orada çalışır.

### Güncelleme

Exe ortak olduğu için ajan güncellenirken pencere kapanır ve sonunda aynı durumda (açık ya da gizli) geri gelir. Panelin yeni sürümü, pencere 10 dakikadır kapalıysa ve arama, toplantı, uzak ekran yoksa kendiliğinden yüklenir.

## Sınırlar

- Oturum açılmamışken ya da bilgisayar uykudayken arama çalmaz.
- Bir kez elle açılana kadar arka planda başlamaz (adres sorulacağı için).
- WebView2 Windows 11'de hazırdır; olmayan bilgisayarda pencere indirme bağlantısını gösterir.
- Ajan güncellemesi sırasında süren toplantı pencereyle birlikte kapanır.
- Gizli sayfa da bellek kullanır, bir tarayıcı sekmesi kadar; gerçek bilgisayarda ölçülmedi.
- Telefonda ve Linux/macOS'ta yoktur; orada panel tarayıcıdan açılır, kapalıyken bildirim gelir ([ADR-020](020-bildirimler.md)).

## Doğrulama

- Pencere, simge, arama penceresi ve zil: gerçek WinForms kodu Wine'da, sahte sayfayla.
- Gerçek WebView2: Windows CI'da, panel gibi konuşan küçük bir sayfayla (pencere hiç açılmamışken arama, izinler ve bildirim; yanıtın sayfaya ulaşması, sayfaya dokunulmadan sesin çalması; küçültülen ve kapatılan pencerenin sayfasının gizli sayılması); kurulumun görevi, kısayolu ve paketten açılması kurulum testinde.
- Panel tarafı: gerçek control plane ve LiveKit ile, gizli bir Chromium sayfasında. 21 dakika gizli kaldıktan sonra (oturum anahtarı arada yenilendi) mesaj ve arama ~50 ms'de ulaştı; yanıtlama, reddetme ve iki yönde ses çalıştı.
- Gerçek bir bilgisayarda, gerçek arama ile denenmedi.
