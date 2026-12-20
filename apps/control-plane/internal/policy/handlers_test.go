package policy

import (
	"encoding/json"
	"errors"
	"net/http"
	"net/http/httptest"
	"reflect"
	"strings"
	"testing"

	"github.com/gin-gonic/gin"

	"uzek.local/control-plane/internal/config"
)

func policyRouter(e *Engine) *gin.Engine {
	gin.SetMode(gin.TestMode)
	r := gin.New()
	r.GET("/policy", GetPolicyHandler(e))
	r.POST("/policy", UpdatePolicyHandler(e, nil)) // authMgr is not used by the handler
	return r
}

func do(r http.Handler, method, body string) *httptest.ResponseRecorder {
	req := httptest.NewRequest(method, "/policy", strings.NewReader(body))
	req.Header.Set("Content-Type", "application/json")
	w := httptest.NewRecorder()
	r.ServeHTTP(w, req)
	return w
}

func TestGetPolicyHandler(t *testing.T) {
	w := do(policyRouter(newPlainEngine(t)), http.MethodGet, "")
	if w.Code != http.StatusOK {
		t.Fatalf("status %d", w.Code)
	}
	var got struct {
		Rules []struct {
			Action   string   `json:"action"`
			Src      []string `json:"src"`
			Dst      []string `json:"dst"`
			Ports    []string `json:"ports"`
			Protocol string   `json:"protocol"`
		} `json:"rules"`
		TagOwners     map[string]string `json:"tag_owners"`
		SubnetRouters []string          `json:"subnet_routers"`
		ExitNodes     []string          `json:"exit_nodes"`
	}
	if err := json.Unmarshal(w.Body.Bytes(), &got); err != nil {
		t.Fatal(err)
	}
	want := samplePolicy()
	r := got.Rules
	if len(r) != 1 || r[0].Action != "accept" || r[0].Src[0] != "tag:ops" || r[0].Dst[0] != "tag:web:*" ||
		r[0].Ports[0] != "443" || r[0].Protocol != "tcp" ||
		!reflect.DeepEqual(got.TagOwners, want.TagOwners) ||
		!reflect.DeepEqual(got.SubnetRouters, want.SubnetRouters) || !reflect.DeepEqual(got.ExitNodes, want.ExitNodes) {
		t.Fatalf("body %s", w.Body.String())
	}
}

func TestUpdatePolicyHandler(t *testing.T) {
	e := newPlainEngine(t)
	router := policyRouter(e)

	if w := do(router, http.MethodPost, "{not json"); w.Code != http.StatusBadRequest {
		t.Fatalf("broken JSON: status %d", w.Code)
	}

	e.SetValidator(func(rules []config.ACLRule) error {
		if len(rules) > 0 && rules[0].Action == "bogus" {
			return errors.New("unknown action")
		}
		return nil
	})
	if w := do(router, http.MethodPost, `{"rules":[{"action":"bogus","src":["*"],"dst":["*:*"]}]}`); w.Code != http.StatusBadRequest {
		t.Fatalf("invalid policy: status %d", w.Code)
	}
	if got := e.GetPolicy(); !reflect.DeepEqual(got, samplePolicy()) {
		t.Fatalf("invalid policy was applied: %+v", got)
	}

	w := do(router, http.MethodPost, `{"rules":[{"action":"accept","src":["tag:a"],"dst":["tag:b:22"]}],"exit_nodes":["e2"]}`)
	if w.Code != http.StatusOK {
		t.Fatalf("valid policy: status %d %s", w.Code, w.Body.String())
	}
	got := e.GetPolicy()
	if len(got.Rules) != 1 || got.Rules[0].Src[0] != "tag:a" || got.Rules[0].Dst[0] != "tag:b:22" ||
		!reflect.DeepEqual(got.ExitNodes, []string{"e2"}) {
		t.Fatalf("engine after update: %+v", got)
	}
}
