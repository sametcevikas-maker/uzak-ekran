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
`-Hiz` her faz sonunda karşı PC'nin mesh adresine scp ile 16 MB gönderir (karşı PC'de sshd ve
22'ye mesh adresinden izin gerekir).

## Sıra

```powershell
# sunucu PC
.\sunucu-basla.ps1 -Root D:\mesh-saha -PublicHost <iki PC'nin ulaştığı adres>
# her PC (kayıt anahtarı sunucu PC'deki D:\mesh-saha\gizli.json'da)
.\ajan-kur.ps1 -Root <klasör> -Zip <paket.zip> -NodeId mesh-saha-a -EnrollmentKey <anahtar> -ControlPlane http://<adres>:18080
# her PC, yönetici PowerShell
.\ajan-calistir.ps1 -Root <klasör>
# ölçümü yapan PC
.\olcum.ps1 -Root <klasör> -SshHost <karşı PC'nin ssh adı> [-Hiz -SshHostKeyAlias <known_hosts adı>]
# bitiş: her PC'de <klasör>\dur.txt oluşturun, sunucu PC'de .\sunucu-durdur.ps1 -Root D:\mesh-saha
```

Gerçek NAT geçişi için iki PC farklı ağlarda olmalı (örneğin biri telefon hotspot'unda); aynı
LAN'daki iki PC birbirini yerel adresten bulur.
