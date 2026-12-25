import type { Metadata, Viewport } from 'next';
import { Inter } from 'next/font/google';
import './globals.css';
import { Providers } from '@/components/Providers';

const inter = Inter({ subsets: ['latin'] });

export const metadata: Metadata = {
  title: 'UzakEkran Panel',
  description: 'Remote Desktop Control Panel',
  icons: { icon: '/icon-192.png', apple: '/apple-icon.png' },
  // "Add to Home Screen" on a phone opens the panel without the browser's bars.
  appleWebApp: { capable: true, title: 'UzakEkran', statusBarStyle: 'black' },
  // iPhones turn anything that looks like a phone number, such as an address, into a link.
  formatDetection: { telephone: false },
};

export const viewport: Viewport = {
  // The browser's own bars and form controls match the dark panel.
  themeColor: '#020817',
  colorScheme: 'dark',
};

export default function RootLayout({
  children,
}: {
  children: React.ReactNode;
}) {
  return (
    <html lang="tr" className="dark" suppressHydrationWarning>
      <body className={inter.className}>
        <Providers>{children}</Providers>
      </body>
    </html>
  );
}