/** @type {import('next').NextConfig} */
const nextConfig = {
  reactStrictMode: true,
  // output: 'standalone', // Disable standalone to fix static asset serving
  experimental: {
    optimizePackageImports: ['lucide-react'],
  },
  // Panel next/image kullanmıyor. Açık kalırsa /_next/image giriş istemeden, verilen her
  // adresi indirip belleğe alır.
  images: { unoptimized: true },
  async headers() {
    return [
      {
        source: '/:path*',
        headers: [
          {
            key: 'X-DNS-Prefetch-Control',
            value: 'on',
          },
          {
            key: 'X-Content-Type-Options',
            value: 'nosniff',
          },
          {
            key: 'Referrer-Policy',
            value: 'origin-when-cross-origin',
          },
        ],
      },
    ];
  },
  // Rewrite hedefleri `next build` sırasında routes-manifest'e yazılır; çalışma
  // anında (next start / docker run) verilen ortam değişkenleri bunları değiştirmez.
  // Docker'da adresler derleme argümanıyla gelir (bkz. Dockerfile ve
  // infra/docker/docker-compose.yml). CONTROL_PLANE_URL / DERP_URL yalnızca sunucu
  // tarafında kullanılır; NEXT_PUBLIC_* eski .env.local dosyaları için geri dönüş.
  async rewrites() {
    const controlPlane =
      process.env.CONTROL_PLANE_URL ||
      process.env.NEXT_PUBLIC_CONTROL_PLANE_URL ||
      'http://localhost:8080';
    const derp =
      process.env.DERP_URL || process.env.NEXT_PUBLIC_DERP_URL || 'http://localhost:8081';
    return [
      {
        source: '/api/control-plane/:path*',
        destination: `${controlPlane}/api/v1/:path*`,
      },
      {
        source: '/api/derp/:path*',
        destination: `${derp}/:path*`,
      },
    ];
  },
};

module.exports = nextConfig;