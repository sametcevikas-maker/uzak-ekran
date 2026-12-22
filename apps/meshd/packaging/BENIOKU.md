# UzakEkran mesh VPN (meshd)

Bu arşivde `meshd` (mesh VPN servisi) ve `meshctl` (durum aracı) var. Windows'ta
meshd ajanın içinde gelir; bu arşivler Linux ve macOS içindir.

## Linux (systemd)

1. `sudo ./kur.sh`: ikili dosyaları `/usr/local/bin`'e, örnek yapılandırmayı
   `/etc/uzakmesh/meshd.json`'a (yalnız root okur), servisi `uzakmesh` adıyla kurar.
2. `/etc/uzakmesh/meshd.json`'da `control_url` ve `enrollment_key`'i yazın. Kayıt
   anahtarı panelin "Cihaz Kaydı" sayfasından alınır (`UZK-...`, tek kullanımlık).
3. `sudo systemctl enable --now uzakmesh`
4. `meshctl status`: eşler, yol (doğrudan ya da DERP), gecikme. `meshctl ping <100.x adresi>`.

iproute2 (`ip`) gerekir. Güncellemek için yeni arşivde yine `sudo ./kur.sh`;
kaldırmak için `sudo ./kur.sh kaldir`.

## macOS (denenmedi)

`sudo ./meshd -config meshd.json` (önce `control_url`, `enrollment_key` ve
gerekirse `state_dir`'i düzenleyin). macOS bir `utunN` aygıtı seçer. Bu yol henüz
bir Mac'te denenmedi; launchd servisi yok.

## İzleme

`http://127.0.0.1:41112/metrics` Prometheus biçiminde ölçümler verir
(`uzakmesh_peers`, `uzakmesh_peer_path`, `uzakmesh_peer_latency_seconds` ...).
`meshctl metrics` aynısını yazdırır.

Ayrıntılar: https://github.com/sametcevikas-maker/uzak-ekran/tree/master/apps/meshd
