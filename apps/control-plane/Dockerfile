# Build stage
FROM golang:1.26-alpine AS builder

WORKDIR /app

# Install build dependencies
RUN apk add --no-cache git make

# Copy go mod files
COPY go.mod go.sum ./
COPY proto/go.mod proto/go.sum ./proto/
RUN go mod download

# Copy source code
COPY . .

# Ensure go.mod is tidy
RUN go mod tidy

# Build the binary
RUN CGO_ENABLED=0 GOOS=linux GOARCH=amd64 go build \
    -ldflags="-w -s -X main.version=${VERSION:-dev} -X main.commit=${COMMIT:-none} -X main.buildTime=${BUILD_TIME:-unknown}" \
    -o /app/control-plane ./main.go

# Final stage
FROM alpine:3.19

RUN apk add --no-cache ca-certificates tzdata wget

WORKDIR /app

# Copy binary from builder
COPY --from=builder /app/control-plane /app/control-plane

# Copy default config
COPY config.yaml /app/config.yaml

# Create non-root user
# /app/data holds mesh-state.json (the control-plane-data volume)
RUN mkdir -p /app/data && adduser -D -u 1000 appuser && chown -R appuser:appuser /app
USER appuser

EXPOSE 8080 50051

HEALTHCHECK --interval=30s --timeout=10s --start-period=10s --retries=3 \
    CMD wget -q --spider http://localhost:8080/healthz || exit 1

ENTRYPOINT ["/app/control-plane"]
CMD ["-config", "/app/config.yaml"]