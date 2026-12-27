# meshd ve meshctl, kiralık sunucudaki mesh düğümü için (infra/sunucu).
#   docker build --build-context derp=apps/derp -t uzakekran-meshd apps/meshd
FROM golang:1.26-alpine AS builder

# go.mod: replace uzek.local/derp => ../derp
COPY --from=derp . /src/derp
WORKDIR /src/meshd
COPY go.mod go.sum ./
RUN go mod download
COPY . .
RUN CGO_ENABLED=0 go build -trimpath -ldflags="-w -s" -o /out/ ./cmd/meshd ./cmd/meshctl

FROM alpine:3.19

# meshd TUN aygıtının adresini ve rotalarını ip(8) ile ayarlar.
RUN apk add --no-cache ca-certificates iproute2

COPY --from=builder /out/meshd /out/meshctl /usr/local/bin/

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD meshctl version >/dev/null && meshctl status >/dev/null || exit 1

ENTRYPOINT ["/usr/local/bin/meshd"]
CMD ["-config", "/etc/uzakmesh/meshd.json"]
