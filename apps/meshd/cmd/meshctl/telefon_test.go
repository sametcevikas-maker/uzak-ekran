package main

import (
	"bytes"
	"encoding/json"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"uzek.local/meshd/phones"
)

func TestTelefon(t *testing.T) {
	const config = "[Interface]\nPrivateKey = x\n"
	var added map[string]string
	list := `{"port":51820,"phones":[],"public_address":"203.0.113.7","local_addresses":["192.168.1.20"]}`
	prove := true
	secrets := 0 // requests that carried the token
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("X-Uzak-Mesh-Token") != "" {
			secrets++
		}
		if nonce := r.Header.Get("X-Uzak-Mesh-Nonce"); nonce != "" && prove {
			w.Header().Set("X-Uzak-Mesh-Proof", phones.Proof("secret", nonce, r.Context().Value(http.LocalAddrContextKey).(net.Addr).String()))
		}
		if r.Method != http.MethodGet && r.Header.Get("X-Uzak-Mesh-Token") != "secret" {
			w.WriteHeader(http.StatusForbidden)
			io.WriteString(w, `{"error":"admin token required","code":"admin_token"}`)
			return
		}
		switch r.Method + " " + r.URL.Path {
		case "GET /phones":
			io.WriteString(w, list)
		case "POST /phones":
			json.NewDecoder(r.Body).Decode(&added)
			if added["enrollment_key"] == "" {
				w.WriteHeader(http.StatusBadGateway)
				io.WriteString(w, `{"error":"needs a key","code":"enrollment_key"}`)
				return
			}
			json.NewEncoder(w).Encode(map[string]any{"name": added["name"], "gateway_endpoint": added["endpoint"] + ":51820", "config": config})
		case "DELETE /phones/Ayşe iPhone":
			io.WriteString(w, `{"name":"Ayşe iPhone","node_id":"mesh-ayse"}`)
		default:
			w.WriteHeader(http.StatusNotFound)
			io.WriteString(w, `{"error":"phones: no such phone","code":"not_found"}`)
		}
	}))
	defer srv.Close()
	dir := t.TempDir()
	if err := os.WriteFile(filepath.Join(dir, "admin.token"), []byte("secret\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	run := func(args ...string) (string, error) {
		var b bytes.Buffer
		err := (&client{base: srv.URL, http: srv.Client()}).telefon(&b, args)
		return b.String(), err
	}

	if out, err := run(); err != nil || !strings.Contains(out, "telefon yok") {
		t.Errorf("empty list: %q, %v", out, err)
	}
	png := filepath.Join(dir, "kod.png")
	out, err := run("ekle", "Ayşe iPhone", "-anahtar", "UZK-1", "-state", dir, "-png", png)
	if err != nil {
		t.Fatal(err)
	}
	if added["name"] != "Ayşe iPhone" || added["enrollment_key"] != "UZK-1" || added["endpoint"] != "203.0.113.7" {
		t.Errorf("request %v", added)
	}
	for _, want := range []string{"UDP 51820 portunu 192.168.1.20 adresine", "203.0.113.7:51820", "DDNS", "onaylayın"} {
		if !strings.Contains(out, want) {
			t.Errorf("missing %q in:\n%s", want, out)
		}
	}
	if strings.Contains(out, "PrivateKey") {
		t.Error("the private key was printed next to the picture")
	}
	if b, err := os.ReadFile(png); err != nil || !bytes.HasPrefix(b, []byte("\x89PNG")) {
		t.Errorf("no picture: %v", err)
	}
	added = nil
	if _, err := run("ekle", "e", "-anahtar", "UZK-1", "-state", dir, "-png", png); err == nil || added != nil {
		t.Errorf("the code was to overwrite a file: %v, added %v", err, added)
	}
	failed := filepath.Join(dir, "yok.png")
	if _, err := run("ekle", "e", "-state", dir, "-png", failed); err == nil {
		t.Error("added without a key")
	}
	if _, err := os.Stat(failed); err == nil {
		t.Error("an empty picture was left behind")
	}
	if out, err := run("ekle", "b", "-anahtar", "UZK-2", "-adres", "ev.example.com", "-state", dir, "-metin"); err != nil || out != config || added["endpoint"] != "ev.example.com" {
		t.Errorf("text: %q, %v, endpoint %q", out, err, added["endpoint"])
	}
	if out, err := run("ekle", "c", "-anahtar", "UZK-3", "-state", dir); err != nil || !strings.Contains(out, "▀") {
		t.Errorf("no code on the terminal: %v\n%s", err, out)
	}
	if out, err := run("ekle", "d", "-anahtar", "UZK-4", "-adres", "panel.example.com", "-state", dir, "-sunucu"); err != nil || !strings.Contains(out, "panel.example.com:51820") || strings.Contains(out, "Modemde") || strings.Contains(out, "onaylayın") {
		t.Errorf("on a server: %v\n%s", err, out)
	}
	if out, err := run("sil", "Ayşe iPhone", "-state", dir); err != nil || !strings.Contains(out, "mesh-ayse") {
		t.Errorf("remove: %q, %v", out, err)
	}

	list = `{"port":51820,"endpoint":"ev.example.com:51820","phones":[
		{"name":"Ayşe iPhone","addresses":["100.64.0.4/32"],"pending_approval":true},
		{"name":"iPad","addresses":["100.64.0.5/32"],"last_handshake":"2026-12-26T15:00:00Z","from":"198.51.100.9:4711"}]}`
	out, err = run()
	if err != nil {
		t.Fatal(err)
	}
	for _, want := range []string{"ev.example.com:51820", "ONAY BEKLİYOR", "hiç", "100.64.0.5", "hazır", "198.51.100.9:4711"} {
		if !strings.Contains(out, want) {
			t.Errorf("missing %q in:\n%s", want, out)
		}
	}

	// Somebody else listens on the port: nothing secret goes there.
	prove, secrets, added = false, 0, nil
	for _, args := range [][]string{{"ekle", "f", "-anahtar", "UZK-9", "-state", dir}, {"sil", "iPad", "-state", dir}} {
		if _, err := run(args...); err == nil || !strings.Contains(err.Error(), "kanıtlayamadı") {
			t.Errorf("%v: %v", args, err)
		}
	}
	if secrets != 0 || added != nil {
		t.Errorf("an impostor got the token %d times and the request %v", secrets, added)
	}
	prove = true

	other := t.TempDir()
	os.WriteFile(filepath.Join(other, "admin.token"), []byte("old\n"), 0o600)
	for _, tc := range []struct {
		args []string
		want string
	}{
		{[]string{"ekle", "d", "-state", dir}, "Cihaz Kaydı"},
		{[]string{"sil", "yok", "-state", dir}, "bu adda bir telefon yok"},
		{[]string{"sil", "d", "-state", other}, "-state"},
		{[]string{"sil", "d", "-state", t.TempDir()}, "durum klasörü"},
	} {
		if _, err := run(tc.args...); err == nil || !strings.Contains(err.Error(), tc.want) {
			t.Errorf("%v: %v, want %q", tc.args, err, tc.want)
		}
	}
}
