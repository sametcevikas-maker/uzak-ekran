# Next.js paneli (bağlam: apps/panel)
#   docker build -t uzakekran-panel apps/panel
# Node 22: @babel/* 8.x Node >= 22.18 istiyor (CI da Node 22 kullanıyor).
FROM node:22-alpine

WORKDIR /app

# Bağımlılıklar (peer çakışmaları için --legacy-peer-deps gerekiyor)
COPY package*.json ./
RUN npm install --legacy-peer-deps --no-audit --no-fund

# Kaynak kod
COPY . .

# Derleme zamanı adresleri. Next.js bunları `next build` sırasında sabitler;
# `docker run -e` ile sonradan verilen değerler etkisizdir.
#   CONTROL_PLANE_URL       panel sunucusunun /api/control-plane/* isteklerini ilettiği
#                           adres (konteyner ağından erişilebilir olmalı)
#   NEXT_PUBLIC_SOCKET_URL  tarayıcının Socket.IO ile bağlandığı adres (kullanıcının
#                           tarayıcısından erişilebilir olmalı)
ARG CONTROL_PLANE_URL=http://control-plane:8080
ARG NEXT_PUBLIC_SOCKET_URL=http://localhost:8080
ARG NEXT_PUBLIC_SIGNALING_URL=http://localhost:8080
ENV CONTROL_PLANE_URL=$CONTROL_PLANE_URL \
    NEXT_PUBLIC_SOCKET_URL=$NEXT_PUBLIC_SOCKET_URL \
    NEXT_PUBLIC_SIGNALING_URL=$NEXT_PUBLIC_SIGNALING_URL

# Derleme
RUN npm run build

# Root olmayan kullanıcı
RUN addgroup --system --gid 1001 nodejs \
    && adduser --system --uid 1001 nextjs \
    && chown -R nextjs:nodejs /app/.next

USER nextjs

EXPOSE 3000

ENV PORT=3000
ENV HOSTNAME="0.0.0.0"
ENV NODE_ENV=production

HEALTHCHECK --interval=30s --timeout=10s --start-period=10s --retries=3 \
    CMD wget -q --spider http://127.0.0.1:3000/api/healthz || exit 1

# next.config.js'te standalone çıktı kapalı; next start ile çalışır.
CMD ["node_modules/.bin/next", "start", "-H", "0.0.0.0", "-p", "3000"]
