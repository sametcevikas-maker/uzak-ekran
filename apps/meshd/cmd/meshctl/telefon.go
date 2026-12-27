package main

import (
	"bytes"
	"crypto/hmac"
	"crypto/rand"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptrace"
	"net/url"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"text/tabwriter"
	"time"

	"rsc.io/qr"

	"uzek.local/meshd/phones"
)

const phoneUsage = `kullanım:
  meshctl telefon                                       telefonları listele
  meshctl telefon ekle <ad> -anahtar <kayıt anahtarı> [-adres <dış adres[:port]>] [-png <dosya>] [-metin] [-sunucu]
  meshctl telefon sil <ad>

Telefon ve tabletler resmi WireGuard uygulamasıyla bu bilgisayar üzerinden mesh'e katılır.
ekle ve sil yönetici (root) yetkisi ister. -sunucu: makine internete açıktır ve telefonu
çağıran onaylar (infra/sunucu/sunucu.sh); modem ve onay adımları yazılmaz.
`

// defaultStateDir is where meshd keeps its state when the agent or the
// packages install it.
func defaultStateDir() string {
	switch runtime.GOOS {
	case "windows":
		return filepath.Join(os.Getenv("ProgramData"), "UzakEkranMesh")
	case "darwin":
		return "/Library/Application Support/UzakEkran/mesh"
	}
	return "/var/lib/uzakmesh"
}

// phonesStatus mirrors meshd's GET /phones.
type phonesStatus struct {
	phones.Status
	PublicAddress  string   `json:"public_address"`
	LocalAddresses []string `json:"local_addresses"`
}

func (c *client) telefon(w io.Writer, args []string) error {
	if len(args) == 0 {
		return c.phoneList(w)
	}
	fs := flag.NewFlagSet("telefon "+args[0], flag.ExitOnError)
	fs.Usage = func() { fmt.Fprint(fs.Output(), phoneUsage) }
	state := fs.String("state", defaultStateDir(), "meshd's state_dir")
	enrollmentKey := fs.String("anahtar", "", "")
	endpoint := fs.String("adres", "", "")
	png := fs.String("png", "", "")
	text := fs.Bool("metin", false, "")
	server := fs.Bool("sunucu", false, "")
	name := ""
	if len(args) > 1 && !strings.HasPrefix(args[1], "-") {
		name = args[1]
		fs.Parse(args[2:])
	} else {
		fs.Parse(args[1:])
	}
	if name == "" || fs.NArg() > 0 || (args[0] != "ekle" && args[0] != "sil") {
		fs.Usage()
		os.Exit(2)
	}
	b, err := os.ReadFile(filepath.Join(*state, "admin.token"))
	if err != nil {
		if errors.Is(err, os.ErrPermission) {
			return errors.New("yönetici yetkisi gerekli: Windows'ta PowerShell'i \"Yönetici olarak çalıştır\" ile açın, Linux ve macOS'ta sudo kullanın")
		}
		return fmt.Errorf("meshd'nin durum klasörü okunamadı (%w): yönetici olarak çalıştırın; klasör başka yerdeyse -state ile verin", err)
	}
	token := strings.TrimSpace(string(b))
	st, err := c.phonesProved(token)
	if err != nil {
		return err
	}
	c.adminToken = token
	if args[0] == "sil" {
		return c.phoneRemove(w, name)
	}
	return c.phoneAdd(w, st, name, *enrollmentKey, *endpoint, *png, *text, *server)
}

// phonesProved is GET /phones from a server that proves to be the meshd that
// wrote the token. Nothing secret may be sent before: any local user can
// listen on the port while meshd is not running.
func (c *client) phonesProved(token string) (*phonesStatus, error) {
	nonce := rand.Text()
	req, err := http.NewRequest(http.MethodGet, c.base+"/phones", nil)
	if err != nil {
		return nil, err
	}
	req.Header.Set("X-Uzak-Mesh-Nonce", nonce)
	var server string
	req = req.WithContext(httptrace.WithClientTrace(req.Context(), &httptrace.ClientTrace{
		GotConn: func(i httptrace.GotConnInfo) { server = i.Conn.RemoteAddr().String() },
	}))
	var st phonesStatus
	res, err := c.do(req, &st)
	if err != nil {
		return nil, err
	}
	want := phones.Proof(token, nonce, server)
	if !hmac.Equal([]byte(res.Header.Get("X-Uzak-Mesh-Proof")), []byte(want)) {
		return nil, fmt.Errorf("%s adresindeki program bu bilgisayarın meshd'si olduğunu kanıtlayamadı, ona anahtar yollanmadı: meshd çalışıyor mu, -addr ve -state doğru mu?", c.base)
	}
	return &st, nil
}

// call sends a phones API request and decodes the answer into out.
func (c *client) call(method, path string, body, out any) error {
	var rd io.Reader
	if body != nil {
		b, err := json.Marshal(body)
		if err != nil {
			return err
		}
		rd = bytes.NewReader(b)
	}
	req, err := http.NewRequest(method, c.base+path, rd)
	if err != nil {
		return err
	}
	if c.adminToken != "" {
		req.Header.Set("X-Uzak-Mesh-Token", c.adminToken)
	}
	_, err = c.do(req, out)
	return err
}

func (c *client) do(req *http.Request, out any) (*http.Response, error) {
	hc := *c.http
	hc.Timeout = 40 * time.Second
	res, err := hc.Do(req)
	if err != nil {
		return nil, fmt.Errorf("meshd'ye ulaşılamadı (%s): çalışıyor mu? (%w)", c.base, err)
	}
	defer res.Body.Close()
	b, err := io.ReadAll(io.LimitReader(res.Body, maxBody))
	if err != nil {
		return nil, err
	}
	if res.StatusCode != http.StatusOK {
		var e struct{ Error, Code string }
		if json.Unmarshal(b, &e) != nil {
			return nil, errors.New("bu meshd telefonları desteklemiyor; güncelleyin")
		}
		return nil, phoneError(e.Code, clean(e.Error))
	}
	return res, json.Unmarshal(b, out)
}

func phoneError(code, msg string) error {
	switch code {
	case "enrollment_key":
		return fmt.Errorf("kayıt anahtarı kabul edilmedi: panelde Cihaz Kaydı sayfasından yeni bir tek kullanımlık anahtar üretip -anahtar ile verin (%s)", msg)
	case "admin_token":
		return errors.New("meshd isteği reddetti: -state ile verilen klasör bu meshd'nin değil")
	case "no_control_plane":
		return errors.New("bu meshd bir control plane'e bağlı değil; telefon eklenemez")
	case "mesh_disabled":
		return fmt.Errorf("control plane'de mesh kapalı (%s)", msg)
	case "not_forgotten":
		return fmt.Errorf("telefonun bağlantısı kesildi ama dosyası silinemedi; meshd yeniden başlayınca geri gelebilir. Panelde Mesh Ağı sayfasında onayını kaldırın (%s)", msg)
	case "not_found":
		return errors.New("bu adda bir telefon yok (meshctl telefon ile listeleyin)")
	}
	return errors.New(msg)
}

func (c *client) phoneList(w io.Writer) error {
	var st phonesStatus
	if err := c.call(http.MethodGet, "/phones", nil, &st); err != nil {
		return err
	}
	if len(st.Phones) == 0 {
		fmt.Fprintln(w, "Bu bilgisayar üzerinden bağlanan telefon yok (eklemek için: meshctl telefon ekle <ad> -anahtar <kayıt anahtarı>).")
		return nil
	}
	fmt.Fprintf(w, "Telefonların bağlandığı adres: %s (bu bilgisayarda UDP %d)\n\n", clean(st.Endpoint), st.Port)
	tw := tabwriter.NewWriter(w, 0, 4, 2, ' ', 0)
	fmt.Fprintln(tw, "TELEFON\tADRES\tDURUM\tSON BAĞLANTI\tNEREDEN")
	for _, p := range st.Phones {
		addr := "-"
		if len(p.Addresses) > 0 {
			addr = p.Addresses[0].Addr().String()
		}
		state := "hazır"
		switch {
		case p.PendingApproval:
			state = "ONAY BEKLİYOR"
		case p.Error != "":
			state = "hata: " + clean(p.Error)
		}
		last, from := "hiç", "-"
		if !p.LastHandshake.IsZero() {
			last = p.LastHandshake.Local().Format("02.01.2006 15:04")
		}
		if p.From != "" {
			from = clean(p.From)
		}
		fmt.Fprintf(tw, "%s\t%s\t%s\t%s\t%s\n", clean(p.Name), addr, state, last, from)
	}
	return tw.Flush()
}

func (c *client) phoneAdd(w io.Writer, st *phonesStatus, name, enrollmentKey, endpoint, png string, text, server bool) (err error) {
	guessed := false
	if endpoint == "" && st.Endpoint == "" {
		if st.PublicAddress == "" {
			return errors.New("bu bilgisayarın internetteki adresi bulunamadı; -adres ile verin (örnek: -adres ev.example.com)")
		}
		endpoint, guessed = st.PublicAddress, true
	}
	var picture *os.File
	if png != "" {
		// A new file, so that it gets this mode, and before the phone is
		// added: the code is shown only once.
		if picture, err = os.OpenFile(png, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o600); err != nil {
			return fmt.Errorf("karekod dosyası oluşturulamadı, telefon eklenmedi: %w", err)
		}
		defer func() {
			picture.Close()
			if err != nil {
				os.Remove(png)
			}
		}()
	}
	var added phones.Added
	err = c.call(http.MethodPost, "/phones", phones.AddRequest{Name: name, EnrollmentKey: enrollmentKey, Endpoint: endpoint}, &added)
	if err != nil {
		return err
	}
	code, err := qr.Encode(added.Config, qr.M)
	if err != nil {
		return err
	}
	switch {
	case text:
		fmt.Fprint(w, added.Config)
		return nil
	case picture != nil:
		if _, err := picture.Write(code.PNG()); err != nil {
			return fmt.Errorf("telefon eklendi ama karekod yazılamadı (%w): \"meshctl telefon sil %s\" deyip yeniden ekleyin", err, name)
		}
		fmt.Fprintf(w, "Karekod: %s (telefon okuduktan sonra silin; içinde telefonun gizli anahtarı var)\n", png)
	default:
		printQR(w, code)
	}

	if server {
		fmt.Fprintf(w, `
%s eklendi. Telefonda WireGuard uygulamasında "+" > "Karekoddan oluştur" deyip yukarıdaki kodu okutun.
Kod bir daha gösterilemez ve bir anahtar gibidir; ekran görüntüsünü saklamayın.
Telefonun bağlanacağı adres: %s
`, clean(added.Name), clean(added.Endpoint))
		return nil
	}
	local := "bu bilgisayarın yerel adresine"
	if len(st.LocalAddresses) > 0 {
		local = strings.Join(st.LocalAddresses, " ya da ") + " adresine"
	}
	_, port, _ := net.SplitHostPort(added.Endpoint)
	fmt.Fprintf(w, `
%s eklendi. Sırayla:
  1. Telefonda WireGuard uygulamasında "+" > "Karekoddan oluştur" deyip yukarıdaki kodu okutun.
     Kod bir daha gösterilemez ve bir anahtar gibidir; ekran görüntüsünü saklamayın.
  2. Panelde Mesh Ağı sayfasında "%s" cihazını onaylayın.
  3. Modemde UDP %s portunu %s (UDP %d) yönlendirin.
Telefonun bağlanacağı adres: %s
`, clean(added.Name), clean(added.Name), port, local, st.Port, clean(added.Endpoint))
	if guessed {
		fmt.Fprintln(w, "Bu, evin şu anki internet adresi. Değişirse telefon bağlanamaz; sabit değilse bir alan adı (DDNS) kullanıp -adres ile verin.")
	}
	return nil
}

func (c *client) phoneRemove(w io.Writer, name string) error {
	var p phones.Phone
	if err := c.call(http.MethodDelete, "/phones/"+url.PathEscape(name), nil, &p); err != nil {
		return err
	}
	fmt.Fprintf(w, "%s silindi, artık bağlanamaz. Panelde de silin (cihaz adı: %s).\n", clean(p.Name), clean(p.NodeID))
	return nil
}

// printQR draws the code with half blocks, two modules per character. The
// colors are set explicitly: cameras expect dark on light, whatever the
// terminal's theme is.
func printQR(w io.Writer, code *qr.Code) {
	const quiet = 2
	enableColors()
	dark := func(x, y int) bool { return code.Black(x, y) } // false outside the code
	for y := -quiet; y < code.Size+quiet; y += 2 {
		fmt.Fprint(w, "\x1b[30;107m")
		for x := -quiet; x < code.Size+quiet; x++ {
			switch top, bottom := dark(x, y), dark(x, y+1); {
			case top && bottom:
				fmt.Fprint(w, "█")
			case top:
				fmt.Fprint(w, "▀")
			case bottom:
				fmt.Fprint(w, "▄")
			default:
				fmt.Fprint(w, " ")
			}
		}
		fmt.Fprint(w, "\x1b[0m\n")
	}
}
