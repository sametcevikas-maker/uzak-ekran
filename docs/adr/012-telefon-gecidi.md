# ADR-012: Telefon ve tabletler mesh'e WireGuard uygulamasıyla, bir PC'nin içinde çalışan kendi düğümleri üzerinden bağlanır

**Durum**: Kabul edildi — 26 Aralık 2026 (kullanıcı kararı; laboratuvarda denendi; 27 Aralık'ta iPhone aynı Wi-Fi'da Windows geçide bağlandı)
**Kod**: `apps/meshd/phones`, `apps/meshd/cmd/meshd/phones.go`, `apps/meshd/cmd/meshctl/telefon.go`
**Dayandığı karar**: [ADR-004](004-mesh-vpn-wireguard-go.md) (meshd = wireguard-go + magicbind), [ADR-006](006-tek-kullanimlik-kayit-anahtari.md) (kayıt anahtarı)

---

## Bağlam

meshd Windows, Linux ve macOS'ta çalışır; iPhone, iPad ve Android'de çalışmaz. Telefon bu yüzden PC'lere ulaşmak için başka bir VPN'e muhtaç.

Kısıtlar:

- iOS'ta VPN yazmak Network Extension ister: ücretli Apple Developer üyeliği, bir Mac ve sürekli bakım. Android için ayrı bir uygulama gerekir.
- Resmi WireGuard uygulaması iki platformda da ücretsizdir ve ayarını karekoddan alır. Ama düz WireGuard konuşur: control plane'i, disco'yu ve DERP'i bilmez, sabit bir `Endpoint` ister.
- Düğüm anahtarları 90 günde bir değişir (ADR-004). Telefonun ayarı ise elle taşınır, kendiliğinden yenilenmez.

## Karar

### 1. Her telefon tam bir mesh düğümüdür

Seçilen bir PC'nin (ya da sunucunun) meshd'si, yani **geçit**, eklenen her telefon için kendi içinde ayrı bir mesh düğümü çalıştırır: kendi kimliği, mesh adresi, paket süzgeci, UDP soketi ve DERP bağlantısı vardır. Control plane ve öteki düğümler onu sıradan bir bilgisayar gibi görür. Bu yüzden:

- **Control plane'de, panelde ve öteki PC'lerdeki meshd'de hiçbir değişiklik gerekmez.** Eski sürümler de çalışır.
- Telefon panelin "Mesh Ağı" sayfasında onay bekler. Onayı geri almak ya da düğümü silmek onu bütün eşlerde keser.
- ACL telefona adresi, etiketi ya da düğüm kimliğiyle uygulanır; geçidin ve telefonun kuralları ayrı yazılabilir.

### 2. Telefonlar tek bir düz WireGuard portuna bağlanır

Geçit telefonlar için ikinci bir WireGuard cihazı açar: sabit bir UDP portunda (varsayılan 51820, `phone_port`) ve **kalıcı, ayrı bir anahtarla** (`phones/phone.key`). Düğüm anahtarları dönse de telefonun ayarı geçerli kalır. Port yalnız en az bir telefon varken açıktır; WireGuard tanımadığı anahtara yanıt vermez.

```
telefon ──WireGuard (51820/udp)──► geçit cihazı ──► telefonun düğümü ──mesh (doğrudan / DERP)──► PC'ler
                                   └──────────── aynı meshd süreci ───────────┘
```

Paketler meshd'nin içinde taşınır; işletim sisteminde IP yönlendirme ya da NAT açılmaz. İki denetim telefonları birbirinden ayırır:

- WireGuard bir telefondan yalnız kendi adresiyle çıkan paketi kabul eder.
- Bir telefonun düğümüne gelen paket yalnız o telefonun adresine gidiyorsa geçer. Bu olmasa bir eş, A telefonunun düğümü üzerinden B telefonuna, B'nin süzgecine takılmadan ulaşabilirdi.

### 3. Ekleme ve silme

`meshctl telefon ekle <ad> -anahtar <kayıt anahtarı> [-adres <dış adres>]` geçitte, yönetici olarak çalışır:

1. Anahtar çiftleri geçitte üretilir, telefonun düğümü panelden alınan kayıt anahtarıyla kaydolur ve adresini alır.
2. Komut ayarı karekod olarak bir kez gösterir. Telefonun WireGuard özel anahtarı hiçbir yere yazılmaz.
3. Panelde düğüm onaylanır, modemde UDP portu geçide yönlendirilir.

Karekoddaki `AllowedIPs` yalnız mesh aralıklarıdır; telefonun öteki trafiği VPN'e girmez.

Yerel API'de telefon ekleyip silmek `state_dir/admin.token`'daki değeri ister. Bu dosyayı yalnız yönetici okuyabilir ve her açılışta değişir; aynı PC'deki başka bir kullanıcı ya da bir web sayfası telefon ekleyemez. `meshctl` de anahtar yollamadan önce karşısındakinin gerçekten bu bilgisayarın meshd'si olduğunu denetler (`GET /phones` yanıtındaki HMAC kanıtı): meshd kapalıyken portunu başka bir kullanıcı dinliyor olabilir.

## Sonuçlar

- (+) Telefon uygulaması yazılmadan telefon bütün mesh'e ulaşır. IP düzeyinde olduğu için panel dışındaki programlar da çalışır.
- (+) Geçit açık adresli bir sunucuda da çalışır; o zaman modem ayarı gerekmez.
- (−) **Geçidin internetten erişilen bir UDP portu olmalı.** Operatör NAT'ı (CGNAT) arkasındaki evde çalışmaz. Dış IP değişiyorsa bir alan adı (DDNS) gerekir; değişen adres için telefonda `Endpoint` elle düzeltilir.
- (−) Geçit kapalıysa telefon bağlanamaz, trafik her zaman geçitten geçer.
- (−) Ev Wi-Fi'sindeki telefon dış adrese modemin içinden ulaşır; modem bunu (NAT loopback) desteklemiyorsa bağlantı yalnız dışarıdayken kurulur.
- (−) iOS ve Android aynı anda tek VPN'e izin verir.
- (−) Her telefon geçitte bir düğüm kadar bellek ve bir DERP bağlantısı harcar. Birkaç telefon için sorun değil, yüzlercesi için uygun değil.
- (−) Geçit değişirse (yeni PC ya da sunucu) telefon yeniden eklenir.

### Kabul edilen riskler

- **Geçidi ele geçiren, telefonların trafiğini görür ve onların adına konuşabilir.** Telefonun şifrelemesi geçitte biter; geçit güvenilen bir makine olmalı. Geçidi panelden silmek telefonların düğümlerini silmez; çalınan bir geçitte her telefon panelde ayrıca silinmeli.
- **Karekod bir anahtardır, süresi yoktur ve kopyalanabilir.** Kaybolan ya da ekran görüntüsü sızan telefon `meshctl telefon sil` ile ya da panelden onayı geri alınarak kesilir.
- Telefonu mesh'ten silmek, o telefonda açık kalmış panel oturumunu kapatmaz.
- Açık porta yapılan bir trafik seli geçidin internet hattını mesh ile paylaşır.
- Paket süzgecinin bilinen sınırları telefon için de geçerlidir: parçalanmış paketler ve ICMP hataları geçer, açık bir akış kural değişince hemen kesilmez.

## Doğrulama

- `apps/meshd/phones` testleri: iki telefon, iki geçit düğümü ve bir PC tek süreçte; kimin kime ulaştığı ACL'e göre, telefonlar arası sızma, telefonun yeni porttan yeniden bağlanması.
- `apps/meshd/scripts/e2e-control.sh` "Telefon" adımı, gerçek ikili dosyalarla: ekleme, onay bekleme, onaydan sonra geçide ve öteki PC'ye ping, meshd'nin yeniden başlaması, onayı geri alma, silme ve portun kapanması. Telefonun yerinde düz wireguard-go var (`internal/phonesim`).
- Sahada (27 Aralık 2026): iPhone, aynı Wi-Fi'da Windows geçide karekodla girdi; panel mesh adresinden açıldı. Ekran görüntüsü mesh'ten değil, ev ağının genel IPv6 adresi üzerinden geldi.
- Uzak ekranın mesh'ten geçmesi (31 Aralık 2026, laboratuvar): Windows mesh bağdaştırıcısını genel ağ sayar, ajanın kurulumla gelen kuralı ise yalnız özel ve etki alanı ağlarını kapsar. Tarayıcı kendi adresini gizlediği için ilk paket telefondan gelmelidir; o paket duvarda kalınca görüntü hiç gelmiyordu. meshd artık mesh bağdaştırıcısında yalnız ajan programının UDP'sine izin verir (`windows_firewall_app`); aynı düzenekte görüntü 1,4 saniyede, 1080p ve saniyede 28-30 kareyle geldi. DERP kapalıyken de: aynı ağdaki telefon ile PC'nin ona ihtiyacı yok. Kuralın kendisi gerçek Windows'ta `e2e-windows.ps1` ile sınanır.
- Mesh'i tek başına denemek için panel `?yol=mesh` ile açılır (`http://<mesh adresi>:3000/?yol=mesh`): panel yalnız bilgisayarın mesh adresine bağlanır, kendi adreslerini de ona bildirmez. Yoksa evdeki telefon PC'ye çoğu zaman doğrudan ulaşır ve mesh'in çalışıp çalışmadığı anlaşılmaz. Hangi yolun kullanıldığı görüntünün altındaki istatistik satırında yazar (`yol: mesh`).
- Denenmedi: iPad/Android, dışarıdan bağlantı ve modemde port yönlendirme, görüntünün gerçek PC ve iPhone arasında mesh'ten geçmesi.
- Telefonun düğümü mesh girişinde `os: telefon` bildirir; panel onu bağlanılacak bilgisayarlar arasında göstermez.

## Elenen seçenekler

- **Telefonun adresini geçidin `allowed_ips`'ine eklemek** (telefon ayrı düğüm değil): bağlantı başına daha az kaynak harcar. Ama control plane'e telefon kaydı, haritaya ve ACL'e özel durumlar, panele yeni bir sayfa ve geçitte bir paket anahtarı ister; geçidin yetkisi de telefonunkiyle karışır. İlk taslak buydu, mimari incelemede elendi.
- **Kendi telefon uygulamamız**: aradaki geçidi kaldırır, NAT'ı deler. Maliyeti yüksek; bu karar onu engellemez.
- **Telefonu magicbind'ın portunda karşılamak**: tek port yeterdi. Ama telefonun ayarı 90 günde bir dönen düğüm anahtarına bağlanırdı ve internete disco ile STUN ayrıştırıcısı da açılırdı.
- **İşletim sisteminde yönlendirme ya da NAT**: Windows'ta makine geneli ayar ister; NAT telefonun adresini gizler, ACL telefona uygulanamaz.
- **Paneli internete açmak**: VPN gerektirmez ama yalnız paneldeki özellikler çalışır ve giriş sayfası herkese açılır.
