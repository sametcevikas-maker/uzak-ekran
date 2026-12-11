# Dosya transferi: Blake3 taslağı (kenara alındı)

Bu klasördeki dosyalar 11 Aralık 2026'da diğer PC'de
`src/UzakEkran.Agent.FileTransfer/` altında yazılan taslaktır: arayüzler, modeller,
protokol, bir Blake3 özet hesaplayıcı ve `Service/FileTransferService.cs` (e71ebee ile
master'a girdi). Panel tarafı ve WebRtcClient bağlantısı yok; hiçbir kod bu servisi
kullanmıyordu.

Karar: dosya transferinde GitHub master'a giren Faz 4 sürümü (PR #7) temel kaldı ve
özet algoritması SHA-256'dan BLAKE3'e geçirildi (protokol sürüm 2):

- Ajan: `src/UzakEkran.Agent.FileTransfer/Blake3.cs` (tamamen yönetilen kod, yerel kütüphane yok)
- Panel: `apps/panel/src/lib/filetransfer/blake3.ts`
- İkisi de BLAKE3'ün resmi test vektörleriyle sınanıyor (ajan `Blake3Tests`, panel
  `tests/filetransfer.test.mjs`).

Bu klasör yalnızca başvuru için duruyor; hiçbir proje burayı derlemez.

- `Crypto/Blake3Checksum.cs` doğru BLAKE3 üretmiyor (CHUNK_START bayrağı, parça ağacı ve
  kök çıktısı eksik); yerine yukarıdaki `Blake3.cs` kullanılıyor.
- Proje dosyası `UzakEkran.Agent.FileTransfer.Blake3.csproj.taslak` adıyla saklandı.
  Taslak `UzakEkran.Agent.Network` projesine referans veriyordu; Network artık
  FileTransfer'a referans verdiği için doğrudan geri konursa döngüsel referans olur.
- e71ebee'de `Program.cs` bu taslağı `IChecksumCalculator`, `IFileTransferProtocol` ve
  `IFileTransferService` olarak kaydediyordu; kayıtlar kaldırıldı. Aynı adlı iki
  `FileTransferService` sınıfı 3e27732 birleştirmesinde `Program.cs`'te belirsiz ad hatası veriyordu.
- `Abstractions/`, `Models/`, `Protocol/` ve `Service/` altındaki arayüz ve modellerden (dizin işlemleri,
  ilerleme olayları vb.) ileride PR #7'ye taşınmak istenenler buradan alınabilir.
