package auth

import (
	"net/http"
	"os"
	"path/filepath"
	"testing"

	"go.uber.org/zap"
)

func TestNoticeIsShownOnlyWhenFilledIn(t *testing.T) {
	file := filepath.Join(t.TempDir(), "aydinlatma.md")
	a := newAccountsAPI(t, &memSettings{values: map[string]string{}})
	RegisterSignUpRoutes(a.router.Group("/api/v1"), a.m, a.users, SignUpOptions{Open: true, Companies: a.firms, Notice: Notice(file), Log: zap.NewNop().Sugar()})

	check := func(when, want string) {
		t.Helper()
		_, state := a.call(http.MethodGet, "/auth/signup", "", "")
		if state["notice"] != (want != "") {
			t.Errorf("%s: state %v", when, state)
		}
		status, body := a.call(http.MethodGet, "/auth/notice", "", "")
		if want == "" && status != http.StatusNotFound || want != "" && (status != http.StatusOK || body["text"] != want) {
			t.Errorf("%s: %d %v", when, status, body)
		}
	}
	write := func(text string) {
		t.Helper()
		if err := os.WriteFile(file, []byte(text), 0o600); err != nil {
			t.Fatal(err)
		}
	}

	check("no file", "")
	write("# Metin\n\nVeri sorumlusu: [DOLDURUN: unvan]\n")
	check("not filled in", "")
	write("\ufeff# Metin\r\n\r\nVeri sorumlusu: Örnek\n")
	check("filled in while the server runs", "# Metin\r\n\r\nVeri sorumlusu: Örnek")
}

// The template in the repository must not go to people as it is.
func TestNoticeTemplateIsNotShown(t *testing.T) {
	const template = "../../../../infra/docker/metinler/aydinlatma.ornek.md"
	if _, err := os.Stat(template); err != nil {
		t.Skip("not in the repository")
	}
	if text := Notice(template).Text(); text != "" {
		t.Error("the template would be shown")
	}
}
