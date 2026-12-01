'use client';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ReactNode, useState } from 'react';
import { WebRTCProvider } from './WebRTCProvider';
import { SocketProvider } from './SocketProvider';
import { Toaster } from './Toaster';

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
      <SocketProvider>
        <WebRTCProvider>
          {children}
          <Toaster />
        </WebRTCProvider>
      </SocketProvider>
    </QueryClientProvider>
  );
}