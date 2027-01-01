# ADR-017: E-postayla üyelik, hesaplar arasında ID ile izin

**Durum**: Kabul edildi — 27 Aralık 2026
**Kod**: `apps/control-plane/internal/auth/signup.go`, `auth/passwords.go`, `auth/notice.go`, `internal/quota`, `internal/mailer`, `internal/sharing`, `internal/access/sharing.go`, `apps/panel/src/components/AuthScreen.tsx`, `components/sharing/`, `apps/agent-windows/kur.ps1` (`-Eposta`)

---

## Bağlam

Hesabı yalnız sunucuyu işleten açabiliyordu ve bir firmanın bilgisayarına o firmada hesabı olmayan kimse bağlanamıyordu ([ADR-016](016-firma-ayrimi.md)). İstenen: isteyen e-postasıyla üye olsun (kişisel ya da kurumsal), aynı hesabın bilgisayarları birbirine doğrudan bağlansın, birbirini tanımayan iki hesap ya da bilgisayar ID ile izin verebilsin.

## Kararlar

### Üye olan herkes kendi firmasının yöneticisidir

Yeni bir kiracı türü eklenmedi. Üyelik bir firma ve onun ilk `company_admin` hesabını açar; ADR-016'daki bütün ayrım (bilgisayar, sohbet, mesh, sinyal) olduğu gibi geçerlidir. Kişisel üyelikte firmanın adı kişinin adıdır, kurumsalda firma adı zorunludur.

- "Aynı hesabın bilgisayarları" aynı firmadadır: ek izin gerekmez. Kurumsal üye çalışanlarına hesap açabilir.
- Alınan bilgiler: ad soyad, e-posta, şifre; telefon isteğe bağlı; kurumsalda firma adı. Kullanılmayacak bilgi (adres, vergi no) istenmez.
- Sunucuyu işleten üyelerin hesabını görür ve silebilir, bilgisayarlarını görmez, onlara bağlanamaz. Üyelerin firmasına hesap koyamaz, onları oradan alamaz: ikisi de izinsiz erişim yolu olurdu.
- Üyenin son hesabı silinince bilgisayarları ve firması da silinir; yoksa kimsenin göremediği, silemediği bilgisayarlar kalırdı. Silinmiş bir üyeliğe ait hiçbir şey sunucuyu işletene geçmez.
- Aynı adda iki üye olabilir. Firma adı doğrulanmaz, bu yüzden izin isterken adın yanında e-posta da görünür.

### Üyelik varsayılan olarak kapalıdır

`UZEK_SIGNUP=true` verilmeden kimse üye olamaz. Var olan hesapların ve bilgisayarların yetkisi değişmez.

### E-posta 6 haneli kodla doğrulanır

`UZEK_SMTP_*` ayarlıysa hesap ancak postadaki kod girilince açılır. Kod 15 dakika ve 5 deneme yaşar, yalnız bellekte durur. Bir e-postaya saatte 3, bir IP'den 10, toplam 100 posta gider. E-posta zaten kayıtlıysa ekran aynı cevabı verir, sahibine haber postası gider: kimin üye olduğu dışarıdan öğrenilemez.

SMTP ayarlı değilse hesap hemen açılır ve "e-postası doğrulanmadı" diye işaretlenir; bu işaret izin isterken karşı tarafa da görünür. Yalnız kapalı ağda denemek içindir.

Yöneticinin çalışanı için açtığı hesap, sahibi e-postasını kanıtlayana kadar "e-postası doğrulanmadı" sayılır. E-postanın sahibi kendisi üye olmak isterse, kodu girince o hesap kalkar ve yerine kendi hesabı açılır; postada hesabı kimin açtığı yazar. Postalarda yabancıların yazdığı ad bulunmaz.

Posta TLS'siz gönderilmez (465'te doğrudan, öbür portlarda STARTTLS zorunlu; yalnız aynı makinedeki sunucuya düz bağlanılır).

### Şifre postadaki kodla yenilenir, Ayarlar'dan değişir

`UZEK_SMTP_*` ayarlıysa giriş ekranında "Şifremi unuttum" vardır; üyelik kapalıyken de. Kod 8 hanelidir, gerisi üyeliktekiyle aynıdır (15 dakika, 5 deneme). Bir e-postaya saatte 3, bir IP'den 10, toplam 100 istek kabul edilir. E-posta kayıtlı olmasa da cevap aynıdır; posta arka planda gittiği için cevabın süresi de bir şey söylemez.

- Giriş yapmış kişi şifresini **Ayarlar → Profil**'den, şu ankini yazarak değiştirir.
- Şifre değişince o hesabın bütün token'ları geçersiz olur: token'daki `pwv` hesabın şifre sürümüyle karşılaştırılır. Açık ekran, özel mod, sohbet ve sinyal bağlantıları kapanır, sahibine haber postası gider. Şifreyi çalan birini dışarı atmanın yolu budur. Süren bir toplantıdan çıkarmaz.
- Kodla yenilemek e-postayı doğrulanmış da yapar.
- Hesapta iki adımlı giriş açıksa yeni şifreden sonra kod da sorulur ([ADR-022](022-iki-adimli-giris.md)).
- Sunucu ayarındaki yönetici hesabının şifresi yalnız orada değişir; kod istenirse postada bu yazar.

### Üye başına sınır vardır

Kendi üye olan her hesap (ve firması) en çok 10 bilgisayar, 10 giriş hesabı ve 1 GB sohbet dosyası + toplantı kaydı tutabilir (`UZEK_MEMBER_MAX_COMPUTERS`, `UZEK_MEMBER_MAX_ACCOUNTS`, `UZEK_MEMBER_MAX_STORAGE_MB`). Sunucuyu işletenin açtığı firmalarda sınır yoktur. Üye ne kadar kullandığını **Ayarlar → Üyelik kullanımı**'nda görür.

- Dosya gönderenin, kayıt toplantıyı açanın hesabından düşer. Yer dolunca yeni dosya alınmaz, süren kayıt durur; eskiler silinmez.
- Bilgisayar sınırı engeli kaldırılan bilgisayar için de geçerlidir. Bir üyelik günde en çok 30 kayıt anahtarı üretir.
- Sınır sonradan düşürülürse var olan bilgisayar ve hesaplar kalır, yenisi eklenmez.
- Toplam sınırlar (`UZEK_CHAT_MAX_TOTAL_MB`, kayıtta 2 GB boş disk) ayrıca geçerlidir.

### Aydınlatma metnini sunucuyu işleten yazar

KVKK'ya göre metin veri sorumlusunun kimliğini, verilerin kime ve hangi ülkeye gittiğini söyler; bunları yalnız sunucuyu işleten bilir. Bu yüzden metin koda gömülmedi: taslağı `infra/docker/metinler/aydinlatma.ornek.md` dosyasıdır, doldurulup aynı klasöre `aydinlatma.md` adıyla konur (git'e girmez).

- İçinde `[DOLDURUN` kalan metin gösterilmez. Üyelik metinsiz açıksa sunucu açılışta günlüğe uyarı yazar.
- Metin giriş ve üyelik ekranından okunur. "Kabul ediyorum" kutusu **yoktur**: aydınlatma bir onay değildir, Kurul'un 2026/347 sayılı ilke kararı ikisinin karıştırılmamasını ister.
- Taslak hukukçu görmeden kullanılmamalıdır.

### ID 9 hanelidir ve tek başına yetki vermez

Her hesabın ve her bilgisayarın rastgele bir ID'si vardır. ID'yi bilen yalnız izin **isteyebilir**. Hesap başına saatte 30 ID denenir; 900 milyon ID'de tahminle birini bulmak anlamlı değildir.

| Yol | Kim başlatır | Ne olur |
|---|---|---|
| İzin istemek | Bağlanacak taraf, karşının ID'siyle | Karşı tarafın panelinde istek çıkar; 1 saat, 1 gün ya da süresiz izin verir, reddeder |
| İzin vermek | Bilgisayarın sahibi, karşının ID'siyle | Önce kim olduğu gösterilir (e-postası gizlenerek), sonra izin verilir |

- İzin bir bilgisayara ya da "bütün bilgisayarlarıma"dır. Onu yalnız o firmanın yöneticisi verir.
- İzin hesaba ya da **bilgisayara** verilir. Bilgisayara verilen izin, o bilgisayarı kendi hakkıyla kullanan hesaplarındır. İzin aktarılmaz: izinle ulaşılan bilgisayar üzerinden bir başkasına geçilemez.
- İstek 7 gün bekler. Reddedilen aynı ID'ye 24 saat yeniden isteyemez. Bir hesabın 20, bir hedefin 50 bekleyen isteği olabilir.

### İzin bağlanmak içindir, yönetmek için değil

`Guard.MayUse` (kendi firmasının bilgisayarı) ve `Guard.MayConnect` (o ya da izin) ayrıdır. İzin yalnız sinyali ve listeyi açar: görüntü, girdi, pano, dosya. Kayıtlar, özel mod, uyandırma, güncelleme, silme, mesh kapalı kalır (404). Listede paylaşılan bilgisayarın adı, sürümü ve çevrimiçi olması görünür; adresleri, açık anahtarı ve orada kimin oturum açtığı gitmez. Verilmiş izinlerin listesinde de başka firmanın hesabının e-postası gizlenerek yazar.

Süre dolunca (10 saniyede bir bakılır) ya da izin kaldırılınca ajana `allowed-users` gider ve açık oturum kapanır (ADR-016).

### Bilgisayar e-posta ve şifreyle eklenir

`kur.cmd -ControlPlaneUrl … -Eposta …` şifreyi sorar, giriş yapar ve tek kullanımlık kayıt anahtarını ([ADR-006](006-tek-kullanimlik-kayit-anahtari.md)) kendisi alır. Şifre saklanmaz, parametre olarak da alınmaz: komut geçmişinde ve süreç listesinde kalırdı. Kayıt düzeni değişmedi; panelden anahtar üretmek de sürer.

ADR-016'daki "bilgisayarda açık olan hesap" bilgisi sahiplik için **kullanılmaz**: o bilgisayarda program çalıştırabilen herkes onu değiştirebilir.

### Saklama

Firmalara `kind` ve `signed_up`, hesaplara `phone` ve `unverified` alanları eklendi; ID, istek ve izinler `settings` tablosunda `sharing` satırındadır. Veritabanı sürümü değişmedi, önceki sürüm açar. Önceki sürüme dönülürse:

- İzinler işlemez, ama üyelerin bilgisayarları sunucuyu işletene görünür.
- O sürümde firma eklenir ya da değişirse `signed_up` işareti kaybolur ve üye, sıradan bir firma olur. Üyelik açıldıktan sonra geri dönülecekse veritabanı yedeği de geri konmalıdır.

## İnternete açmadan önce

Üyelik bugün panele ulaşabilen ağda (ev, Tailscale) çalışır. Herkese açılması için eksikler:

1. İnternetten ulaşılan sunucu ve alan adı. Kurulumu hazır ([ADR-019](019-kiralik-sunucu.md)): https ve TURN dahil tek komut; sunucu henüz alınmadı.
2. SMTP ayarı. Kendi alan adından gönderim için SPF ve DKIM kaydı.
3. Aydınlatma metninin doldurulup hukukçuya okutulması; kullanım koşulları.
4. ~~Üyenin kendi hesabını silmesi.~~ Yapıldı (1 Ocak 2027), aşağıda.
5. Yedeklerin saklama süresi: gece yedekleri son 14'le sınırlı, elle `--hepsi` alınanlar kalıyor; metne yazılacak süreye karar verilmeli. Günlüklerin süresi yapıldı (aşağıda).
6. Bağlantı adresi bulmak için Google'ın STUN sunucusu kullanılıyor. Kiralık sunucuda panel kendi sunucumuza soruyor; ajan (`StunServers`) ve mesh (`derp.stun_servers`) da geçince metindeki yurt dışı alıcılardan biri kalkar.
7. DERP ve TURN trafiğinde üye başına sınır yok.
8. ~~Ajan kurulum paketini panelden indirme.~~ Yapıldı (1 Ocak 2027), aşağıda.

## Hesabını silmek, günlükler, kurulum paketi (1 Ocak 2027)

**Kendi hesabını silmek** (`POST /api/v1/auth/account/delete`, `internal/auth/leave.go`):

- Yalnız kendi üye olan firmaların hesapları. Sunucu yöneticisinin kurduğu firmanın hesaplarını o yönetir.
- Şifre ve açıksa iki adımlı giriş kodu sorulur; denemeler girişteki sayaçlarla sayılır.
- Başka hesap varken tek firma yöneticisi ayrılamaz. Son hesap giderse firma, bilgisayarları (engellenir), kayıtları ve izinleri silinir (yöneticinin silmesiyle aynı yol).
- Üyenin hesabı kim silerse silsin: üyelerinden hiçbirinin hesabı kalmayan sohbet (dosyalarıyla) ve düzenleyeniyle davetlilerinden kimsenin hesabı kalmayan toplantı silinir. Öncekiler diskte kalıyordu. Silinen çalışanın duran sohbetteki dosyaları artık üye firmanın alan sınırına sayılır.
- "Yalnız toplantı" hesabının panelde ayarlar sayfası yok; onu firma yöneticisi siler.

**Günlükler:** kiralık sunucu paketinde kapsayıcı günlükleri journald'a yazılır; `sunucu.sh` saklama süresini ayarlar (`UZEK_LOG_DAYS`, boşsa 365). journald süreyi sunucunun bütün günlüklerine uygular ve diskin onda birini (en çok 4 GB) geçmez. `infra/docker`'da Loki 1 yıl sonra siler; Docker'ın kendi günlük dosyalarında süre yoktur (kapsayıcı yenilenince silinirler). 365 gün, 5651 sayılı kanunun yer sağlayıcılar için 1-2 yıl saklama istediği okumasına dayanır; hukukçu doğrulamalı.

**Kurulum paketi:** CI her sürümde `UzakEkran-Agent-<sürüm>-win-x64.zip` dosyasını ayrıca yayınlar; panel adresini `GET /api/v1/agent-release` verir ve **Cihaz Kaydı** sayfasıyla **Yeni anahtar** penceresinde indirtir. Dosya GitHub'dan iner; program imzalı değildir.

## Sınırlar

- `allowed-users` iletisini tanımayan eski ajanda süresi dolan ya da kaldırılan iznin açık oturumu kişi kapatana kadar sürer; yenisi açılmaz.
- İzin tam denetimdir; "yalnız izle" ya da "dosya yok" seçeneği yoktur.
- İstek yalnız panel (tarayıcı ya da Windows penceresi) açıkken görünür; kapalıyken e-posta ya da bildirim gitmez.
- Başka hesapta kayıtlı bir bilgisayarı kendi hesabına almak için önce o hesaptan silinmesi gerekir.
