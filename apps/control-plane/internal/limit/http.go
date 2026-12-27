package limit

import (
	"net/http"
	"net/netip"

	"github.com/gin-gonic/gin"
)

// Body keeps request bodies under max bytes: a JSON body is read into memory
// before anybody is asked who they are. Routes named in except read theirs
// piece by piece, or have a limit of their own.
func Body(max int64, except ...string) gin.HandlerFunc {
	skip := map[string]bool{}
	for _, path := range except {
		skip[path] = true
	}
	return func(c *gin.Context) {
		if c.Request.Body != nil && c.Request.Body != http.NoBody && !skip[c.FullPath()] {
			c.Request.Body = http.MaxBytesReader(c.Writer, c.Request.Body, max)
		}
		c.Next()
	}
}

// Address is what to count a visitor's address under. A single IPv6 customer
// has at least a /64 of them.
func Address(ip string) string {
	a, err := netip.ParseAddr(ip)
	if err != nil || a.Unmap().Is4() {
		return ip
	}
	p, err := a.WithZone("").Prefix(64)
	if err != nil {
		return ip
	}
	return p.String()
}
