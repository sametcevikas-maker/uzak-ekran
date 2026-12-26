// Command meshctl shows and checks the local meshd through its status API.
//
// Usage:
//
//	meshctl [-addr 127.0.0.1:41112] status [-json]   this node, DERP and peers
//	meshctl [-addr ...] ping <mesh address>           ping through the tunnel
//	meshctl [-addr ...] hiz <mesh address> [-json]    speed test with a peer
//	meshctl [-addr ...] telefon [ekle|sil]            phones that use the WireGuard app
//	meshctl [-addr ...] metrics                       Prometheus metrics
//	meshctl version
//
// The address defaults to UZEK_MESHD_STATUS or 127.0.0.1:41112 (what the
// Windows agent configures).
package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"os"
	"os/exec"
	"runtime"
	"sort"
	"strings"
	"text/tabwriter"
	"time"
	"unicode"

	"uzek.local/meshd/control"
	"uzek.local/meshd/engine"
	"uzek.local/meshd/speedtest"
)

var version = "dev"

const defaultAddr = "127.0.0.1:41112"

func main() {
	addr := defaultAddr
	if v := os.Getenv("UZEK_MESHD_STATUS"); v != "" {
		addr = v
	}
	fs := flag.NewFlagSet("meshctl", flag.ExitOnError)
	fs.StringVar(&addr, "addr", addr, "meshd status API address (status_addr)")
	fs.Usage = func() {
		fmt.Fprintf(fs.Output(), "kullanım: meshctl [-addr host:port] status [-json] | ping <adres> | hiz <adres> [-json] | telefon [ekle|sil] | metrics | version\n")
		fs.PrintDefaults()
	}
	fs.Parse(os.Args[1:])
	args := fs.Args()
	if len(args) == 0 {
		args = []string{"status"}
	}
	c := &client{base: "http://" + addr, http: &http.Client{Timeout: 10 * time.Second}}
	var err error
	switch args[0] {
	case "status":
		sf := flag.NewFlagSet("status", flag.ExitOnError)
		asJSON := sf.Bool("json", false, "meshd's raw JSON")
		sf.Parse(args[1:])
		err = c.status(os.Stdout, *asJSON)
	case "ping":
		if len(args) != 2 {
			fs.Usage()
			os.Exit(2)
		}
		err = c.ping(os.Stdout, args[1])
	case "hiz":
		hf := flag.NewFlagSet("hiz", flag.ExitOnError)
		asJSON := hf.Bool("json", false, "meshd's raw JSON")
		if len(args) < 2 {
			fs.Usage()
			os.Exit(2)
		}
		hf.Parse(args[2:])
		err = c.speed(os.Stdout, args[1], *asJSON)
	case "telefon":
		err = c.telefon(os.Stdout, args[1:])
	case "metrics":
		err = c.copy(os.Stdout, "/metrics")
	case "version":
		fmt.Println(version)
	default:
		fs.Usage()
		os.Exit(2)
	}
	if err != nil {
		fmt.Fprintln(os.Stderr, "meshctl:", err)
		os.Exit(1)
	}
}

type client struct {
	base       string
	http       *http.Client
	adminToken string // for telefon ekle and sil
}

// status mirrors meshd's /status response.
type status struct {
	engine.Status
	TUN     string         `json:"tun"`
	Control *control.State `json:"control"`
	Filter  *struct {
		Accepted uint64 `json:"accepted"`
		Dropped  uint64 `json:"dropped"`
	} `json:"filter"`
}

func (c *client) get(path string) (*http.Response, error) {
	res, err := c.http.Get(c.base + path)
	if err != nil {
		var ne net.Error
		if errors.As(err, &ne) || strings.Contains(err.Error(), "refused") {
			return nil, fmt.Errorf("meshd'ye ulaşılamadı (%s): çalışıyor mu, status_addr doğru mu? (%v)", c.base, err)
		}
		return nil, err
	}
	return res, nil
}

func (c *client) copy(w io.Writer, path string) error {
	res, err := c.get(path)
	if err != nil {
		return err
	}
	defer res.Body.Close()
	_, err = io.Copy(w, res.Body)
	return err
}

func (c *client) status(w io.Writer, raw bool) error {
	res, err := c.get("/status")
	if err != nil {
		return err
	}
	defer res.Body.Close()
	body, err := io.ReadAll(io.LimitReader(res.Body, maxBody))
	if err != nil {
		return err
	}
	if raw {
		_, err = w.Write(body)
		return err
	}
	var st status
	if err := json.Unmarshal(body, &st); err != nil {
		return fmt.Errorf("beklenmeyen yanıt: %w", err)
	}
	printStatus(w, &st, time.Now())
	return nil
}

func printStatus(w io.Writer, st *status, now time.Time) {
	stack := st.TUN
	if stack == "userspace" || stack == "" {
		stack = "userspace (yalnız meshd içinde)"
	} else {
		stack = "TUN " + stack
	}
	var addrs []string
	for _, a := range st.Addresses {
		addrs = append(addrs, a.String())
	}
	if len(addrs) == 0 {
		addrs = []string{"(adres yok)"}
	}
	name := ""
	if st.Control != nil {
		name = st.Control.Name
	}
	fmt.Fprintf(w, "Bu düğüm:  %s %s  %s\n", clean(name), strings.Join(addrs, " "), stack)
	if st.Control != nil {
		cs := st.Control
		state := "bağlı"
		if !cs.Connected {
			state = "bağlı değil"
			if cs.LastError != "" {
				state += ": " + clean(cs.LastError)
			}
		} else if cs.PendingApproval {
			state = "bağlı, ONAY BEKLİYOR"
		}
		fmt.Fprintf(w, "Control:   %s (harita %d", state, cs.MapVersion)
		if !cs.KeyExpiry.IsZero() {
			fmt.Fprintf(w, ", anahtar %s tarihinde bitiyor", cs.KeyExpiry.Local().Format("2006-01-02"))
		}
		fmt.Fprintln(w, ")")
	}
	for _, d := range st.DERP {
		state := "bağlı"
		if !d.Connected {
			state = "bağlı değil"
			if d.Error != "" {
				state += ": " + clean(d.Error)
			}
		}
		home := ""
		if d.Home {
			home = " (ev)"
		}
		fmt.Fprintf(w, "DERP:      %s%s %s\n", clean(d.URL), home, state)
	}
	if st.Filter != nil {
		fmt.Fprintf(w, "Filtre:    %d kabul, %d düşürüldü\n", st.Filter.Accepted, st.Filter.Dropped)
	}
	if st.Control != nil && st.Control.PendingApproval {
		fmt.Fprintln(w, "\nBu düğüm henüz onaylanmadı: panelde Mesh Ağı sayfasından onaylayın. Onaylanana kadar tünel kapalı.")
		return
	}
	if len(st.Peers) == 0 {
		fmt.Fprintln(w, "\nEş yok (ACL bu düğüme hiçbir eş göstermiyor olabilir).")
		return
	}
	peers := append([]engine.PeerStatus(nil), st.Peers...)
	sort.Slice(peers, func(i, j int) bool { return peerAddr(peers[i]) < peerAddr(peers[j]) })
	fmt.Fprintln(w)
	tw := tabwriter.NewWriter(w, 0, 0, 2, ' ', 0)
	fmt.Fprintln(tw, "EŞ\tADRES\tYOL\tGECİKME\tSON EL SIKIŞMA\tALINAN\tGÖNDERİLEN")
	for _, p := range peers {
		path := map[string]string{"direct": "doğrudan", "derp": "DERP", "none": "-"}[p.Path]
		if path == "" {
			path = p.Path
		}
		if p.Path == "direct" && p.Addr.IsValid() {
			path += " " + p.Addr.String()
		}
		lat := "-"
		if p.LatencyMs > 0 {
			lat = fmt.Sprintf("%.1f ms", p.LatencyMs)
		}
		hs := "hiç"
		if !p.LastHandshake.IsZero() {
			hs = ago(now.Sub(p.LastHandshake)) + " önce"
		}
		name := clean(p.Name)
		if name == "" {
			name = p.NodeKey.ShortString()
		}
		fmt.Fprintf(tw, "%s\t%s\t%s\t%s\t%s\t%s\t%s\n", name, peerAddr(p), path, lat, hs, bytesStr(p.RxBytes), bytesStr(p.TxBytes))
	}
	tw.Flush()
}

// maxBody bounds what meshctl reads from the status API.
const maxBody = 8 << 20

// clean replaces control and bidirectional-override characters: names and
// errors come from other nodes and the control plane, and must not drive the
// terminal.
func clean(s string) string {
	return strings.Map(func(r rune) rune {
		if unicode.IsControl(r) || unicode.Is(unicode.Bidi_Control, r) {
			return '?'
		}
		return r
	}, s)
}

func peerAddr(p engine.PeerStatus) string {
	if len(p.AllowedIPs) > 0 {
		return p.AllowedIPs[0].Addr().String()
	}
	return ""
}

func ago(d time.Duration) string {
	switch {
	case d < time.Minute:
		return fmt.Sprintf("%d sn", int(d.Seconds()))
	case d < time.Hour:
		return fmt.Sprintf("%d dk", int(d.Minutes()))
	default:
		return fmt.Sprintf("%d sa", int(d.Hours()))
	}
}

func bytesStr(n uint64) string {
	const unit = 1024
	if n < unit {
		return fmt.Sprintf("%d B", n)
	}
	div, exp := uint64(unit), 0
	for m := n / unit; m >= unit; m /= unit {
		div *= unit
		exp++
	}
	return fmt.Sprintf("%.1f %cB", float64(n)/float64(div), "KMGTPE"[exp])
}

// ping uses meshd's /ping in userspace mode and the system ping with a TUN
// device (meshd's own stack is not used then).
func (c *client) ping(w io.Writer, arg string) error {
	addr, err := netip.ParseAddr(arg)
	if err != nil {
		return fmt.Errorf("%q geçerli bir IP adresi değil (örnek: meshctl ping 100.64.0.2)", arg)
	}
	ip := addr.String()
	res, err := c.get("/ping?ip=" + url.QueryEscape(ip))
	if err != nil {
		return err
	}
	defer res.Body.Close()
	body, _ := io.ReadAll(io.LimitReader(res.Body, maxBody))
	if res.StatusCode == http.StatusServiceUnavailable && strings.Contains(string(body), "system TUN") {
		return systemPing(w, ip)
	}
	if res.StatusCode != http.StatusOK {
		return fmt.Errorf("%s", clean(strings.TrimSpace(string(body))))
	}
	var r struct {
		RTT   float64 `json:"rtt_ms"`
		Error string  `json:"error"`
	}
	if err := json.Unmarshal(body, &r); err != nil {
		return err
	}
	if r.Error != "" {
		return fmt.Errorf("%s: %s", ip, clean(r.Error))
	}
	fmt.Fprintf(w, "%s: yanıt %.2f ms (tünel üzerinden)\n", ip, r.RTT)
	return nil
}

// speedResult mirrors meshd's POST /speed answer.
type speedResult struct {
	speedtest.Result
	IP   string `json:"ip"`
	Path string `json:"path"`
	Addr string `json:"addr"`
}

// speed runs a speed test with the peer at arg.
func (c *client) speed(w io.Writer, arg string, raw bool) error {
	addr, err := netip.ParseAddr(arg)
	if err != nil || !addr.Is4() {
		return fmt.Errorf("%q geçerli bir mesh IPv4 adresi değil (örnek: meshctl hiz 100.64.0.2)", arg)
	}
	if !raw {
		fmt.Fprintf(w, "%s ile hız ölçülüyor (yaklaşık 15 sn)...\n", addr)
	}
	req, err := http.NewRequest(http.MethodPost, c.base+"/speed?ip="+url.QueryEscape(addr.String()), nil)
	if err != nil {
		return err
	}
	req.Header.Set("X-Uzak-Mesh", "meshctl")
	long := *c.http
	long.Timeout = 75 * time.Second
	res, err := long.Do(req)
	if err != nil {
		return fmt.Errorf("meshd'ye ulaşılamadı (%s): %w", c.base, err)
	}
	defer res.Body.Close()
	body, err := io.ReadAll(io.LimitReader(res.Body, maxBody))
	if err != nil {
		return err
	}
	msg := clean(strings.TrimSpace(string(body)))
	switch res.StatusCode {
	case http.StatusOK:
	case http.StatusBadGateway:
		return fmt.Errorf("%s yanıt vermedi: karşıdaki meshd eski olabilir ya da ACL udp/%d'e izin vermiyordur (%s)", addr, speedtest.Port, msg)
	case http.StatusConflict:
		return fmt.Errorf("başka bir hız ölçümü sürüyor, birazdan yeniden deneyin (%s)", msg)
	case http.StatusNotFound:
		return fmt.Errorf("%s adresinde bir eş yok ya da bu meshd hız ölçümünü bilmiyor (%s)", addr, msg)
	default:
		return fmt.Errorf("%s", msg)
	}
	if raw {
		_, err = w.Write(body)
		return err
	}
	var r speedResult
	if err := json.Unmarshal(body, &r); err != nil {
		return fmt.Errorf("beklenmeyen yanıt: %w", err)
	}
	printSpeed(w, &r)
	return nil
}

func printSpeed(w io.Writer, r *speedResult) {
	path := map[string]string{"direct": "doğrudan", "derp": "DERP rölesi"}[r.Path]
	if path == "" {
		path = "bilinmiyor"
	}
	if r.Addr != "" {
		path += " " + clean(r.Addr)
	}
	fmt.Fprintf(w, "Yol:       %s\n", path)
	fmt.Fprintf(w, "Gecikme:   %.1f ms (boşta)\n", r.IdleMs)
	for _, d := range []struct {
		name string
		speedtest.Direction
	}{{"İndirme", r.Down}, {"Yükleme", r.Up}} {
		note := ""
		if d.AtLimit {
			note = "  (ölçümün üst sınırı)"
		}
		fmt.Fprintf(w, "%s:   %.1f Mbit/s, kayıp %%%.1f, yük altında gecikme %.1f ms%s\n", d.name, d.Mbps, d.LossPercent, d.LoadedMs, note)
	}
}

func systemPing(w io.Writer, ip string) error {
	args := []string{"-c", "3", ip}
	if runtime.GOOS == "windows" {
		args = []string{"-n", "3", ip}
	}
	ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
	defer cancel()
	cmd := exec.CommandContext(ctx, "ping", args...)
	cmd.Stdout, cmd.Stderr = w, w
	return cmd.Run()
}
