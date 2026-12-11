'use client';

import { useEffect, useState } from 'react';
import { useAppStore } from '@/store';
import { useWebRTC } from './WebRTCProvider';
import { X, Search, Loader2, Monitor, Wifi, WifiOff, HelpCircle, AlertCircle } from 'lucide-react';

interface ConnectModalProps {
  isOpen: boolean;
  onClose: () => void;
  onConnect: (computerId: string) => void;
}

export function ConnectModal({ isOpen, onClose, onConnect }: ConnectModalProps) {
  const { auth } = useAppStore();
  const { connect } = useWebRTC();

  const [targetId, setTargetId] = useState('');
  const [isConnecting, setIsConnecting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [recentTargets, setRecentTargets] = useState<string[]>([]);
  const [showHistory, setShowHistory] = useState(false);

  // Load recent targets from localStorage
  useEffect(() => {
    const saved = localStorage.getItem('uzek-recent-targets');
    if (saved) {
      try {
        setRecentTargets(JSON.parse(saved));
      } catch {
        setRecentTargets([]);
      }
    }
  }, []);

  const saveRecentTarget = (id: string) => {
    const updated = [id, ...recentTargets.filter(t => t !== id)].slice(0, 10);
    setRecentTargets(updated);
    localStorage.setItem('uzek-recent-targets', JSON.stringify(updated));
  };

  const handleConnect = async () => {
    if (!targetId.trim()) {
      setError('Lütfen bir Node ID girin');
      return;
    }

    if (!auth.authenticated || !auth.token) {
      setError('Önce giriş yapmalısınız');
      return;
    }

    setIsConnecting(true);
    setError(null);

    try {
      const signalingUrl = process.env.NEXT_PUBLIC_SIGNALING_URL || 'http://localhost:8080';
      await connect(targetId.trim(), signalingUrl, auth.token!);
      saveRecentTarget(targetId.trim());
      onConnect(targetId.trim());
      onClose();
    } catch (err) {
      console.error('Connection failed:', err);
      setError(err instanceof Error ? err.message : 'Bağlantı başarısız');
    } finally {
      setIsConnecting(false);
    }
  };

  const handleKeyDown = (e: React.KeyboardEvent) => {
    if (e.key === 'Enter' && !isConnecting) {
      handleConnect();
    }
    if (e.key === 'Escape') {
      onClose();
    }
  };

  if (!isOpen) return null;

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4" onKeyDown={handleKeyDown}>
      {/* Backdrop */}
      <div
        className="fixed inset-0 bg-black/50 backdrop-blur-sm"
        onClick={onClose}
        aria-hidden="true"
      />

      {/* Modal */}
      <div className="relative w-full max-w-md bg-card rounded-2xl shadow-2xl border border-border overflow-hidden animate-in fade-in zoom-in-95 duration-200">
        {/* Header */}
        <div className="flex items-center justify-between p-6 border-b border-border">
          <div>
            <h2 className="text-2xl font-bold text-foreground">Bilgisayara Bağlan</h2>
            <p className="text-sm text-muted-foreground mt-1">
              Bağlanmak istediğiniz bilgisayarın Node ID&apos;sini girin
            </p>
          </div>
          <button
            onClick={onClose}
            className="p-2 rounded-lg hover:bg-accent transition-colors text-muted-foreground hover:text-foreground"
            aria-label="Kapat"
          >
            <svg className="w-5 h-5" fill="none" stroke="currentColor" viewBox="0 0 24 24">
              <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M6 18L18 6M6 6l12 12" />
            </svg>
          </button>
        </div>

        {/* Content */}
        <div className="p-6 space-y-5">
          {/* Error Display */}
          {error && (
            <div className="flex items-center gap-3 p-4 bg-destructive/10 border border-destructive/20 text-destructive rounded-lg">
              <AlertCircle className="w-5 h-5 flex-shrink-0" />
              <p className="text-sm">{error}</p>
            </div>
          )}

          {/* Node ID Input */}
          <div>
            <label htmlFor="node-id" className="block text-sm font-medium text-foreground mb-2">
              Node ID
            </label>
            <div className="relative">
              <input
                type="text"
                id="node-id"
                value={targetId}
                onChange={(e) => {
                  setTargetId(e.target.value);
                  setError(null);
                }}
                onKeyDown={handleKeyDown}
                placeholder="örn: DESKTOP-ABC123 veya 192.168.1.50:8080"
                className="w-full px-4 py-3 pl-11 bg-input border border-input rounded-lg text-foreground placeholder:text-muted-foreground focus:outline-none focus:ring-2 focus:ring-ring focus:border-ring transition-colors"
                autoFocus
                disabled={isConnecting}
              />
              <Search className="absolute left-3 top-1/2 -translate-y-1/2 w-5 h-5 text-muted-foreground" />
            </div>
            <p className="mt-2 text-xs text-muted-foreground">
              Node ID, hedef bilgisayarda Agent çalıştırıldığında görünür.
              <a href="#" className="underline hover:text-primary" onClick={(e) => { e.preventDefault(); setShowHistory(!showHistory); }}>
                {' '}{showHistory ? 'Gizle' : 'Göster'} son kullanılanlar
              </a>
            </p>
          </div>

          {/* Recent Targets */}
          {showHistory && recentTargets.length > 0 && (
            <div>
              <h4 className="text-sm font-medium text-foreground mb-3">Son Kullanılanlar</h4>
              <div className="flex flex-wrap gap-2">
                {recentTargets.map((id) => (
                  <button
                    key={id}
                    onClick={() => setTargetId(id)}
                    className="px-3 py-1.5 text-sm bg-muted hover:bg-accent rounded-lg text-foreground transition-colors flex items-center gap-2"
                  >
                    <Monitor className="w-3.5 h-3.5 text-muted-foreground" />
                    <span className="font-mono text-xs">{id}</span>
                  </button>
                ))}
              </div>
            </div>
          )}

          {/* Connection Methods Help */}
          <details className="group">
            <summary className="flex items-center justify-between cursor-pointer p-3 rounded-lg bg-muted hover:bg-accent transition-colors">
              <span className="text-sm font-medium text-foreground">Bağlantı Yöntemleri</span>
              <svg className="w-4 h-4 text-muted-foreground transition-transform duration-200 group-open:rotate-180" fill="none" stroke="currentColor" viewBox="0 0 24 24">
                <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M19 9l-7 7-7-7" />
              </svg>
            </summary>
            <div className="p-4 space-y-3 text-sm text-muted-foreground border-t border-border">
              <div className="space-y-2">
                <p className="font-medium text-foreground">1. Node ID ile Bağlantı (Önerilen)</p>
                <p>Hedef bilgisayarda Agent çalıştırıldığında konsolda görünen <code className="px-1.5 py-0.5 bg-background rounded text-xs">NodeId: XXXXXX</code> değerini girin.</p>
              </div>
              <div className="space-y-2">
                <p className="font-medium text-foreground">2. IP Adresi ile Bağlantı</p>
                <p>Aynı ağdaysanız: <code className="px-1.5 py-0.5 bg-background rounded text-xs">192.168.1.50</code> (varsayılan port 8080)</p>
                <p>Farklı port: <code className="px-1.5 py-0.5 bg-background rounded text-xs">192.168.1.50:9090</code></p>
              </div>
              <div className="space-y-2">
                <p className="font-medium text-foreground">3. Control Plane URL</p>
                <p>Control Plane adresi farklıysa: <code className="px-1.5 py-0.5 bg-background rounded text-xs">http://sunucu-ip:8080</code></p>
              </div>
            </div>
          </details>

          {/* Connect Button */}
          <button
            onClick={handleConnect}
            disabled={isConnecting || !targetId.trim()}
            onKeyDown={handleKeyDown}
            className="w-full py-3.5 px-6 bg-primary text-primary-foreground font-semibold rounded-lg hover:bg-primary/90 focus:outline-none focus:ring-2 focus:ring-ring focus:ring-offset-2 disabled:opacity-50 disabled:cursor-not-allowed transition-all flex items-center justify-center gap-2"
          >
            {isConnecting ? (
              <>
                <Loader2 className="w-5 h-5 animate-spin" />
                <span>Bağlanıyor...</span>
              </>
            ) : (
              <>
                <svg className="w-5 h-5" fill="none" stroke="currentColor" viewBox="0 0 24 24">
                  <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M13.828 10.172a4 4 0 00-5.656 0l-4 4a4 4 0 105.656 5.656l1.102-1.101a2 2 0 112.828 2.828l3.536 3.536a6 6 0 018.486 0l3.536-3.536a2 2 0 01-2.828-2.828l-1.102-1.101A4 4 0 0019.657 10.172z" />
                </svg>
                <span>Bağlan</span>
              </>
            )}
          </button>

          {/* Troubleshooting */}
          <div className="pt-4 border-t border-border">
            <h4 className="text-sm font-medium text-foreground mb-3">Sorun mu yaşıyorsunuz?</h4>
            <ul className="space-y-2 text-xs text-muted-foreground">
              <li className="flex items-start gap-2">
                <HelpCircle className="w-4 h-4 flex-shrink-0" />
                <span>Node ID doğru mu? Agent konsolunda <code className="px-1 bg-muted px-1 rounded">NodeId:</code> kontrol edin</span>
              </li>
              <li className="flex items-start gap-2">
                <Wifi className="w-4 h-4 flex-shrink-0" />
                <span>Her iki bilgisayarda Control Plane erişilebilir mi? (<code>http://ip:8080/healthz</code>)</span>
              </li>
              <li className="flex items-start gap-2">
                <WifiOff className="w-4 h-4 flex-shrink-0" />
                <span>Firewall 8080 portunu engelliyor mu? (Windows: <code>New-NetFirewallRule -DisplayName &quot;UzakEkran&quot; -Direction Inbound -Protocol TCP -LocalPort 8080 -Action Allow</code>)</span>
              </li>
              <li className="flex items-start gap-2">
                <AlertCircle className="w-4 h-4 flex-shrink-0" />
                <span>Aynı ağda değilseniz: TURN sunucusu veya VPN gerekebilir</span>
              </li>
            </ul>
          </div>
        </div>
      </div>
    </div>
  );
}