package main

import (
	"crypto/rand"
	"crypto/subtle"
	"encoding/hex"
	"encoding/json"
	"errors"
	"net/http"
	"net/netip"
	"os"
	"path/filepath"

	"uzek.local/meshd/control"
	"uzek.local/meshd/phones"
)

// adminTokenFile, in the state directory, holds the token that requests
// changing something need. Only administrators can read that directory, so
// other local users cannot let phones into the mesh.
const adminTokenFile = "admin.token"

// adminTokenHeader carries the token. Being a custom header, it also keeps
// web pages out (see speedHeader).
const adminTokenHeader = "X-Uzak-Mesh-Token"

func writeAdminToken(stateDir string) (string, error) {
	var b [32]byte
	if _, err := rand.Read(b[:]); err != nil {
		return "", err
	}
	token := hex.EncodeToString(b[:])
	return token, os.WriteFile(filepath.Join(stateDir, adminTokenFile), []byte(token+"\n"), 0o600)
}

func (l *live) setPhones(m *phones.Manager, token string) {
	l.mu.Lock()
	defer l.mu.Unlock()
	l.phones, l.adminToken = m, token
}

func (l *live) getPhones() (*phones.Manager, string) {
	l.mu.Lock()
	defer l.mu.Unlock()
	return l.phones, l.adminToken
}

type phonesResponse struct {
	phones.Status
	// PublicAddress is this computer's address on the internet as STUN sees
	// it, LocalAddresses its addresses on the local network: what a port
	// forwarding rule on the router needs.
	PublicAddress  string   `json:"public_address,omitempty"`
	LocalAddresses []string `json:"local_addresses,omitempty"`
}

// registerPhones adds the phones API:
//
//	GET    /phones        the gateway and its phones
//	POST   /phones        add a phone (admin token); answers its WireGuard configuration
//	DELETE /phones/{id}   remove a phone by ID or name (admin token)
func registerPhones(mux *http.ServeMux, lv *live) {
	handle := func(pattern string, admin bool, h func(http.ResponseWriter, *http.Request, *phones.Manager)) {
		mux.HandleFunc(pattern, func(w http.ResponseWriter, r *http.Request) {
			m, token := lv.getPhones()
			if m == nil {
				writePhoneError(w, http.StatusServiceUnavailable, "no_control_plane", errors.New("phones need a control plane (control_url)"))
				return
			}
			if admin && (token == "" || subtle.ConstantTimeCompare([]byte(r.Header.Get(adminTokenHeader)), []byte(token)) != 1) {
				writePhoneError(w, http.StatusForbidden, "admin_token", errors.New("admin token required"))
				return
			}
			h(w, r, m)
		})
	}
	handle("GET /phones", false, func(w http.ResponseWriter, r *http.Request, m *phones.Manager) {
		out := phonesResponse{Status: m.Status()}
		if e, _, _ := lv.get(); e != nil {
			for _, ap := range e.LocalEndpoints() {
				switch a := ap.Addr(); {
				case !a.Is4() || sharedAddressSpace.Contains(a):
				case a.IsPrivate():
					out.LocalAddresses = append(out.LocalAddresses, a.String())
				case out.PublicAddress == "":
					out.PublicAddress = a.String()
				}
			}
		}
		writeJSON(w, out)
	})
	handle("POST /phones", true, func(w http.ResponseWriter, r *http.Request, m *phones.Manager) {
		var req phones.AddRequest
		if err := json.NewDecoder(http.MaxBytesReader(w, r.Body, 4<<10)).Decode(&req); err != nil {
			writePhoneError(w, http.StatusBadRequest, "invalid", errors.New("bad request body"))
			return
		}
		added, err := m.Add(r.Context(), req)
		if err != nil {
			var ae *control.APIError
			switch {
			case errors.Is(err, phones.ErrInvalid):
				writePhoneError(w, http.StatusBadRequest, "invalid", err)
			case errors.As(err, &ae):
				writePhoneError(w, http.StatusBadGateway, ae.Code, err)
			default:
				writePhoneError(w, http.StatusInternalServerError, "", err)
			}
			return
		}
		writeJSON(w, added)
	})
	handle("DELETE /phones/{id}", true, func(w http.ResponseWriter, r *http.Request, m *phones.Manager) {
		p, err := m.Remove(r.PathValue("id"))
		if err != nil {
			writePhoneError(w, http.StatusNotFound, "not_found", err)
			return
		}
		writeJSON(w, p)
	})
}

// sharedAddressSpace is carrier-grade NAT space: a router with such an
// address cannot be reached from the internet.
var sharedAddressSpace = netip.MustParsePrefix("100.64.0.0/10")

func writeJSON(w http.ResponseWriter, v any) {
	w.Header().Set("Content-Type", "application/json")
	w.Header().Set("Cache-Control", "no-store")
	json.NewEncoder(w).Encode(v)
}

func writePhoneError(w http.ResponseWriter, status int, code string, err error) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	json.NewEncoder(w).Encode(map[string]string{"error": err.Error(), "code": code})
}
