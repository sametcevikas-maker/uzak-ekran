# Tailscale 1.104.5 Statik İnceleme Raporu

- **Tarih:** 2026-11-28
- **Araçlar:** REA 6.10.1, Windows PowerShell
- **Hedef:** `C:\Program Files\Tailscale`
- **Kapsam:** Kurulu PE dosyalarının kimlik, Go build meta verisi, import/export, sertifika ve hardening incelemesi
- **Tür:** Statik analiz; hedef çalıştırılmadı, ağ trafiği izlenmedi ve fonksiyon düzeyinde decompile yapılmadı

## 1. Yönetici Özeti

- Sistemde **Tailscale 1.104.5** kurulu. Üç ana bileşen de imzalı, 64 bit PE32+ dosyaları.
- Dosya sürüm metadatası: `1.104.5-t788384763-gd9218e278`.
- Üç bileşen de **Go 1.27.3** ile derlenmiş.
- `tailscaled.exe`, **LocalSystem** hesabıyla otomatik başlayan ve çalışan `Tailscale` servisidir.
- `tailscale-ipn.exe` GUI süreci inceleme anında çalışıyordu.
- Üç dosyanın Windows Authenticode doğrulaması **Valid** sonucu verdi; imzalayan **Tailscale Inc.**, sertifika otoritesi **DigiCert**.
- ASLR/dynamic base, high-entropy VA ve NX bayrakları etkin.
- **CFG kapalı**, PE load-config içinde **security cookie kullanılmıyor** ve TLS callback bildirilmiyor. Bunlar tek başına güvenlik açığı kanıtı değildir.
- Her üç executable yalnızca `kernel32.dll` üzerinden 50 import bildiriyor; delay-load import yok.
- Go bağımlılıkları WireGuard, Wintun, gVisor, `x/net`, `x/crypto` ve Windows entegrasyon bileşenlerini içeriyor.
- Açık bir bozulma veya imza uyuşmazlığı gözlemlenmedi. GUI'nin Go meta verisindeki `+dirty` işareti tek başına dosyanın değiştirildiği anlamına gelmez.

## 2. Dosya Kimlikleri

| Bileşen | Rol | Boyut | SHA-256 |
|---|---|---:|---|
| `tailscaled.exe` | VPN servisi / daemon | 26.123.256 | `618D0FE8B18088B8886E0467BB10A1DBDB733C8C1951D881B2D60D0AD3A9EECD` |
| `tailscale.exe` | Komut satırı istemcisi | 17.864.696 | `DAE73755BB1344966E5EF299D70955E3E5E35EA2FD8963B9118D7003392850AE` |
| `tailscale-ipn.exe` | Windows GUI / sistem tepsisi uygulaması | 29.651.448 | `85303417ABA79CDEA9947BB3942E66E730DBC7423D32328F3AE850BC08A23258` |

Kurulum dizininde ayrıca `wintun.dll` bulunuyor. Bu DLL kurulum envanterine alındı ancak bu rapor kapsamında ayrıca analiz edilmedi.

## 3. Bileşen Bazlı Bulgular

### 3.1 `tailscaled.exe`

- **Mimari:** PE32+, AMD64, image base `0x140000000`.
- **Go modül yolu:** `tailscale.com/cmd/tailscaled`.
- **Ana modül:** `tailscale.com v1.104.5`.
- **Go sürümü:** `go1.27.3`.
- **Bağımlılık sayısı:** 43; build meta verisi tam ayrıştırıldı.
- **Import:** 50 fonksiyon, yalnızca `kernel32.dll`; delay-load import yok.
- **Imphash:** `fded4768f310c3387d552ea4846492b1`.
- **Export:** Export directory yok; bildirilmiş named/ordinal export sayısı 0.
- **Load config:** Boyut 320 byte; TLS callback yok; security cookie `0x0`; `IMAGE_GUARD_SECURITY_COOKIE_UNUSED`; CFG fonksiyon tablosu yok.
- **Hardening:** Dynamic base, high-entropy VA ve NX etkin; CFG kapalı.
- **İmza:** Authenticode tablosu mevcut; PowerShell doğrulaması `Valid`.

### 3.2 `tailscale.exe`

- **Mimari:** PE32+, AMD64, image base `0x140000000`.
- **Go modül yolu:** `tailscale.com/cmd/tailscale`.
- **Ana modül:** `tailscale.com v1.104.5`.
- **Go sürümü:** `go1.27.3`.
- **Bağımlılık sayısı:** 54; build meta verisi tam ayrıştırıldı.
- **Import:** 50 fonksiyon, yalnızca `kernel32.dll`; delay-load import yok.
- **Imphash:** `70df50797f7a85a271c38135c5679c40`.
- **Load config:** Boyut 320 byte; TLS callback yok; security cookie `0x0`; `IMAGE_GUARD_SECURITY_COOKIE_UNUSED`; CFG fonksiyon tablosu yok.
- **Hardening:** Dynamic base, high-entropy VA ve NX etkin; CFG kapalı.
- **İmza:** Authenticode tablosu mevcut; PowerShell doğrulaması `Valid`.

### 3.3 `tailscale-ipn.exe`

- **Mimari:** PE32+, AMD64, image base `0x140000000`.
- **Go modül yolu:** `tailscale.io/win/gui`.
- **Ana modül:** `tailscale.io v1.104.5+dirty`; modül sum alanı boş.
- **Go sürümü:** `go1.27.3`.
- **Bağımlılık sayısı:** 50; build meta verisi tam ayrıştırıldı.
- **Import:** 50 fonksiyon, yalnızca `kernel32.dll`; delay-load import yok.
- **Imphash:** `70df50797f7a85a271c38135c5679c40`.
- **Load config:** Boyut 320 byte; TLS callback yok; security cookie `0x0`; `IMAGE_GUARD_SECURITY_COOKIE_UNUSED`; CFG fonksiyon tablosu yok.
- **Hardening:** Dynamic base, high-entropy VA ve NX etkin; CFG kapalı.
- **İmza:** Authenticode tablosu mevcut; PowerShell doğrulaması `Valid`.

> `+dirty` ve boş modül sum alanı Go build meta verisindeki işaretlerdir. İmza geçerli olduğundan ve dosya hash'leri kayıtlı olduğundan, bu işaret tek başına kurulumun değiştirildiği sonucuna varılmaz.

## 4. Hardening Karşılaştırması

| Özellik | `tailscaled.exe` | `tailscale.exe` | `tailscale-ipn.exe` |
|---|---|---|---|
| Dynamic base / ASLR | Etkin | Etkin | Etkin |
| High-entropy VA | Etkin | Etkin | Etkin |
| NX compatible | Etkin | Etkin | Etkin |
| Force integrity | Kapalı | Kapalı | Kapalı |
| No-SEH bayrağı | Kapalı | Kapalı | Kapalı |
| Guard CF / CFG | Kapalı | Kapalı | Kapalı |
| CFG enstrümantasyonu | Kapalı | Kapalı | Kapalı |
| Authenticode tablosu | Mevcut | Mevcut | Mevcut |
| Windows imza doğrulaması | Valid | Valid | Valid |
| TLS callback | Yok | Yok | Yok |
| PE security cookie | Kullanılmıyor | Kullanılmıyor | Kullanılmıyor |

**Not:** CFG ve security cookie sonuçları PE başlıklarındeki linker bildirimleridir. Go runtime'ının kendi stack, exception ve mitigation mekanizmaları farklı olabilir; bu tablo exploit edilebilirlik veya çalışma zamanı koruması ölçümü değildir.

## 5. Go Bağımlılıkları ve Mimari Çıkarımları

`tailscaled.exe` meta verisinde 43 bağımlılık görüldü. Öne çıkanlar:

| Bağımlılık | Dosyadan çıkarılan önem |
|---|---|
| `github.com/tailscale/wireguard-go` | WireGuard protokol uygulaması |
| `golang.zx2c4.com/wireguard/windows` | Windows WireGuard/Wintun entegrasyonu |
| `golang.zx2c4.com/wintun` | Windows TUN sürücüsü arayüzü |
| `gvisor.dev/gvisor` | User-space network stack olasılığı |
| `golang.org/x/net` | Ağ protokolleri ve netstack desteği |
| `golang.org/x/crypto` | Kriptografik primitifler |
| `filippo.io/edwards25519` | Ed25519 temelli kriptografi |
| `github.com/google/go-tpm` | TPM desteği olasılığı |
| `github.com/tailscale/certstore` | Windows sertifika deposu entegrasyonu |
| `github.com/tailscale/winio` | Windows I/O yardımcıları |
| `github.com/tailscale/wf` | Windows Filtering Platform entegrasyonu |
| `github.com/tailscale/web-client-prebuilt` | Gömülü web istemci varlığı |

Bu çıkarımlar bağımlılık adlarına ve build meta verisine dayanır; her bağımlılığın çalışma zamanında kullanıldığı veya dosyadaki belirli bir kod yoluna bağlandığı kanıtlanmış değildir.

## 6. Servis ve Süreç Gözlemleri

- **Servis adı:** `Tailscale`
- **Durum:** Running
- **Başlangıç:** Auto
- **Hesap:** `LocalSystem`
- **Komut:** `"C:\Program Files\Tailscale\tailscaled.exe"`
- **GUI süreci:** `tailscale-ipn.exe` çalışıyordu.

LocalSystem çalışması VPN servisi için beklenen yüksek yetkili bir yapılandırmadır; tek başına risk olarak değerlendirilmez. Tailnet durumu, peer listesi, politika ayarları veya ağ trafiği bu rapor kapsamına alınmadı.

## 7. Öne Çıkan Gözlemler

1. **İmza bütünlüğü:** Üç executable için de Windows Authenticode doğrulaması başarılı. Sertifika zinciri Tailscale Inc. kod imzalama sertifikasına bağlanıyor.
2. **Ortak build kimliği:** Dosya sürümleri ve Go sürümü aynı; servis ve CLI aynı `tailscale.com v1.104.5` ana modülünü kullanıyor.
3. **Sınırlı Windows import yüzeyi:** Yalnızca `kernel32.dll` import edilmesi, Go'nun kendi network/Windows abstraksiyonlarını içerdiği yönünde bir çıkarım sağlar; runtime API kullanım kanıtı değildir.
4. **Hardening boşlukları:** CFG kapalı ve PE security cookie kullanılmıyor. Bunlar sertleştirme fırsatları olarak kaydedilmelidir, ancak tek başına güvenlik açığı demek değildir.
5. **GUI build işareti:** `tailscale-ipn.exe` meta verisinde `v1.104.5+dirty` görülüyor. İmza ve hash doğrulamasıyla birlikte değerlendirilmelidir.

## 8. Sınırlamalar

- Ghidra veya IDA sağlayıcısı yapılandırılmadığı için fonksiyon düzeyinde decompile, xref ve kontrol akışı analizi yapılmadı.
- Import tabloları API'nin çalışma zamanında bağlandığını veya erişilebilir olduğunu kanıtlamaz.
- Go build meta verisi bağımlılıkların gerçek yüklendiğini, kaynak bütünlüğünü veya runtime davranışını kanıtlamaz.
- Authenticode yapısal incelemesi ile Windows doğrulaması yapıldı; bağımsız timestamp, revocation ve tüm sertifika zinciri politikası analizi yapılmadı.
- Hedef çalıştırılmadı; davranış, ağ çağrıları, dosya yazma işlemleri ve tailnet trafiği gözlemlenmedi.
- `wintun.dll` ve kurulum dizinindeki diğer yardımcı varlıklar ayrıca analiz edilmedi.
- Evidence ID'ler bu REA oturumuna bağlıdır; bağlantı yeniden başlatılırsa bazı retained Evidence kayıtları yeniden üretilmeden erişilemeyebilir.

## 9. Evidence Kayıtları

| İnceleme | Bileşen | Evidence ID |
|---|---|---|
| Go build meta verisi | `tailscaled.exe` | `ev_f295538cbeaa26309258ccf07ae5290bdd21f5edaef97358df5e64a50bdc9a94` |
| Go bağımlılıkları görünümü | `tailscaled.exe` | `ev_abba5533892cf94fcacabecc7584f890a828afe63b994ec8124bff66b3239a18` |
| PE imports | `tailscaled.exe` | `ev_639b56f8d6da78094bb1081f15c29410e612183b8b6a6b0b8c1cb5ed1325d1c1` |
| PE certificates | `tailscaled.exe` | `ev_b72a9ef7d02b76b1b88e327d89e6ff2696492b0a1c5a463bcf64a546c5057852` |
| PE load config | `tailscaled.exe` | `ev_1eb273b1066186c8081c85a9f64ad154c5d312433838e4d9232eb0d2ce5cd104` |
| Binary hardening | `tailscaled.exe` | `ev_6ff2361e67304981ce90eb3ca4553946b27cd645bb1630f2d0e7c233bdf33f11` |
| Native exports | `tailscaled.exe` | `ev_f9511cf4a289afe34bc5c81bf7e0f83a2087539b174476198fceda8364f3e4dc` |
| Go build meta verisi | `tailscale.exe` | `ev_39019523e37ce7456e080bccae0b702416ddee5a3062a9d091faa1f6bd659848` |
| PE imports | `tailscale.exe` | `ev_2a69bb47764878c7cfbf048cede1c4703c7e029c53c341eb6399950de7ec6b0c` |
| PE certificates | `tailscale.exe` | `ev_6ca385b68416f405f2e7af6fe299f6ca8b85ff8655928bcbd634f33b3baf650a` |
| PE load config | `tailscale.exe` | `ev_89e04d71edd906dcc7ca36aceab552c315953b0a1d3374167ebdf5a09b77eba5` |
| Binary hardening | `tailscale.exe` | `ev_9a79c1e4a7a88d2f15ed22633ee893e40a8d19f2c7e2c66fcf029c18d1146e4f` |
| Go build meta verisi | `tailscale-ipn.exe` | `ev_73f3c9e918f61232b8a1817fd8a10a5d3f2e9ffc428f99d0550f6ab300d4f412` |
| PE imports | `tailscale-ipn.exe` | `ev_3fe9333a584eb93f3f4a7ce39598f2755a0100be99d551a18bbf26c9829748af` |
| PE certificates | `tailscale-ipn.exe` | `ev_4088502398c595f2f6793efb85c1fa5e171ed9505fb1a9c889af4ca2fec71a77` |
| PE load config | `tailscale-ipn.exe` | `ev_34afb405f348a8d4d2f50c996d6dde567c7937cdb100e6cf19d96ec863b44a03` |
| Binary hardening | `tailscale-ipn.exe` | `ev_278d16d207c98ad7bd9168f5a1a97843bae2edd09c1c7cf45ed4ced325b0388f` |

Hash, dosya boyutu, sürüm ve servis durumu PowerShell host gözlemlerinden alındı. CLI ile üretilen bazı tam Evidence kayıtları `.cache\tailscale-analysis\` altında saklandı.

## 10. Yeniden Üretim Komutları

```powershell
$node = "C:\Users\samet\Documents\Qoder\2026-11-27\c81d6b55\.tools\node-v24.22.1-win-x64\node.exe"
$rea = "C:\Users\samet\Documents\Qoder\2026-11-27\c81d6b55\rea\scripts\rea.mjs"

Get-FileHash "C:\Program Files\Tailscale\*.exe" -Algorithm SHA256
Get-AuthenticodeSignature "C:\Program Files\Tailscale\*.exe"

& $node $rea inspect-go-binary "C:\Program Files\Tailscale\tailscaled.exe" --json
& $node $rea inspect-pe-imports "C:\Program Files\Tailscale\tailscaled.exe" --json
& $node $rea inspect-pe-certificates "C:\Program Files\Tailscale\tailscaled.exe" --json
& $node $rea inspect-pe-load-config "C:\Program Files\Tailscale\tailscaled.exe" --json
& $node $rea inspect-binary-hardening "C:\Program Files\Tailscale\tailscaled.exe" --json
```
