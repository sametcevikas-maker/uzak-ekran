# Build stage
FROM golang:1.26-alpine AS builder

WORKDIR /app

RUN apk add --no-cache git make

COPY go.mod go.sum ./
RUN go mod download

COPY . .

RUN CGO_ENABLED=0 GOOS=linux GOARCH=amd64 go build \
    -ldflags="-w -s -X main.version=${VERSION:-dev} -X main.commit=${COMMIT:-none} -X main.buildTime=${BUILD_TIME:-unknown}" \
    -o /app/derp ./main.go

# Final stage
FROM alpine:3.19

RUN apk add --no-cache ca-certificates tzdata openssl

WORKDIR /app

COPY --from=builder /app/derp /app/derp
COPY config.yaml /app/config.yaml

# Generate self-signed certificate if not exists
RUN mkdir -p /app/certs && \
    if [ ! -f /app/certs/derp.crt ] || [ ! -f /app/certs/derp.key ]; then \
        openssl req -x509 -newkey rsa:2048 -keyout /app/certs/derp.key -out /app/certs/derp.crt \
            -days 365 -nodes -subj "/CN=derp.local" -addext "subjectAltName=DNS:derp.local,IP:127.0.0.1"; \
    fi

RUN adduser -D -u 1000 appuser && chown -R appuser:appuser /app
USER appuser

EXPOSE 8081 3478/udp

HEALTHCHECK --interval=30s --timeout=10s --start-period=10s --retries=3 \
    CMD wget -q --spider http://localhost:8081/healthz || exit 1

ENTRYPOINT ["/app/derp"]
CMD ["-config", "/app/config.yaml"]