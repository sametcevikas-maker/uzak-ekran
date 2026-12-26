# Mesh VPN saha testi (iki gerçek Windows PC)

Paketli Windows ajanını (meshd gömülü, mesh açık) iki gerçek PC'de, canlı kurulumdan ayrı bir
test control plane'ine bağlar; mesh üzerinden doğrudan yolu, DERP yedeğine düşüşü ve geri dönüşü
ölçer. Canlı Docker yığınına ve PC'de çalışan başka bir ajana dokunmaz (aynı PC'de iki ajan
çalışamaz: `Global\UzakEkranAgentSingleInstance`).

Betikler ASCII yazılmıştır (Windows PowerShell 5.1 BOM'suz dosyayı ANSI okur).

| Betik | Nerede | Yönetici | Ne yapar |
|-------|--------|----------|----------|
| `sunucu-basla.ps1` | sunucu PC (Docker + Go) | hayır | `gizli.json` (kayıt anahtarı, DERP doğrulama anahtarı, JWT) üretir; control plane ve DERP'i Linux için derler, mevcut `docker-control-plane` / `docker-derp` imajlarında ayrı portlarla (18080, 18081, 13478/udp) başlatır. `-Hazirla` yalnız ayarları üretir |
| `sunucu-durdur.ps1` | sunucu PC | hayır | logları `sonuc\`'a alır, test konteynerlerini ve ağını siler |
| `ajan-kur.ps1` | her PC | hayır | CI paketini (`uzakekran-agent-win-x64` artifact'ı ya da içindeki zip) açar, SHA-256'yı doğrular, düğüm anahtarı üretir, `appsettings.json`'a düğüm adı, control plane, kayıt anahtarı ve ayrı mesh durum klasörü (`%ProgramData%\UzakEkranMeshSaha`) yazar |
| `ajan-calistir.ps1` | her PC | **evet** | ajanı çalıştırır (log `sonuc\ajan-<PC>.err.log`); `<Root>\dur.txt` oluşunca ya da süre dolunca ajanı ve meshd'yi durdurur, test kalıntılarını (durum klasörü, `UzakEkran-Mesh-*-UzakMesh` ve `UzakEkranMeshSaha-*` güvenlik duvarı kuralları, önceden yoksa `%ProgramFiles%\UzakEkran\mesh`) siler |
| `olcum.ps1` | bir PC | hayır | mesh adresine 200 ms'de bir ping atar, yerel meshd `/status`'unu kaydeder; karşı PC'de (ssh, yönetici oturum) meshd'nin UDP'sini güvenlik duvarıyla engelleyip kaldırır |

## Ölçüm fazları (`olcum.ps1`)

1. `dogal`: engel yok; meshd'nin kendi seçtiği yol.
2. `<EkEngelAdi>-engelli` (varsayılan `tailscale`): karşı PC'de meshd'nin `-EkEngel` adreslerine
   UDP'si kapanır (varsayılan Tailscale'in IPv6 aralığı `fd7a:115c:a1e0::/48`); Tailscale'in
   tüneli üzerinden kurulan "doğrudan" yolu ayıklamak için.
3. `udp-engelli`: karşı PC'de meshd'nin bütün UDP'si kapanır; yol DERP'e düşmeli.
4. `geri`: UDP engeli kalkar; yol doğrudana dönmeli.

Her faz için ping sayısı, kayıp, RTT ve en uzun kesinti; meshd'nin gördüğü yol ve adres ile
yolun faz başından kaç saniye sonra oturduğu `sonuc\olcum-*.txt`'ye yazılır; ham veri CSV'lerde.
`-Hiz` her faz sonunda `meshctl hiz` ile iki yönde hız ölçer (faz başına ~15 sn; `meshctl.exe`
`<Root>\ajan`'dan ya da `-Meshctl` yolundan alınır, iki PC'deki meshd de bu komutu bilen sürüm olmalı).

`-PingZamanAsimi` (varsayılan 2000 ms) 1000'in altına inemez: Windows'un ping'i
(`IcmpSendEcho2`) zaman aşımını 500 ms'lik tiklerle sayar. 800 ms istenince bir sonraki tikte
süresi dolar, yani yanıt süresi bir tike denk gelen ping "zaman aşımı" görünür: RTT 116 ms ise
116/500 = %23 sahte kayıp. Ping'ler birbirini beklemeden gönderilir; CSV'deki `durum` ping'in
Windows'taki sonucudur.

## Sıra

```powershell
# sunucu PC
.\sunucu-basla.ps1 -Root D:\mesh-saha -PublicHost <iki PC'nin ulaştığı adres>
# her PC (kayıt anahtarı sunucu PC'deki D:\mesh-saha\gizli.json'da)
.\ajan-kur.ps1 -Root <klasör> -Zip <paket.zip> -NodeId mesh-saha-a -EnrollmentKey <anahtar> -ControlPlane http://<adres>:18080
# her PC, yönetici PowerShell
.\ajan-calistir.ps1 -Root <klasör>
# ölçümü yapan PC
.\olcum.ps1 -Root <klasör> -SshHost <karşı PC'nin ssh adı> [-Hiz]
# bitiş: her PC'de <klasör>\dur.txt oluşturun, sunucu PC'de .\sunucu-durdur.ps1 -Root D:\mesh-saha
```

Gerçek NAT geçişi için iki PC farklı ağlarda olmalı (örneğin biri telefon hotspot'unda); aynı
LAN'daki iki PC birbirini yerel adresten bulur.

## İlk sonuçlar (12 Aralık 2026, master 8b06582 paketi)

İki Windows PC; sunucu bunlardan birinde. Ping 200 ms aralık, 800 ms zaman aşımı.

| Düzen | Doğal yol | Bir engel sonrası | UDP kapalı (DERP) | Geri dönüş |
|-------|-----------|-------------------|-------------------|------------|
| Aynı ev LAN'ı | doğrudan, yerel IPv6, ~5,6 ms, %0 kayıp | LAN adresleri kapalı: dış IPv4 üzerinden (hairpin) 1,4 sn'de, ~8 ms | 1,4 sn'de DERP, en uzun kesinti ~1 sn | 1,0 sn'de doğrudan |
| Ev LAN'ı ↔ telefon hotspot'u (farklı NAT) | doğrudan, iki dış IPv4 arası NAT delme, ~115 ms | - | 1,6 sn'de DERP | 1,0 sn'de doğrudan |

- Hotspot düzeninde her fazda (DERP dahil) ~1 sn'de bir düzenli ~%24 ping kaybı ölçüldü. Kayıp
  gerçek değildi, yukarıdaki 500 ms tikinin sonucuydu: 1011 ping'den yanıtı bir tikten
  sonraya kalan 218'inin hiçbiri başarılı değil, öteki 793'ün yalnız 27'si kayıp (çoğu yol değişimi
  anında ya da pencerenin kenarında). LAN'da RTT ~6 ms olduğu için aynı hata görünmedi.
- Ev Wi-Fi'ından hotspot'a geçişte toplam kesinti ~6 sn (IP değişiminden 2,4 sn sonra ilk yanıt).
- Bulunup düzeltilenler: Tailscale'in IPv6 aralığı aday adres olarak ilan ediliyordu (yol
  Tailscale tüneline biniyordu); hiç ağ değiştirmeyen PC'de Teredo/vEthernet yüzünden sık
  "network interfaces changed" olayı bütün yolları sıfırlayıp 4 dakikada 9 yol değişimine yol
  açıyordu (artık çalışan yol korunuyor).
- Hız testi yapılmadı.
- Testten sonra giderilen (14 Ara): Docker köprüsünün adresi (172.x) STUN/aday olarak ilan
  ediliyordu (artık meshd `exclude_interfaces`); `UZEK_DERP_URL` STUN portunu 3478
  sabitliyordu (artık `UZEK_DERP_STUN`).
