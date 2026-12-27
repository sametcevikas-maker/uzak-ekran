package auth

import (
	"io"
	"net/http"
	"os"
	"strings"

	"github.com/gin-gonic/gin"
)

const (
	noticeLimit = 256 << 10
	// noticeBlank marks what the operator still has to fill in.
	noticeBlank = "[DOLDURUN"
)

// Notice is the file with the text that tells people what the server does with
// their personal data (KVKK, ADR-017). Whoever runs the server writes it: it
// names them, and says things only they know.
type Notice string

// Text is what the file says, read anew each time so that it can be corrected
// while the server runs. Empty when there is no file, or when it is not filled
// in: people must not be shown a draft.
func (n Notice) Text() string {
	if n == "" {
		return ""
	}
	f, err := os.Open(string(n))
	if err != nil {
		return ""
	}
	defer f.Close()
	b, err := io.ReadAll(io.LimitReader(f, noticeLimit))
	if err != nil || strings.Contains(string(b), noticeBlank) {
		return ""
	}
	return strings.TrimSpace(strings.TrimPrefix(string(b), "\ufeff"))
}

func (n Notice) handle(c *gin.Context) {
	text := n.Text()
	if text == "" {
		c.JSON(http.StatusNotFound, gin.H{"error": "there is no notice"})
		return
	}
	c.JSON(http.StatusOK, gin.H{"text": text})
}
