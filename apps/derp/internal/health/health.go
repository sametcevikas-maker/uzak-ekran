package health

import (
	"encoding/json"
	"net/http"

	"go.uber.org/zap"

	"uzek.local/derp/derpserver"
)

type Handler struct {
	server *derpserver.Server
	log    *zap.SugaredLogger
}

func NewHandler(s *derpserver.Server, log *zap.SugaredLogger) *Handler {
	return &Handler{
		server: s,
		log:    log,
	}
}

func (h *Handler) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Content-Type", "application/json")
	_ = json.NewEncoder(w).Encode(map[string]any{
		"status":     "ok",
		"clients":    h.server.ClientCount(),
		"public_key": h.server.PublicKey().String(),
	})
}
