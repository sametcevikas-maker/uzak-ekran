# Sızan Agent Anahtarı: Yenileme ve Geçmiş Temizliği

Kökteki `appsettings.json` dosyası, Windows agent'ın ECDSA P-256 **özel anahtarı** ile
birlikte `8bca480` commit'inde depoya eklenmişti. Depo herkese açık (public) olduğu için bu
anahtar **ele geçmiş kabul edilmelidir**. Dosyayı silmek veya geçmişi temizlemek anahtarı
kurtarmaz; tek gerçek çözüm anahtarı yenilemektir.

## Bu değişiklikle ne yapıldı

- `appsettings.json` git takibinden çıkarıldı (dosya artık depoda yok).
- Yerine anahtarsız şablon `appsettings.example.json` eklendi.
- `.gitignore`'a `/appsettings.json` ve benzeri gizli dosya kalıpları eklendi.

> **Dikkat:** Bu commit'i `git pull` ile aldığınızda git, bilgisayarınızdaki kök
> `appsettings.json` dosyasını da siler. İçindeki anahtar zaten yenilenecek, ama
> `NodeId` / `ControlPlaneUrl` gibi ayarları korumak istiyorsanız pull'dan önce
> dosyanın bir kopyasını alın (ör. `appsettings.json.bak`).

## 1. Anahtarı yenileyin (zorunlu)

Eski anahtarı kullanan her agent için:

1. Agent'ı / Windows servisini durdurun.
2. EXE'nin yanındaki `appsettings.json` dosyasını silin (ya da `PrivateKey` ve
   `PublicKey` alanlarını boşaltın).
3. `UzakEkran.Agent.exe`'yi yeniden çalıştırın. İlk kurulum sihirbazı anahtar alanlarını
   boş görünce yeni bir ECDSA P-256 anahtar çifti üretir ve dosyayı yeniden yazar.

   Elle üretmek isterseniz (PowerShell):

   ```powershell
   $ecdsa = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve]::NamedCurves.nistP256)
   [Convert]::ToBase64String($ecdsa.ExportECPrivateKey())          # PrivateKey
   [Convert]::ToBase64String($ecdsa.ExportSubjectPublicKeyInfo())  # PublicKey
   ```

   Yeni değerleri yalnızca yerel `appsettings.json`'a yazın; bu dosya artık git
   tarafından yok sayılır.

4. Control Plane tarafında eski kaydı kaldırın: eski açık anahtar
   `854ILicQC3im0CoYRsxQ5RdaVr7QBArBWRYba438PQg=` ile kayıtlı düğümü panelden ya da
   `DELETE /api/v1/nodes/{id}` ile silin, sonra agent'ın yeni anahtarla yeniden
   kaydolmasını bekleyin. (Kayıt defteri bellekte tutuluyorsa Control Plane'i yeniden
   başlatmak da eski kaydı temizler.)
5. Aynı anahtarı başka bir yere kopyaladıysanız (yedekler, diğer makineler, CI
   değişkenleri) oralarda da değiştirin.

## 2. Geçmişi temizleyin (isteğe bağlı)

Anahtar yenilendikten sonra eski anahtar işe yaramaz, bu yüzden geçmiş temizliği
isteğe bağlıdır. Yine de eski commit'lerde görünmesini istemiyorsanız:

```bash
# Temiz bir ayna klon üzerinde çalışın
git clone --mirror https://github.com/sametcevikas-maker/uzak-ekran.git
cd uzak-ekran.git

# git-filter-repo: pip install git-filter-repo
git filter-repo --path appsettings.json --invert-paths

# Tüm dalları zorla gönderin (geri alınamaz, tüm commit kimlikleri değişir)
git push --force --mirror
```

Alternatif olarak BFG Repo-Cleaner: `bfg --delete-files appsettings.json uzak-ekran.git`.

Not: `--path appsettings.json` yalnızca kökteki dosyayı kaldırır;
`apps/agent-windows/src/UzakEkran.Agent/appsettings.json` (test değerleri içerir) kalır.

Temizlikten sonra:

- Diğer bilgisayarlardaki klonları silip yeniden klonlayın (eski klonlar push edilirse
  anahtar geri gelir).
- Açık PR'lar yeni geçmişe göre yeniden açılmalıdır.
- GitHub eski commit'leri bir süre doğrudan SHA ile göstermeye devam edebilir; tamamen
  kaldırılması için GitHub Destek'ten önbellek temizliği istenebilir.

## Ek: `apps/deploy-single/appsettings.json` (19 Aralık 2026)

Bu klasörde de gerçek bir ajan özel anahtarı vardı (düğüm `PCASZYHOME-f6029514`, ECDSA P-256).
Depo herkese açık olduğundan o anahtar da ele geçmiş sayılmalı. Dosya depodan çıkarıldı,
yerine anahtarsız `appsettings.example.json` kondu ve gerçek dosya `.gitignore`'a eklendi.

Anahtar git geçmişinde durmaya devam eder, bu yüzden dosyayı silmek yetmez:

- Güncel ajanlar (`kur.ps1` ile kurulanlar) anahtar çiftini kendileri üretir, bu anahtarı
  kullanmaz. `PCASZYHOME-f6029514` düğümü hâlâ bir PC'de çalışıyorsa o ajanı durdurun,
  `appsettings.json`'unu silip ajanı yeniden kaydedin (yukarıdaki 1. bölüm).
- Control plane kayıt anahtarı olmadan hiçbir düğümü kaydetmediği için bu anahtarla yeni bir
  kayıt açılamaz; yine de eski kayıt varsa `DELETE /api/v1/nodes/{id}` ile silin.
- Geçmiş temizliği (2. bölüm) için yol `--path apps/deploy-single/appsettings.json`.
