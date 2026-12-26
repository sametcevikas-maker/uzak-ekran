# Çoklu monitör yakalama taslağı (kenara alındı)

Bu klasördeki dosyalar 11 Aralık 2026'da `src/UzakEkran.Agent.Capture` ve `Core` altında yazılan
taslaktır: bütün monitörleri aynı anda yakalayan `MultiMonitorCapturer`, arayüzü ve modelleri.
Yakaladığı kareler hiçbir yere gitmiyordu.

Karar (26 Aralık 2026): panel aynı anda tek ekran gösterir ve hangisini göreceğini kullanıcı seçer.
Bunu asıl yakalayıcı yapar (`WgcCapturer.SelectDisplay`, ekran listesi `WindowsDisplays`, panelle
konuşma `DisplayMessages`). İki yakalayıcı zaten birlikte çalışamazdı: Windows bir programa aynı
ekranı ikinci kez yakalatmaz (`DuplicateOutput` hata verir).

Bu klasör yalnızca başvuru için duruyor (örneğin ileride bütün ekranları yan yana göstermek için);
hiçbir proje burayı derlemez.
