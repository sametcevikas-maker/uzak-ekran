package auth

import (
	"context"
	"crypto/rand"
	"encoding/base64"
	"errors"
	"net/http"
	"slices"
	"strings"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/golang-jwt/jwt/v5"
	"go.uber.org/zap"
	"google.golang.org/grpc"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/metadata"
	"google.golang.org/grpc/status"
	"uzek.local/control-plane/internal/config"
)

var (
	ErrInvalidToken = errors.New("invalid token")
	ErrTokenExpired = errors.New("token expired")
	ErrWrongKind    = errors.New("token not allowed for this endpoint")
)

// Token types. An access token is used to call APIs; a refresh token can only
// be exchanged for a new token pair. A ticket shows that somebody knew the
// password of an account that asks for a code too, a device token that a browser
// signed in to an account before (signin.go).
const (
	TypeAccess  = "access"
	TypeRefresh = "refresh"
	TypeTicket  = "ticket"
	TypeDevice  = "device"
)

// Subject kinds. A node is an agent running on a computer; a user is a person
// signed in to the panel; a meeting guest is a person whose account may only
// take part in meetings (ADR-010). Guests are a kind of their own, and not a
// role, so that everything written for users refuses them unless it names them.
const (
	KindNode    = "node"
	KindUser    = "user"
	KindMeeting = "meeting"
)

// Context keys set by GinMiddleware.
const (
	CtxClaims = "claims"
	CtxNodeID = "node_id"
	CtxUserID = "user_id"
)

// minSecretLen is the shortest HS256 secret accepted as-is (256 bits).
const minSecretLen = 32

// insecureSecrets are placeholder values that ship in the repository.
var insecureSecrets = map[string]bool{
	"":                        true,
	"change-me-in-production": true,
	"change-me-in-production-use-strong-random-secret": true,
}

type Claims struct {
	jwt.RegisteredClaims
	Type   string `json:"typ"`
	Kind   string `json:"kind"`
	NodeID string `json:"node_id,omitempty"`
	// NodeKey names the key pair of the computer the token was made for.
	NodeKey string `json:"node_key,omitempty"`
	Email   string `json:"email,omitempty"`
	Name    string `json:"name,omitempty"`
	Role    string `json:"role,omitempty"`
	// Password is User.passwordVersion when the token was made.
	Password int `json:"pwv,omitempty"`
}

// TokenPair is what login, refresh and node registration hand out.
type TokenPair struct {
	AccessToken  string
	RefreshToken string
	ExpiresIn    int64 // seconds until the access token expires
}

type Manager struct {
	secret     []byte
	issuer     string
	tokenTTL   time.Duration
	refreshTTL time.Duration
	log        *zap.SugaredLogger
	// nodeKey, when set, is asked about every token of a computer. It names the
	// key pair that a node ID belongs to now, false for an unknown one.
	nodeKey func(nodeID string) (string, bool)

	// users, when set, is asked about every token of a person.
	users *UserStore
}

// SetUsers lets the manager reject the tokens of deleted panel accounts, those
// from before an account's password changed, and access tokens from before its
// role changed to or from meetings only.
func (m *Manager) SetUsers(users *UserStore) { m.users = users }

// SetNodeKey lets the manager reject the tokens of deleted computers, also
// after another one has taken the node ID.
func (m *Manager) SetNodeKey(fn func(nodeID string) (string, bool)) { m.nodeKey = fn }

// currentNode reports whether the computer of a token is still there.
func (m *Manager) currentNode(c *Claims) bool {
	if m.nodeKey == nil {
		return true
	}
	key, ok := m.nodeKey(c.NodeID)
	return ok && key == c.NodeKey
}

// NewManager builds the token manager. If the configured secret is a known
// placeholder or too short, a random secret is generated for this process so
// that nobody can mint tokens with a value copied from the repository. Tokens
// then stop working when the process restarts.
func NewManager(cfg config.AuthConfig, log *zap.SugaredLogger) *Manager {
	secret := []byte(cfg.JWTSecret)
	if insecureSecrets[cfg.JWTSecret] || len(secret) < minSecretLen {
		buf := make([]byte, 32)
		if _, err := rand.Read(buf); err != nil {
			log.Fatalw("Failed to generate JWT secret", "error", err)
		}
		secret = buf
		log.Warnw("auth.jwt_secret is missing, a placeholder or shorter than 32 bytes; using a random per-process secret. " +
			"Set UZEK_JWT_SECRET (e.g. `openssl rand -base64 48`) so tokens survive restarts.")
	}
	return &Manager{
		secret:     secret,
		issuer:     cfg.Issuer,
		tokenTTL:   cfg.TokenExpiry,
		refreshTTL: cfg.RefreshExpiry,
		log:        log,
	}
}

func newJTI() string {
	buf := make([]byte, 16)
	_, _ = rand.Read(buf)
	return base64.RawURLEncoding.EncodeToString(buf)
}

func (m *Manager) sign(base Claims, typ string, ttl time.Duration, now time.Time) (string, error) {
	c := base
	c.Type = typ
	c.RegisteredClaims = jwt.RegisteredClaims{
		Subject:   base.Subject,
		Issuer:    m.issuer,
		IssuedAt:  jwt.NewNumericDate(now),
		NotBefore: jwt.NewNumericDate(now),
		ExpiresAt: jwt.NewNumericDate(now.Add(ttl)),
		ID:        newJTI(),
	}
	return jwt.NewWithClaims(jwt.SigningMethodHS256, c).SignedString(m.secret)
}

func (m *Manager) issue(base Claims) (*TokenPair, error) {
	now := time.Now()
	access, err := m.sign(base, TypeAccess, m.tokenTTL, now)
	if err != nil {
		return nil, err
	}
	refresh, err := m.sign(base, TypeRefresh, m.refreshTTL, now)
	if err != nil {
		return nil, err
	}
	return &TokenPair{AccessToken: access, RefreshToken: refresh, ExpiresIn: int64(m.tokenTTL.Seconds())}, nil
}

// GenerateToken issues a token pair for an agent node. key names its key pair,
// as SetNodeKey's function does.
func (m *Manager) GenerateToken(nodeID, key string) (string, string, error) {
	pair, err := m.issue(Claims{
		RegisteredClaims: jwt.RegisteredClaims{Subject: nodeID},
		Kind:             KindNode,
		NodeID:           nodeID,
		NodeKey:          key,
	})
	if err != nil {
		return "", "", err
	}
	return pair.AccessToken, pair.RefreshToken, nil
}

// GenerateUserToken issues a token pair for a panel user or a meeting guest.
func (m *Manager) GenerateUserToken(u *User) (*TokenPair, error) {
	return m.issue(Claims{
		RegisteredClaims: jwt.RegisteredClaims{Subject: u.ID},
		Kind:             u.kind(),
		Email:            u.Email,
		Name:             u.Name,
		Role:             u.Role,
		Password:         u.passwordVersion,
	})
}

func (m *Manager) parse(tokenString string) (*Claims, error) {
	opts := []jwt.ParserOption{
		jwt.WithValidMethods([]string{jwt.SigningMethodHS256.Alg()}),
		jwt.WithExpirationRequired(),
		jwt.WithIssuedAt(),
		jwt.WithLeeway(30 * time.Second),
	}
	if m.issuer != "" {
		opts = append(opts, jwt.WithIssuer(m.issuer))
	}
	token, err := jwt.ParseWithClaims(tokenString, &Claims{}, func(*jwt.Token) (interface{}, error) {
		return m.secret, nil
	}, opts...)
	if err != nil {
		if errors.Is(err, jwt.ErrTokenExpired) {
			return nil, ErrTokenExpired
		}
		return nil, ErrInvalidToken
	}
	claims, ok := token.Claims.(*Claims)
	if !ok || !token.Valid || claims.Subject == "" {
		return nil, ErrInvalidToken
	}
	if claims.Kind != KindNode && claims.Kind != KindUser && claims.Kind != KindMeeting {
		return nil, ErrInvalidToken
	}
	return claims, nil
}

// ValidateToken validates an access token. Refresh tokens are rejected.
func (m *Manager) ValidateToken(tokenString string) (*Claims, error) {
	claims, err := m.parse(tokenString)
	if err != nil {
		return nil, err
	}
	if claims.Type != TypeAccess {
		return nil, ErrInvalidToken
	}
	if claims.Kind == KindNode {
		if !m.currentNode(claims) {
			return nil, ErrInvalidToken
		}
	} else if m.users != nil {
		if u, ok := m.users.current(claims); !ok || u.kind() != claims.Kind {
			return nil, ErrInvalidToken
		}
	}
	return claims, nil
}

// ValidateRefreshToken validates a refresh token. Access tokens are rejected.
func (m *Manager) ValidateRefreshToken(tokenString string) (*Claims, error) {
	claims, err := m.parse(tokenString)
	if err != nil {
		return nil, err
	}
	if claims.Type != TypeRefresh {
		return nil, ErrInvalidToken
	}
	return claims, nil
}

// RefreshToken exchanges a node refresh token for a new pair.
func (m *Manager) RefreshToken(refreshTokenString string) (string, string, error) {
	claims, err := m.ValidateRefreshToken(refreshTokenString)
	if err != nil {
		return "", "", err
	}
	if claims.Kind != KindNode {
		return "", "", ErrWrongKind
	}
	if !m.currentNode(claims) {
		return "", "", ErrInvalidToken
	}
	return m.GenerateToken(claims.NodeID, claims.NodeKey)
}

// ---- gRPC ----

// grpcPublicMethods can be called without a token.
var grpcPublicMethods = map[string]bool{
	"/grpc.health.v1.Health/Check": true,
	"/grpc.health.v1.Health/Watch": true,
	"/grpc.health.v1.Health/List":  true,
}

type claimsCtxKey struct{}

// ClaimsFromContext returns the claims a gRPC interceptor attached.
func ClaimsFromContext(ctx context.Context) (*Claims, bool) {
	c, ok := ctx.Value(claimsCtxKey{}).(*Claims)
	return c, ok
}

func (m *Manager) authenticateGRPC(ctx context.Context, method string) (context.Context, error) {
	if grpcPublicMethods[method] {
		return ctx, nil
	}
	md, ok := metadata.FromIncomingContext(ctx)
	if !ok {
		return nil, status.Error(codes.Unauthenticated, "missing metadata")
	}
	vals := md.Get("authorization")
	if len(vals) == 0 {
		return nil, status.Error(codes.Unauthenticated, "missing authorization")
	}
	raw, ok := bearer(vals[0])
	if !ok {
		return nil, status.Error(codes.Unauthenticated, "invalid authorization")
	}
	claims, err := m.ValidateToken(raw)
	if err != nil {
		return nil, status.Error(codes.Unauthenticated, err.Error())
	}
	return context.WithValue(ctx, claimsCtxKey{}, claims), nil
}

func (m *Manager) UnaryInterceptor() grpc.UnaryServerInterceptor {
	return func(ctx context.Context, req interface{}, info *grpc.UnaryServerInfo, handler grpc.UnaryHandler) (interface{}, error) {
		ctx, err := m.authenticateGRPC(ctx, info.FullMethod)
		if err != nil {
			return nil, err
		}
		return handler(ctx, req)
	}
}

type wrappedStream struct {
	grpc.ServerStream
	ctx context.Context
}

func (w *wrappedStream) Context() context.Context { return w.ctx }

func (m *Manager) StreamInterceptor() grpc.StreamServerInterceptor {
	return func(srv interface{}, ss grpc.ServerStream, info *grpc.StreamServerInfo, handler grpc.StreamHandler) error {
		ctx, err := m.authenticateGRPC(ss.Context(), info.FullMethod)
		if err != nil {
			return err
		}
		return handler(srv, &wrappedStream{ServerStream: ss, ctx: ctx})
	}
}

// ---- HTTP ----

func bearer(header string) (string, bool) {
	parts := strings.SplitN(strings.TrimSpace(header), " ", 2)
	if len(parts) != 2 || !strings.EqualFold(parts[0], "bearer") || strings.TrimSpace(parts[1]) == "" {
		return "", false
	}
	return strings.TrimSpace(parts[1]), true
}

// GinMiddleware requires a valid access token of any kind.
func (m *Manager) GinMiddleware() gin.HandlerFunc {
	return func(c *gin.Context) {
		authHeader := c.GetHeader("Authorization")
		if authHeader == "" {
			c.AbortWithStatusJSON(http.StatusUnauthorized, gin.H{"error": "missing authorization header"})
			return
		}
		raw, ok := bearer(authHeader)
		if !ok {
			c.AbortWithStatusJSON(http.StatusUnauthorized, gin.H{"error": "invalid authorization header"})
			return
		}
		claims, err := m.ValidateToken(raw)
		if err != nil {
			msg := "invalid token"
			if errors.Is(err, ErrTokenExpired) {
				msg = "token expired"
			}
			c.AbortWithStatusJSON(http.StatusUnauthorized, gin.H{"error": msg})
			return
		}
		c.Set(CtxClaims, claims)
		if claims.Kind == KindNode {
			c.Set(CtxNodeID, claims.NodeID)
		} else {
			c.Set(CtxUserID, claims.Subject)
		}
		c.Next()
	}
}

// RequireKind must run after GinMiddleware; it rejects tokens of other kinds.
func RequireKind(kinds ...string) gin.HandlerFunc {
	return func(c *gin.Context) {
		v, ok := c.Get(CtxClaims)
		claims, _ := v.(*Claims)
		if !ok || claims == nil || !slices.Contains(kinds, claims.Kind) {
			c.AbortWithStatusJSON(http.StatusForbidden, gin.H{"error": "forbidden"})
			return
		}
		c.Next()
	}
}
