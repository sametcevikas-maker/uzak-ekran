/** @type {import('next').NextConfig} */
const nextConfig = {
  reactStrictMode: true,
  // output: 'standalone', // Disable standalone to fix static asset serving
  experimental: {
    optimizePackageImports: ['lucide-react'],
  },
  images: {
    domains: ['localhost'],
    remotePatterns: [
      {
        protocol: 'https',
        hostname: '**',
      },
    ],
  },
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
  async rewrites() {
    return [
      {
        source: '/api/control-plane/:path*',
        destination: `${process.env.NEXT_PUBLIC_CONTROL_PLANE_URL || 'http://localhost:8080'}/api/v1/:path*`,
      },
      {
        source: '/api/derp/:path*',
        destination: `${process.env.NEXT_PUBLIC_DERP_URL || 'http://localhost:8081'}/:path*`,
      },
    ];
  },
};

module.exports = nextConfig;