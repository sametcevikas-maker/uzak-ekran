package limit

import (
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"github.com/gin-gonic/gin"
)

func TestBody(t *testing.T) {
	gin.SetMode(gin.TestMode)
	r := gin.New()
	r.Use(Body(10, "/files/:id"))
	read := func(c *gin.Context) {
		if _, err := io.ReadAll(c.Request.Body); err != nil {
			c.Status(http.StatusRequestEntityTooLarge)
		}
	}
	r.POST("/login", read)
	r.POST("/files/:id", read)
	for _, x := range []struct {
		path string
		size int
		want int
	}{{"/login", 10, 200}, {"/login", 11, 413}, {"/files/1", 1000, 200}} {
		w := httptest.NewRecorder()
		r.ServeHTTP(w, httptest.NewRequest("POST", x.path, strings.NewReader(strings.Repeat("a", x.size))))
		if w.Code != x.want {
			t.Errorf("%s with %d bytes: %d, want %d", x.path, x.size, w.Code, x.want)
		}
	}
}

func TestAddress(t *testing.T) {
	for in, want := range map[string]string{
		"203.0.113.7":          "203.0.113.7",
		"::ffff:203.0.113.7":   "::ffff:203.0.113.7",
		"2001:db8:1:2:3:4:5:6": "2001:db8:1:2::/64",
		"2001:db8:1:2:ffff::1": "2001:db8:1:2::/64",
		"not an address":       "not an address",
	} {
		if got := Address(in); got != want {
			t.Errorf("Address(%q) = %q, want %q", in, got, want)
		}
	}
}
