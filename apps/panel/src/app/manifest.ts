import type { MetadataRoute } from 'next';

/** Lets a phone keep the panel on its home screen and open it like an app. */
export default function manifest(): MetadataRoute.Manifest {
  return {
    name: 'UzakEkran Panel',
    short_name: 'UzakEkran',
    lang: 'tr',
    start_url: '/',
    display: 'standalone',
    background_color: '#020817',
    theme_color: '#020817',
    icons: [
      { src: '/icon-192.png', sizes: '192x192', type: 'image/png' },
      { src: '/icon-512.png', sizes: '512x512', type: 'image/png' },
    ],
  };
}
