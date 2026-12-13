package node

import (
	"crypto/ecdsa"
	"crypto/sha256"
	"crypto/subtle"
	"crypto/x509"
	"encoding/base64"
	"errors"
	"fmt"
	"net/http"
	"strconv"
	"time"

	"github.com/gin-gonic/gin"
	"go.uber.org/zap"

	"uzek.local/control-plane/internal/auth"
)

// Enrollment: how an agent registers itself and gets a node token.
//
// An agent proves that it holds the private key for the public key it sends
// by signing a short message with it (ECDSA P-256, SHA-256, ASN.1/DER):
//
//	"uzak-ekran-register\n" + node_id + "\n" + public_key + "\n" + timestamp
//
// timestamp is Unix seconds and must be within SignatureMaxSkew of the server
// clock. The public key is the base64 SubjectPublicKeyInfo (DER) that the
// Windows agent's setup wizard writes to appsettings.json.
//
// Rules:
//   - X-Enrollment-Key (or the JSON field enrollment_key) must match the
//     configured enrollment key. Without a configured key registration is
//     closed (503, code enrollment_closed), unless AllowOpen is set for
//     development.
//   - A signature, when sent, must be valid.
//   - A node ID that is already registered can only be registered again with
//     a valid signature, so knowing a node's ID and public key is not enough
//     to obtain its token.
//   - With RequireSignature, every registration must be signed.

// SignatureMaxSkew is how far the signed timestamp may be from server time.
const SignatureMaxSkew = 5 * time.Minute

const registerSignaturePrefix = "uzak-ekran-register"

var (
	ErrBadSignature      = errors.New("invalid registration signature")
	ErrSignatureRequired = errors.New("registration must be signed with the node's private key")
	ErrStaleSignature    = errors.New("registration timestamp is too far from server time")
)

// RegisterSignedMessage returns the bytes an agent signs.
func RegisterSignedMessage(nodeID, publicKey string, timestamp int64) []byte {
	return []byte(registerSignaturePrefix + "\n" + nodeID + "\n" + publicKey + "\n" + strconv.FormatInt(timestamp, 10))
}

// VerifyRegisterSignature checks sig (base64 DER ECDSA) over the register
// message using publicKey (base64 SPKI DER, P-256).
func VerifyRegisterSignature(nodeID, publicKey string, timestamp int64, sig string, now time.Time) error {
	skew := now.Sub(time.Unix(timestamp, 0))
	if skew < 0 {
		skew = -skew
	}
	if skew > SignatureMaxSkew {
		return ErrStaleSignature
	}
	der, err := base64.StdEncoding.DecodeString(publicKey)
	if err != nil {
		return fmt.Errorf("%w: public key is not base64", ErrBadSignature)
	}
	pub, err := x509.ParsePKIXPublicKey(der)
	if err != nil {
		return fmt.Errorf("%w: public key is not a SubjectPublicKeyInfo", ErrBadSignature)
	}
	ec, ok := pub.(*ecdsa.PublicKey)
	if !ok {
		return fmt.Errorf("%w: public key is not ECDSA", ErrBadSignature)
	}
	rawSig, err := base64.StdEncoding.DecodeString(sig)
	if err != nil {
		return fmt.Errorf("%w: signature is not base64", ErrBadSignature)
	}
	digest := sha256.Sum256(RegisterSignedMessage(nodeID, publicKey, timestamp))
	if !ecdsa.VerifyASN1(ec, digest[:], rawSig) {
		return ErrBadSignature
	}
	return nil
}

// EnrollOptions configures EnrollHandler.
type EnrollOptions struct {
	// EnrollmentKey is the key every registration must carry. Empty:
	// registration is closed, unless AllowOpen.
	EnrollmentKey string
	// AllowOpen accepts registrations without a key when EnrollmentKey is
	// empty. Development only: anyone who reaches /register can enroll.
	AllowOpen        bool
	RequireSignature bool
	TokenTTL         time.Duration
	Now              func() time.Time // for tests; defaults to time.Now
}

// Enrollment key errors. Both a missing and a wrong key answer 401 with
// code enrollment_key (agents before this change know that code); the
// message tells them apart.
const (
	msgEnrollmentClosed      = "node registration is closed: the control plane has no enrollment key (set UZEK_ENROLLMENT_KEY on the server)"
	msgEnrollmentKeyRequired = "enrollment key required: send the control plane's UZEK_ENROLLMENT_KEY as X-Enrollment-Key"
	msgEnrollmentKeyInvalid  = "invalid enrollment key"
)

// checkEnrollmentKey returns 0 when got is acceptable, else the HTTP status
// and JSON body to answer with.
//
// Without a configured key, registration is closed: 503 tells clients that
// the server needs a change, and agents keep retrying with backoff until it
// has a key, instead of giving up.
func checkEnrollmentKey(opts EnrollOptions, got string) (int, gin.H) {
	want := opts.EnrollmentKey
	switch {
	case want == "" && opts.AllowOpen:
		return 0, nil
	case want == "":
		return http.StatusServiceUnavailable, gin.H{"error": msgEnrollmentClosed, "code": "enrollment_closed"}
	case got == "":
		return http.StatusUnauthorized, gin.H{"error": msgEnrollmentKeyRequired, "code": "enrollment_key"}
	case subtle.ConstantTimeCompare([]byte(got), []byte(want)) != 1:
		return http.StatusUnauthorized, gin.H{"error": msgEnrollmentKeyInvalid, "code": "enrollment_key"}
	}
	return 0, nil
}

// EnrollHandler serves POST /api/v1/register.
func EnrollHandler(registry *Registry, authMgr *auth.Manager, opts EnrollOptions, log *zap.SugaredLogger) gin.HandlerFunc {
	now := opts.Now
	if now == nil {
		now = time.Now
	}
	return func(c *gin.Context) {
		var req struct {
			NodeID        string `json:"node_id" binding:"required"`
			PublicKey     string `json:"public_key" binding:"required"`
			Hostname      string `json:"hostname"`
			EnrollmentKey string `json:"enrollment_key"`
			Timestamp     int64  `json:"timestamp"`
			Signature     string `json:"signature"`
		}
		if err := c.ShouldBindJSON(&req); err != nil {
			c.JSON(http.StatusBadRequest, gin.H{"error": err.Error()})
			return
		}
		if len(req.NodeID) > 128 || len(req.PublicKey) > 1024 || len(req.Hostname) > 255 {
			c.JSON(http.StatusBadRequest, gin.H{"error": "field too long"})
			return
		}

		got := c.GetHeader("X-Enrollment-Key")
		if got == "" {
			got = req.EnrollmentKey
		}
		if status, body := checkEnrollmentKey(opts, got); status != 0 {
			log.Warnw("Node registration rejected", "code", body["code"], "reason", body["error"], "nodeID", req.NodeID, "ip", c.ClientIP())
			c.JSON(status, body)
			return
		}

		signed := false
		if req.Signature != "" {
			if err := VerifyRegisterSignature(req.NodeID, req.PublicKey, req.Timestamp, req.Signature, now()); err != nil {
				log.Warnw("Node registration rejected: bad signature", "nodeID", req.NodeID, "ip", c.ClientIP(), "error", err)
				code := "signature"
				if errors.Is(err, ErrStaleSignature) {
					code = "clock_skew"
				}
				c.JSON(http.StatusUnauthorized, gin.H{"error": err.Error(), "code": code})
				return
			}
			signed = true
		}

		if !signed {
			_, exists := registry.Get(req.NodeID)
			if opts.RequireSignature || exists {
				log.Warnw("Node registration rejected: unsigned", "nodeID", req.NodeID, "exists", exists, "ip", c.ClientIP())
				c.JSON(http.StatusUnauthorized, gin.H{"error": ErrSignatureRequired.Error(), "code": "signature_required"})
				return
			}
			log.Warnw("Unsigned node registration accepted (legacy agent); set auth.require_node_signature to refuse these",
				"nodeID", req.NodeID, "ip", c.ClientIP())
		}

		node, err := registry.RegisterSimple(req.NodeID, req.PublicKey, req.Hostname)
		if err != nil {
			code := "conflict"
			if errors.Is(err, ErrNodeIDTaken) {
				code = "node_id_taken"
			} else if errors.Is(err, ErrPublicKeyTaken) {
				code = "public_key_taken"
			}
			c.JSON(http.StatusConflict, gin.H{"error": err.Error(), "code": code})
			return
		}

		accessToken, refreshToken, err := authMgr.GenerateToken(node.ID)
		if err != nil {
			c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to generate token"})
			return
		}

		c.JSON(http.StatusOK, gin.H{
			"node_id":       node.ID,
			"access_token":  accessToken,
			"refresh_token": refreshToken,
			"token_type":    "Bearer",
			"expires_in":    int64(opts.TokenTTL.Seconds()),
		})
	}
}
