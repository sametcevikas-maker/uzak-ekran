package phones

import (
	"crypto/hmac"
	"crypto/sha256"
	"encoding/hex"
)

// Proof is meshd's answer to a client that is about to send it secrets: it
// shows that the server knows the admin token. While meshd is not running any
// local user can listen on its port; without this check that user would get
// the token and the enrollment key, and could hand out a configuration of
// their own. addr is the server's address on the connection, so that an
// answer passed on from a meshd on another port does not count.
func Proof(token, nonce, addr string) string {
	h := hmac.New(sha256.New, []byte(token))
	h.Write([]byte("meshd phones\n" + addr + "\n" + nonce))
	return hex.EncodeToString(h.Sum(nil))
}
