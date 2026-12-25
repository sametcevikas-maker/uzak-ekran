'use client';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ReactNode, useEffect, useState } from 'react';
import { useAppStore } from '@/store';
import { msUntilRefresh, refreshSession } from '@/lib/auth';
import { useTheme } from '@/hooks/useTheme';
import { WebRTCProvider } from './WebRTCProvider';
import { SocketProvider } from './SocketProvider';
import { Toaster } from './Toaster';

// Keeps the panel session alive: refreshes the access token shortly before it
// expires, and signs out sessions whose token is not a real JWT (for example a
// leftover "demo-token" from older versions of the panel).
function SessionKeeper() {
  const token = useAppStore((s) => s.auth.token);
  const authenticated = useAppStore((s) => s.auth.authenticated);
  const logout = useAppStore((s) => s.logout);

  useEffect(() => {
    if (!authenticated) return;
    const delay = msUntilRefresh(token);
    if (delay === null) {
      logout();
      return;
    }
    const id = setTimeout(() => {
      void refreshSession();
    }, delay);
    return () => clearTimeout(id);
  }, [authenticated, token, logout]);

  return null;
}

function ThemeSync() {
  useTheme(useAppStore((s) => s.settings.theme));
  return null;
}

export function Providers({ children }: { children: ReactNode }) {
  const [queryClient] = useState(
    () =>
      new QueryClient({
        defaultOptions: {
          queries: {
            staleTime: 30_000,
            retry: 1,
            refetchOnWindowFocus: false,
          },
        },
      })
  );

  return (
    <QueryClientProvider client={queryClient}>
      <ThemeSync />
      <SessionKeeper />
      <SocketProvider>
        <WebRTCProvider>
          {children}
          <Toaster />
        </WebRTCProvider>
      </SocketProvider>
    </QueryClientProvider>
  );
}