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
	"strings"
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
// Rules (ADR-006):
//   - A registered node that signs with its own key is let in without looking
//     at the enrollment key. Its saved key may be used up or outdated.
//   - Any other registration needs a key, in X-Enrollment-Key or the JSON
//     field enrollment_key: the shared key (UZEK_ENROLLMENT_KEY) or a
//     one-time key created in the panel. With neither a shared key nor
//     storage for one-time keys, registration is closed (503, code
//     enrollment_closed), unless AllowOpen is set for development.
//   - A node deleted in the panel is refused (403, code node_blocked) until
//     it is unblocked there or brings a new one-time key.
//   - A signature, when sent, must be valid. One-time keys need one.
//   - A node ID that is already registered can only be registered again with
//     a valid signature, so knowing a node's ID and public key is not enough
//     to obtain its token.
//   - A company that has as many computers as it may gets no more (403, code
//     too_many_computers; see SetRoom).
//   - With RequireSignature, every registration must be signed.

// SignatureMaxSkew is how far the signed timestamp may be from server time.
const SignatureMaxSkew = 5 * time.Minute

// What a node's signature is for is its first line: a signature made for one
// purpose is worth nothing for another.
const (
	registerSignaturePrefix = "uzak-ekran-register"
	windowSignaturePrefix   = "uzak-ekran-window"
)

var (
	ErrBadSignature      = errors.New("invalid signature")
	ErrSignatureRequired = errors.New("registration must be signed with the node's private key")
	ErrStaleSignature    = errors.New("the signed timestamp is too far from server time")
)

// RegisterSignedMessage returns the bytes an agent signs.
func RegisterSignedMessage(nodeID, publicKey string, timestamp int64) []byte {
	return []byte(registerSignaturePrefix + "\n" + nodeID + "\n" + publicKey + "\n" + strconv.FormatInt(timestamp, 10))
}

// VerifyRegisterSignature checks sig (base64 DER ECDSA) over the register
// message using publicKey (base64 SPKI DER, P-256).
func VerifyRegisterSignature(nodeID, publicKey string, timestamp int64, sig string, now time.Time) error {
	return verifySignature(RegisterSignedMessage(nodeID, publicKey, timestamp), publicKey, timestamp, sig, now)
}

// WindowSignedMessage returns the bytes an agent signs for the program's window
// on its computer. With the signature the panel in that window proves which
// computer it runs on.
func WindowSignedMessage(nodeID string, timestamp int64) []byte {
	return []byte(windowSignaturePrefix + "\n" + nodeID + "\n" + strconv.FormatInt(timestamp, 10))
}

// VerifyWindowSignature checks sig (base64 DER ECDSA) over the window message
// with the registered node's key.
func (r *Registry) VerifyWindowSignature(nodeID string, timestamp int64, sig string, now time.Time) error {
	publicKey, ok := r.PublicKey(nodeID)
	if !ok {
		return ErrNodeNotFound
	}
	return verifySignature(WindowSignedMessage(nodeID, timestamp), publicKey, timestamp, sig, now)
}

func verifySignature(message []byte, publicKey string, timestamp int64, sig string, now time.Time) error {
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
	digest := sha256.Sum256(message)
	if !ecdsa.VerifyASN1(ec, digest[:], rawSig) {
		return ErrBadSignature
	}
	return nil
}

// EnrollOptions configures EnrollHandler.
type EnrollOptions struct {
	// EnrollmentKey is the shared key a new node may enroll with. Empty: only
	// one-time keys work, if the registry has a store for them.
	EnrollmentKey string
	// AllowOpen accepts registrations without a key when EnrollmentKey is
	// empty. Development only: anyone who reaches /register can enroll.
	AllowOpen        bool
	RequireSignature bool
	TokenTTL         time.Duration
	// Number returns the number people know a node by, empty for none. The
	// agent shows it. May be nil.
	Number func(nodeID string) string
	Now    func() time.Time // for tests; defaults to time.Now
}

// Enrollment key errors. A missing and a refused key answer 401 with code
// enrollment_key, which every agent version knows; "reason" says what is
// wrong with it (missing, unknown, or a one-time key's status).
const (
	msgEnrollmentClosed      = "node registration is closed: the control plane has no enrollment key (set UZEK_ENROLLMENT_KEY on the server)"
	msgEnrollmentKeyRequired = "enrollment key required: send a one-time key from the panel, or the control plane's UZEK_ENROLLMENT_KEY, as X-Enrollment-Key"
	msgEnrollmentKeyInvalid  = "invalid enrollment key"
	msgStorage               = "database error, try again later"

	reasonMissing = "missing"
	reasonUnknown = "unknown"
)

var oneTimeKeyMsg = map[string]string{
	KeyUsed:    "this one-time enrollment key has already been used: create a new one in the panel",
	KeyExpired: "this one-time enrollment key has expired: create a new one in the panel",
	KeyRevoked: "this one-time enrollment key was revoked: create a new one in the panel",
}

// rejection is an answer that refuses a registration.
type rejection struct {
	status int
	body   gin.H
}

func rejectKey(reason, msg string) *rejection {
	return &rejection{http.StatusUnauthorized, gin.H{"error": msg, "code": "enrollment_key", "reason": reason}}
}

// closed reports whether nobody can register, not even a known node. 503
// tells clients that the server needs a change, and agents keep retrying
// with backoff until it is made, instead of giving up.
func (o EnrollOptions) closed(registry *Registry) bool {
	return o.EnrollmentKey == "" && !o.AllowOpen && registry.persister() == nil
}

// checkEnrollmentKey says whether a new node that sent the key got may
// enroll, and on what grounds.
func checkEnrollmentKey(opts EnrollOptions, registry *Registry, got string, now time.Time) (admission, *rejection) {
	want := opts.EnrollmentKey
	if want != "" && subtle.ConstantTimeCompare([]byte(got), []byte(want)) == 1 {
		return admission{}, nil
	}
	refused := rejectKey(reasonUnknown, msgEnrollmentKeyInvalid)
	if store := registry.persister(); store != nil {
		if hash, ok := hashOneTimeKey(got); ok {
			k, err := store.FindEnrollmentKey(hash)
			if err == nil {
				status := k.Status(now)
				if status == KeyActive {
					return admission{keyHash: hash, keyID: k.ID}, nil
				}
				refused = rejectKey(status, oneTimeKeyMsg[status])
			} else if !errors.Is(err, ErrKeyNotFound) {
				registry.log.Errorw("Looking up an enrollment key failed", "error", err)
				return admission{}, &rejection{http.StatusServiceUnavailable, gin.H{"error": msgStorage, "code": "storage"}}
			}
		}
	}
	switch {
	case want == "" && opts.AllowOpen:
		return admission{}, nil
	case opts.closed(registry):
		return admission{}, &rejection{http.StatusServiceUnavailable, gin.H{"error": msgEnrollmentClosed, "code": "enrollment_closed"}}
	case got == "":
		return admission{}, rejectKey(reasonMissing, msgEnrollmentKeyRequired)
	}
	return admission{}, refused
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
		if strings.HasPrefix(req.NodeID, "user:") {
			// The signaling addresses of panel users start like this.
			c.JSON(http.StatusBadRequest, gin.H{"error": "a node ID may not start with user:"})
			return
		}

		got := c.GetHeader("X-Enrollment-Key")
		if got == "" {
			got = req.EnrollmentKey
		}
		var sigErr error
		if req.Signature != "" {
			sigErr = VerifyRegisterSignature(req.NodeID, req.PublicKey, req.Timestamp, req.Signature, now())
		}
		signed := req.Signature != "" && sigErr == nil
		reject := func(r *rejection) {
			log.Warnw("Node registration rejected", "code", r.body["code"], "reason", r.body["error"], "nodeID", req.NodeID, "ip", c.ClientIP())
			c.JSON(r.status, r.body)
		}

		knownKey, exists := registry.PublicKey(req.NodeID)
		known := exists && knownKey == req.PublicKey
		adm := admission{known: true}
		if !known || !signed || opts.closed(registry) {
			var refused *rejection
			adm, refused = checkEnrollmentKey(opts, registry, got, now())
			// A blocked computer is told so even if its key is used up; who
			// has neither a key nor the private key learns nothing.
			if adm.keyHash == "" && (signed || refused == nil) && registry.Blocked(req.PublicKey) {
				refused = &rejection{http.StatusForbidden, gin.H{"error": ErrNodeBlocked.Error(), "code": "node_blocked"}}
			}
			// A known node with a bad signature needs to hear about that (its
			// clock may be wrong), not about a key it no longer needs.
			if refused != nil && !(known && sigErr != nil) {
				reject(refused)
				return
			}
		}

		if sigErr != nil {
			code := "signature"
			if errors.Is(sigErr, ErrStaleSignature) {
				code = "clock_skew"
			}
			reject(&rejection{http.StatusUnauthorized, gin.H{"error": sigErr.Error(), "code": code}})
			return
		}

		if !signed {
			if opts.RequireSignature || exists || adm.keyHash != "" {
				reject(&rejection{http.StatusUnauthorized, gin.H{"error": ErrSignatureRequired.Error(), "code": "signature_required"}})
				return
			}
			log.Warnw("Unsigned node registration accepted (legacy agent); set auth.require_node_signature to refuse these",
				"nodeID", req.NodeID, "ip", c.ClientIP())
		}

		node, err := registry.enroll(req.NodeID, req.PublicKey, req.Hostname, adm)
		switch {
		case err == nil:
		case errors.Is(err, ErrNodeIDTaken):
			reject(&rejection{http.StatusConflict, gin.H{"error": err.Error(), "code": "node_id_taken"}})
			return
		case errors.Is(err, ErrTooManyNodes):
			reject(&rejection{http.StatusForbidden, gin.H{"error": err.Error(), "code": "too_many_computers"}})
			return
		case errors.Is(err, ErrPublicKeyTaken):
			reject(&rejection{http.StatusConflict, gin.H{"error": err.Error(), "code": "public_key_taken"}})
			return
		case errors.Is(err, ErrNodeBlocked), errors.Is(err, ErrNodeNotFound):
			// Deleted in the panel between the check and now.
			reject(&rejection{http.StatusForbidden, gin.H{"error": ErrNodeBlocked.Error(), "code": "node_blocked"}})
			return
		case errors.Is(err, ErrKeyNotUsable):
			// Another computer was faster with the same key.
			reject(rejectKey(KeyUsed, oneTimeKeyMsg[KeyUsed]))
			return
		default:
			log.Errorw("Saving a node registration failed", "nodeID", req.NodeID, "error", err)
			reject(&rejection{http.StatusServiceUnavailable, gin.H{"error": msgStorage, "code": "storage"}})
			return
		}

		accessToken, refreshToken, err := authMgr.GenerateToken(node.ID, BlockID(node.PublicKey))
		if err != nil {
			c.JSON(http.StatusInternalServerError, gin.H{"error": "failed to generate token"})
			return
		}

		answer := gin.H{
			"node_id":       node.ID,
			"access_token":  accessToken,
			"refresh_token": refreshToken,
			"token_type":    "Bearer",
			"expires_in":    int64(opts.TokenTTL.Seconds()),
		}
		if opts.Number != nil {
			if number := opts.Number(node.ID); number != "" {
				answer["number"] = number
			}
		}
		c.JSON(http.StatusOK, answer)
	}
}
