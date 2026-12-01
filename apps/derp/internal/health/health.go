package health

import (
	"go.uber.org/zap"
	"net/http"

	"uzek.local/derp/internal/server"
)

type Handler struct {
	server *server.Server
	log    *zap.SugaredLogger
}

func NewHandler(s *server.Server, log *zap.SugaredLogger) *Handler {
	return &Handler{
		server: s,
		log:    log,
	}
}

func (h *Handler) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(http.StatusOK)
	w.Write([]byte(`{"status":"ok"}`))
}