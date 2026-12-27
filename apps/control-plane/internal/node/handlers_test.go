package node

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"github.com/gin-gonic/gin"
)

func nodeRouter(r *Registry) *gin.Engine {
	gin.SetMode(gin.TestMode)
	g := gin.New()
	// Same routes as main.go (admin group); the handlers do not use authMgr.
	nobody := func(*gin.Context, string) *SignedIn { return nil }
	g.GET("/nodes", ListNodesHandler(r, func(_ *gin.Context, nodes []*Node) map[string]Listed {
		all := map[string]Listed{}
		for _, n := range nodes {
			all[n.ID] = Listed{}
		}
		return all
	}, nobody))
	g.GET("/nodes/:id", GetNodeHandler(r, nobody))
	g.DELETE("/nodes/:id", DeleteNodeHandler(r, nil))
	g.PUT("/nodes/:id/tags", SetTagsHandler(r))
	return g
}

func call(h http.Handler, method, path, body string) *httptest.ResponseRecorder {
	req := httptest.NewRequest(method, path, strings.NewReader(body))
	req.Header.Set("Content-Type", "application/json")
	w := httptest.NewRecorder()
	h.ServeHTTP(w, req)
	return w
}

func listedIDs(t *testing.T, w *httptest.ResponseRecorder) []string {
	t.Helper()
	var body struct {
		Nodes []struct {
			ID string `json:"id"`
		} `json:"nodes"`
	}
	if err := json.Unmarshal(w.Body.Bytes(), &body); err != nil {
		t.Fatal(err)
	}
	var ids []string
	for _, n := range body.Nodes {
		ids = append(ids, n.ID)
	}
	return ids
}

func TestNodeHandlers(t *testing.T) {
	r, _ := newClockedRegistry()
	r.RegisterSimple("a", keyA, "h")
	r.RegisterSimple("b", keyB, "h")
	r.MarkOffline("b")
	h := nodeRouter(r)

	if w := call(h, http.MethodGet, "/nodes", ""); w.Code != http.StatusOK || len(listedIDs(t, w)) != 2 {
		t.Fatalf("list: %d %s", w.Code, w.Body.String())
	}
	if w := call(h, http.MethodGet, "/nodes?online_only=true", ""); w.Code != http.StatusOK ||
		strings.Join(listedIDs(t, w), ",") != "a" {
		t.Fatalf("online list: %s", w.Body.String())
	}

	if w := call(h, http.MethodGet, "/nodes/a", ""); w.Code != http.StatusOK || !strings.Contains(w.Body.String(), `"id":"a"`) {
		t.Fatalf("get: %d %s", w.Code, w.Body.String())
	}
	if w := call(h, http.MethodGet, "/nodes/nobody", ""); w.Code != http.StatusNotFound {
		t.Fatalf("get unknown: %d", w.Code)
	}

	if w := call(h, http.MethodPut, "/nodes/a/tags", `{"tags":["Web","tag:db"]}`); w.Code != http.StatusOK ||
		!strings.Contains(w.Body.String(), `"tags":["web","db"]`) {
		t.Fatalf("set tags: %d %s", w.Code, w.Body.String())
	}
	for _, body := range []string{`{"tags":["a b"]}`, `not json`} {
		if w := call(h, http.MethodPut, "/nodes/a/tags", body); w.Code != http.StatusBadRequest {
			t.Fatalf("bad tags %s: %d", body, w.Code)
		}
	}
	if w := call(h, http.MethodPut, "/nodes/nobody/tags", `{"tags":["web"]}`); w.Code != http.StatusNotFound {
		t.Fatalf("tags for unknown node: %d", w.Code)
	}

	if w := call(h, http.MethodDelete, "/nodes/a", ""); w.Code != http.StatusOK {
		t.Fatalf("delete: %d", w.Code)
	}
	if w := call(h, http.MethodDelete, "/nodes/a", ""); w.Code != http.StatusNotFound {
		t.Fatalf("delete twice: %d", w.Code)
	}
	if w := call(h, http.MethodGet, "/nodes", ""); strings.Join(listedIDs(t, w), ",") != "b" {
		t.Fatalf("list after delete: %s", w.Body.String())
	}
}
