package access

import (
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/x509"
	"encoding/base64"
	"fmt"
	"testing"
	"time"

	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/node"
)

// computer registers a computer with a real key, and returns what its window
// sends when somebody has signed in there.
func (s *server) computer(id, company string) (ticket func(id string, at time.Time) string) {
	s.t.Helper()
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		s.t.Fatal(err)
	}
	der, err := x509.MarshalPKIXPublicKey(&key.PublicKey)
	if err != nil {
		s.t.Fatal(err)
	}
	if _, err := s.Nodes.RegisterSimple(id, base64.StdEncoding.EncodeToString(der), id); err != nil {
		s.t.Fatal(err)
	}
	if err := s.Nodes.Move(id, company, ""); err != nil {
		s.t.Fatal(err)
	}
	return func(id string, at time.Time) string {
		digest := sha256.Sum256(node.WindowSignedMessage(id, at.Unix()))
		sig, err := ecdsa.SignASN1(rand.Reader, key, digest[:])
		if err != nil {
			s.t.Fatal(err)
		}
		return fmt.Sprintf(`{"at":%d,"signature":%q}`, at.Unix(), base64.StdEncoding.EncodeToString(sig))
	}
}

// on is the account that one sees beside a computer's name: "address name".
func (s *server) on(as, computer string) string {
	s.t.Helper()
	for _, n := range s.want(as, "GET", "/nodes", "", 200, "")["nodes"].([]any) {
		n := n.(map[string]any)
		if n["id"] != computer {
			continue
		}
		who, ok := n["signed_in"].(map[string]any)
		if !ok {
			return ""
		}
		name, _ := who["name"].(string)
		return who["email"].(string) + " " + name
	}
	s.t.Errorf("%s does not see %s", as, computer)
	return ""
}

// Who may connect by permission learns nothing about the people there.
func TestWhoIsSignedInOnASharedComputer(t *testing.T) {
	s := newServer(t)
	s.signUp("can")
	desk := s.computer("beta-desk", s.beta)
	s.want("boss", "POST", "/sharing/grants", `{"number":"`+s.number("can")+`","computers":["beta-desk"],"hours":0}`, 201, "")
	// Not even that they are signed in there themselves.
	for _, who := range []string{"worker", "can"} {
		s.want(who, "PUT", "/nodes/beta-desk/account", desk("beta-desk", time.Now()), 200, "")
		if got := s.on("can", "beta-desk"); got != "" {
			t.Errorf("%s is signed in, can sees %q", who, got)
		}
	}
}

func TestWhoIsSignedInOnAComputer(t *testing.T) {
	s := newServer(t)
	desk, now := s.computer("beta-desk", s.beta), time.Now()
	const path = "/nodes/beta-desk/account"

	if got := s.on("boss", "beta-desk"); got != "" {
		t.Errorf("before anybody signed in: %q", got)
	}
	// worker sits at a computer that they may not connect to.
	s.want("worker", "PUT", path, desk("beta-desk", now), 200, "")
	for _, as := range []string{"boss", "admin"} {
		if got := s.on(as, "beta-desk"); got != "worker@x.com " {
			t.Errorf("%s sees %q", as, got)
		}
	}
	name := "Ayşe Kaya"
	if _, _, err := s.Users.Update(s.ids["worker"], auth.Change{Name: &name}); err != nil {
		t.Fatal(err)
	}
	if got := s.on("boss", "beta-desk"); got != "worker@x.com Ayşe Kaya" {
		t.Errorf("with a name: %q", got)
	}

	// It takes the computer's own signature, made just now, for this purpose.
	s.want("boss", "PUT", path, desk("beta-1", now), 403, "bad_signature")
	s.want("boss", "PUT", "/nodes/beta-1/account", desk("beta-1", now), 403, "bad_signature")
	s.want("boss", "PUT", "/nodes/none/account", desk("none", now), 403, "bad_signature")
	s.want("boss", "PUT", path, `{}`, 403, "stale_signature")
	s.want("boss", "PUT", path, desk("beta-desk", now.Add(-time.Hour)), 403, "stale_signature")
	s.want("boss", "PUT", path, `no json`, 400, "bad_request")
	s.want("nobody", "PUT", path, desk("beta-desk", now), 401, "unknown_user")

	// A restart changes nothing, and only who is signed in there signs out.
	again, err := NewSignedIn(s.Guard, s.db)
	if err != nil || again.accounts["beta-desk"] != s.ids["worker"] {
		t.Errorf("after a restart: %v %v", again.accounts, err)
	}
	s.want("boss", "DELETE", path, "", 200, "")
	if got := s.on("boss", "beta-desk"); got == "" {
		t.Error("somebody else signed worker out")
	}
	s.want("worker", "DELETE", path, "", 200, "")
	if got := s.on("boss", "beta-desk"); got != "" {
		t.Errorf("after signing out: %q", got)
	}

	// Another company's account shows only to who runs the server.
	s.want("ayse", "PUT", path, desk("beta-desk", now), 200, "")
	if boss, admin := s.on("boss", "beta-desk"), s.on("admin", "beta-desk"); boss != "" || admin != "ayse@x.com " {
		t.Errorf("another company's account: boss sees %q, admin %q", boss, admin)
	}
	if err := s.Users.Remove(s.ids["ayse"]); err != nil {
		t.Fatal(err)
	}
	if got := s.on("admin", "beta-desk"); got != "" {
		t.Errorf("a deleted account: %q", got)
	}
	s.want("boss", "PUT", path, desk("beta-desk", now), 200, "")
	s.signedIn.Forget("beta-desk")
	if got := s.on("admin", "beta-desk"); got != "" || len(s.signedIn.accounts) != 0 {
		t.Errorf("a computer that was deleted: %q %v", got, s.signedIn.accounts)
	}
}
