'use client';

import { useEffect } from 'react';
import { useAppStore } from '@/store';
import { useSocket } from '@/components/SocketProvider';
import { Sidebar } from '@/components/Sidebar';
import { ComputerGrid } from '@/components/ComputerGrid';
import { ConnectionModal } from '@/components/ConnectionModal';
import { SettingsPanel } from '@/components/SettingsPanel';
import { FileTransferPanel } from '@/components/FileTransferPanel';
import { ClipboardPanel } from '@/components/ClipboardPanel';
import { ScreenshotPanel } from '@/components/ScreenshotPanel';
import { Toolbar } from '@/components/Toolbar';
import { InviteModal } from '@/components/InviteModal';
import { Loader2, X } from 'lucide-react';

export default function Dashboard() {
  const {
    activeView,
    setActiveView,
    sidebarOpen,
    setSidebarOpen,
    auth,
    selectedComputerId,
    setSelectedComputerId,
  } = useAppStore();
  const { connected: socketConnected, connect } = useSocket();

  useEffect(() => {
    if (auth.authenticated && auth.token) {
      const url = process.env.NEXT_PUBLIC_SOCKET_URL || 'http://localhost:8080';
      connect(url, auth.token);
    }
  }, [auth.authenticated, auth.token, connect]);

  if (!auth.authenticated) {
    return <AuthScreen />;
  }

  return (
    <div className="h-screen w-full flex overflow-hidden bg-background">
      {/* Sidebar */}
      <Sidebar />

      {/* Main Content */}
      <div className={`flex-1 flex flex-col overflow-hidden transition-all ${sidebarOpen ? 'ml-64' : 'ml-20'}`}>
        {/* Top Bar */}
        <header className="h-16 border-b border-border bg-card/50 backdrop-blur-sm flex items-center justify-between px-4 z-10">
          <div className="flex items-center gap-4">
            <button
              onClick={() => setSidebarOpen(!sidebarOpen)}
              className="p-2 rounded-lg hover:bg-accent transition-colors"
              aria-label="Toggle sidebar"
            >
              <svg className="w-5 h-5" fill="none" stroke="currentColor" viewBox="0 0 24 24">
                <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M4 6h16M4 12h16M4 18h16" />
              </svg>
            </button>
            <h1 className="text-xl font-semibold">UzakEkran Panel</h1>
          </div>

          <div className="flex items-center gap-3">
            {/* Connection Status */}
            <div className="flex items-center gap-2 text-sm">
              <span
                className={`status-dot ${socketConnected ? 'status-connected' : 'status-disconnected'}`}
              />
              <span className="text-muted-foreground">
                {socketConnected ? 'Bağlı' : 'Bağlantı kesildi'}
              </span>
            </div>

            {/* User Menu */}
            <div className="flex items-center gap-2 pl-4 border-l border-border">
              <div className="w-8 h-8 rounded-full bg-primary flex items-center justify-center text-primary-foreground font-medium">
                {auth.user?.name?.[0]?.toUpperCase() || 'U'}
              </div>
              <span className="text-sm hidden sm:block">{auth.user?.name}</span>
            </div>
          </div>
        </header>

        {/* Content Area */}
        <main className="flex-1 overflow-auto p-4">
          {activeView === 'computers' && <ComputerGrid />}
          {activeView === 'settings' && <SettingsPanel />}
          {activeView === 'transfers' && <FileTransferPanel />}
          {activeView === 'clipboard' && <ClipboardPanel />}
          {activeView === 'screenshots' && <ScreenshotPanel />}
        </main>
      </div>

      {/* Modals */}
      <ConnectionModal />
      <InviteModal />

      {/* Global Toolbar (shown when connected) */}
      <Toolbar />
    </div>
  );
}

function AuthScreen() {
  const { setAuth } = useAppStore();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [twoFactor, setTwoFactor] = useState('');
  const [step, setStep] = useState<'email' | 'password' | '2fa'>('email');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setLoading(true);
    setError('');

    try {
      // TODO: Implement actual authentication
      // For now, simulate successful login
      await new Promise((resolve) => setTimeout(resolve, 1000));

      setAuth({
        authenticated: true,
        user: { id: '1', email, name: email.split('@')[0], twoFactorEnabled: false, createdAt: new Date().toISOString() },
        token: 'demo-token',
        refreshToken: 'demo-refresh',
      });
    } catch (err) {
      setError('Giriş başarısız. Lütfen tekrar deneyin.');
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="flex h-screen w-full items-center justify-center bg-gradient-to-br from-background via-background to-muted">
      <div className="w-full max-w-md p-8 bg-card border border-border rounded-xl shadow-xl">
        <div className="text-center mb-8">
          <div className="w-16 h-16 mx-auto mb-4 bg-primary rounded-xl flex items-center justify-center">
            <svg className="w-8 h-8 text-primary-foreground" fill="none" stroke="currentColor" viewBox="0 0 24 24">
              <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M9 19v-6a2 2 0 00-2-2H5a2 2 0 00-2 2v6a2 2 0 002 2h2a2 2 0 002-2zm0 0V9a2 2 0 012-2h2a2 2 0 012 2v10m-6 0a2 2 0 002 2h2a2 2 0 002-2m0 0V5a2 2 0 012-2h2a2 2 0 012 2v14a2 2 0 01-2 2h-2a2 2 0 01-2-2z" />
            </svg>
          </div>
          <h1 className="text-2xl font-bold">UzakEkran Panel</h1>
          <p className="text-muted-foreground mt-1">Giriş yaparak bilgisayarlarınızı yönetin</p>
        </div>

        <form onSubmit={handleSubmit} className="space-y-4">
          {error && (
            <div className="p-3 bg-red-50 border border-red-200 text-red-700 rounded-lg text-sm">
              {error}
            </div>
          )}

          <div>
            <label className="block text-sm font-medium mb-1">E-posta</label>
            <input
              type="email"
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              className="w-full px-4 py-2 border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring"
              placeholder="ornek@domain.com"
              required
              autoComplete="email"
            />
          </div>

          <div>
            <label className="block text-sm font-medium mb-1">Şifre</label>
            <input
              type="password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              className="w-full px-4 py-2 border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring"
              placeholder="••••••••"
              required
              autoComplete="current-password"
            />
          </div>

          {step === '2fa' && (
            <div>
              <label className="block text-sm font-medium mb-1">2FA Kodu</label>
              <input
                type="text"
                value={twoFactor}
                onChange={(e) => setTwoFactor(e.target.value)}
                className="w-full px-4 py-2 border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring text-center tracking-widest"
                placeholder="• • • • • •"
                maxLength={6}
                required
                autoComplete="one-time-code"
              />
            </div>
          )}

          <button
            type="submit"
            disabled={loading}
            className="w-full py-2.5 bg-primary text-primary-foreground rounded-lg font-medium hover:bg-primary/90 transition-colors disabled:opacity-50"
          >
            {loading ? (
              <span className="flex items-center justify-center gap-2">
                <Loader2 className="w-4 h-4 animate-spin" />
                Giriş yapılıyor...
              </span>
            ) : (
              'Giriş Yap'
            )}
          </button>
        </form>

        <p className="mt-6 text-center text-sm text-muted-foreground">
          Demo için herhangi bir e-posta ve şifre girin.
        </p>
      </div>
    </div>
  );
}

// Need to import useState
import { useState } from 'react';