package main

import (
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	"uzek.local/meshd/phones"
)

// GET /phones proves that the server knows the token, for the address the
// client connected to.
func TestPhonesProof(t *testing.T) {
	m, err := phones.New(phones.Options{Dir: t.TempDir()})
	if err != nil {
		t.Fatal(err)
	}
	lv := &live{}
	lv.setPhones(m, "token")
	srv := httptest.NewServer(statusMux(lv))
	defer srv.Close()
	addr := srv.Listener.Addr().String()
	for _, nonce := range []string{"", "abc"} {
		req, _ := http.NewRequest("GET", srv.URL+"/phones", nil)
		req.Header.Set(nonceHeader, nonce)
		res, err := srv.Client().Do(req)
		if err != nil {
			t.Fatal(err)
		}
		res.Body.Close()
		want := ""
		if nonce != "" {
			want = phones.Proof("token", nonce, addr)
		}
		if got := res.Header.Get(proofHeader); got != want {
			t.Errorf("nonce %q: proof %q, want %q", nonce, got, want)
		}
	}
}

// Letting a phone in or cutting one off needs the token that only an
// administrator can read; other users and web pages do not have it.
func TestPhonesNeedAdminToken(t *testing.T) {
	dir := t.TempDir()
	token, err := writeAdminToken(dir)
	if err != nil {
		t.Fatal(err)
	}
	m, err := phones.New(phones.Options{Dir: filepath.Join(dir, "phones")})
	if err != nil {
		t.Fatal(err)
	}
	lv := &live{}
	lv.setPhones(m, token)
	noFile := &live{}
	noFile.setPhones(m, "") // the token file could not be written
	for _, tc := range []struct {
		name, method, path, token string
		lv                        *live
		want                      int
	}{
		{"list", "GET", "/phones", "", lv, http.StatusOK},
		{"add without token", "POST", "/phones", "", lv, http.StatusForbidden},
		{"add with a wrong token", "POST", "/phones", strings.Repeat("0", 64), lv, http.StatusForbidden},
		{"add", "POST", "/phones", token, lv, http.StatusBadRequest}, // no body
		{"remove without token", "DELETE", "/phones/x", "", lv, http.StatusForbidden},
		{"remove", "DELETE", "/phones/x", token, lv, http.StatusNotFound},
		{"add when there is no token", "POST", "/phones", "", noFile, http.StatusForbidden},
		{"no control plane", "GET", "/phones", "", &live{}, http.StatusServiceUnavailable},
	} {
		r := httptest.NewRequest(tc.method, tc.path, nil)
		if tc.token != "" {
			r.Header.Set(adminTokenHeader, tc.token)
		}
		w := httptest.NewRecorder()
		statusMux(tc.lv).ServeHTTP(w, r)
		if w.Code != tc.want {
			t.Errorf("%s: status %d, want %d: %s", tc.name, w.Code, tc.want, w.Body)
		}
	}
	if runtime.GOOS != "windows" { // there the directory's ACL protects it
		fi, err := os.Stat(filepath.Join(dir, adminTokenFile))
		if err != nil {
			t.Fatal(err)
		}
		if fi.Mode().Perm() != 0o600 {
			t.Errorf("token file mode %v", fi.Mode().Perm())
		}
	}
}
