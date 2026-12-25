'use client';

import { useState, useRef, useEffect } from 'react';
import { Monitor, Cpu, HardDrive, MemoryStick, Wifi, WifiOff, MousePointer2, Download, Camera, Trash2, MoreVertical, AlertTriangle, CheckCircle, Loader2, Lock, RefreshCw } from 'lucide-react';
import type { Computer } from '@/types';
import { agentUpdate } from '@/lib/agentUpdate';
import { canWake } from '@/lib/wake';
import { WakeButton } from './WakeButton';

interface ComputerCardProps {
  computer: Computer;
  connected: boolean;
  connecting: boolean;
  onConnect: () => void;
  onPrivateConnect: () => void;
  onSelect: () => void;
  selected: boolean;
  /** The newest agent release, "" when unknown. */
  latestAgent: string;
  onUpdate: (version: string) => void;
}

export function ComputerCard({ computer, connected, connecting, onConnect, onPrivateConnect, onSelect, selected, latestAgent, onUpdate }: ComputerCardProps) {
  const [showMenu, setShowMenu] = useState(false);
  const [stats, setStats] = useState<Computer['stats']>();
  const menuRef = useRef<HTMLDivElement>(null);
  const cardRef = useRef<HTMLDivElement>(null);

  // Close menu when clicking outside
  useEffect(() => {
    const handleClickOutside = (event: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(event.target as Node)) {
        setShowMenu(false);
      }
    };

    if (showMenu) {
      document.addEventListener('mousedown', handleClickOutside);
    }
    return () => document.removeEventListener('mousedown', handleClickOutside);
  }, [showMenu]);

  // Update stats periodically
  useEffect(() => {
    if (connected && computer.stats) {
      setStats(computer.stats);
    }
  }, [connected, computer.stats]);

  const getOsIcon = () => {
    switch (computer.os.toLowerCase()) {
      case 'windows': return <Monitor className="w-5 h-5" />;
      case 'darwin': return <svg className="w-5 h-5" viewBox="0 0 24 24" fill="currentColor"><path d="M19 2H5c-1.1 0-2 .9-2 2v16c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zm0 18H5V4h14v16z"/></svg>;
      case 'linux': return <svg className="w-5 h-5" viewBox="0 0 24 24" fill="currentColor"><path d="M3 12l2-2h2v-4h-2l-2-2-2 2h-2v4h2zm7-7l4 4H8l4-4zm0 14l4-4H8l4 4zm9-7h-4v4h4v-4zm0 14h-4v-4h4v4z"/></svg>;
      default: return <Monitor className="w-5 h-5" />;
    }
  };

  const formatUptime = (seconds: number) => {
    const days = Math.floor(seconds / 86400);
    const hours = Math.floor((seconds % 86400) / 3600);
    const minutes = Math.floor((seconds % 3600) / 60);
    if (days > 0) return `${days}g ${hours}s`;
    if (hours > 0) return `${hours}s ${minutes}d`;
    return `${minutes}d`;
  };

  const formatBytes = (bytes: number) => {
    if (bytes === 0) return '0 B';
    const k = 1024;
    const sizes = ['B', 'KB', 'MB', 'GB', 'TB'];
    const i = Math.floor(Math.log(bytes) / Math.log(k));
    return parseFloat((bytes / Math.pow(k, i)).toFixed(1)) + ' ' + sizes[i];
  };

  const handleMenuClick = (e: React.MouseEvent, action: string) => {
    e.stopPropagation();
    setShowMenu(false);
    switch (action) {
      case 'screenshot':
        // Request screenshot
        break;
      case 'download':
        // Open file browser
        break;
      case 'remove':
        if (confirm(`${computer.name} bilgisayarını panelden kaldırmak istediğinizden emin misiniz?`)) {
          // Remove computer
        }
        break;
    }
  };

  const update = agentUpdate(computer, latestAgent);

  return (
    <div
      ref={cardRef}
      className={`computer-card relative group ${connected ? 'connected' : ''} ${!computer.online ? 'disconnected' : ''} ${selected ? 'ring-2 ring-primary' : ''}`}
      onClick={onSelect}
    >
      {/* Status Badge */}
      <div className="absolute top-3 right-3 flex items-center gap-1">
        <span className={`status-dot ${computer.online ? 'status-connected' : 'status-disconnected'}`} />
        {connected && <span className="text-xs text-primary font-medium">Bağlı</span>}
      </div>

      {/* Header */}
      <div className="flex items-start justify-between mb-4">
        <div className="flex items-center gap-3 min-w-0 flex-1">
          <div className="w-12 h-12 rounded-xl bg-primary/10 flex items-center justify-center flex-shrink-0">
            {getOsIcon()}
          </div>
          <div className="min-w-0">
            <h3 className="font-semibold truncate">{computer.name}</h3>
            <p className="text-sm text-muted-foreground truncate">{computer.hostname}</p>
          </div>
        </div>

        {/* Menu */}
        <div className="relative">
          <button
            onClick={(e) => { e.stopPropagation(); setShowMenu(!showMenu); }}
            className="p-1.5 rounded-lg hover:bg-accent transition-colors opacity-0 group-hover:opacity-100"
            aria-label="Seçenekler"
          >
            <MoreVertical className="w-4 h-4" />
          </button>

          {showMenu && (
            <div
              ref={menuRef}
              className="absolute right-0 top-full mt-1 w-40 bg-card border border-border rounded-lg shadow-lg py-1 z-10 animate-slide-down"
            >
              <button
                onClick={(e) => handleMenuClick(e, 'screenshot')}
                className="w-full px-3 py-2 text-left text-sm flex items-center gap-2 hover:bg-accent"
              >
                <Camera className="w-4 h-4" />
                Ekran Görüntüsü Al
              </button>
              <button
                onClick={(e) => handleMenuClick(e, 'download')}
                className="w-full px-3 py-2 text-left text-sm flex items-center gap-2 hover:bg-accent"
              >
                <Download className="w-4 h-4" />
                Dosya Transferi
              </button>
              <hr className="my-1 border-border" />
              <button
                onClick={(e) => handleMenuClick(e, 'remove')}
                className="w-full px-3 py-2 text-left text-sm flex items-center gap-2 hover:bg-accent text-destructive"
              >
                <Trash2 className="w-4 h-4" />
                Kaldır
              </button>
            </div>
          )}
        </div>
      </div>

      {/* Stats */}
      {stats && (
        <div className="space-y-3 mb-4 p-3 bg-muted/50 rounded-lg">
          <div className="grid grid-cols-2 gap-3">
            <div className="flex items-center gap-2">
              <Cpu className="w-4 h-4 text-muted-foreground" />
              <div className="flex-1 min-w-0">
                <div className="text-xs text-muted-foreground">CPU</div>
                <div className="flex items-center gap-1">
                  <div className="h-2 flex-1 bg-muted rounded-full overflow-hidden">
                    <div
                      className="h-full bg-primary transition-all"
                      style={{ width: `${Math.min(stats.cpuUsage, 100)}%` }}
                    />
                  </div>
                  <span className="text-xs font-mono text-foreground">{stats.cpuUsage.toFixed(0)}%</span>
                </div>
              </div>
            </div>

            <div className="flex items-center gap-2">
              <MemoryStick className="w-4 h-4 text-muted-foreground" />
              <div className="flex-1 min-w-0">
                <div className="text-xs text-muted-foreground">RAM</div>
                <div className="flex items-center gap-1">
                  <div className="h-2 flex-1 bg-muted rounded-full overflow-hidden">
                    <div
                      className="h-full bg-blue-500 transition-all"
                      style={{ width: `${Math.min(stats.memoryUsage, 100)}%` }}
                    />
                  </div>
                  <span className="text-xs font-mono text-foreground">{stats.memoryUsage.toFixed(0)}%</span>
                </div>
              </div>
            </div>
          </div>

          <div className="grid grid-cols-2 gap-3 pt-2 border-t border-border">
            {stats.diskUsage.slice(0, 2).map((disk, i) => (
              <div key={i} className="flex items-center gap-2">
                <HardDrive className="w-4 h-4 text-muted-foreground" />
                <div className="flex-1 min-w-0">
                  <div className="text-xs text-muted-foreground">{disk.mountpoint || `Disk ${i + 1}`}</div>
                  <div className="flex items-center gap-1">
                    <div className="h-2 flex-1 bg-muted rounded-full overflow-hidden">
                      <div
                        className={`h-full transition-all ${disk.percent > 90 ? 'bg-red-500' : disk.percent > 75 ? 'bg-yellow-500' : 'bg-green-500'}`}
                        style={{ width: `${Math.min(disk.percent, 100)}%` }}
                      />
                    </div>
                    <span className="text-xs font-mono text-foreground">{disk.percent.toFixed(0)}%</span>
                  </div>
                </div>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* Info Row */}
      <div className="flex items-center justify-between text-xs text-muted-foreground mb-4">
        <span className="flex items-center gap-1">
          <Wifi className="w-3 h-3" />
          {computer.online ? 'Çevrimiçi' : 'Çevrimdışı'}
        </span>
        {stats && (
          <span className="flex items-center gap-1">
            <span>↑</span>
            {formatBytes(stats.networkTx)}/s
            <span className="mx-1">·</span>
            <span>↓</span>
            {formatBytes(stats.networkRx)}/s
          </span>
        )}
      </div>

      {/* Uptime & Top Process */}
      {(stats?.uptime || stats?.topProcesses?.length) && (
        <div className="text-xs text-muted-foreground mb-4 space-y-1">
          {stats.uptime && (
            <div className="flex items-center gap-1">
              <span>⏱</span>
              <span>Çalışma süresi: {formatUptime(stats.uptime)}</span>
            </div>
          )}
          {stats.topProcesses?.[0] && (
            <div className="flex items-center gap-1 truncate">
              <span>⚙</span>
              <span>{stats.topProcesses[0].name} ({stats.topProcesses[0].cpuPercent.toFixed(1)}% CPU)</span>
            </div>
          )}
        </div>
      )}

      {/* Warning for disk space */}
      {stats?.diskUsage.some((d) => d.percent > 90) && (
        <div className="flex items-center gap-2 p-2 bg-yellow-50 border border-yellow-200 rounded-lg text-yellow-800 dark:bg-yellow-950/40 dark:border-yellow-700 dark:text-yellow-200 text-xs mb-4">
          <AlertTriangle className="w-4 h-4 flex-shrink-0" />
          <span>Disk alanı kritik seviyede!</span>
        </div>
      )}

      {/* Agent version and updating */}
      {(update.version || update.note) && (
        <div className="flex flex-wrap items-center justify-between gap-2 text-xs text-muted-foreground mb-4">
          {update.version && <span>Ajan {update.version}</span>}
          {update.offer && (
            <button
              onClick={(e) => {
                e.stopPropagation();
                if (confirm(`${computer.name}: ajan ${update.version} → ${update.offer} güncellensin mi?\n\nBağlantı yarım dakika kadar kesilir, açık oturum kapanır. Yeni sürüm bağlanamazsa eskisine dönülür.`)) {
                  onUpdate(update.offer);
                }
              }}
              className="px-2 py-1 rounded-lg border border-border font-medium text-foreground flex items-center gap-1 hover:bg-accent"
            >
              <RefreshCw className="w-3 h-3" />
              Güncelle ({update.offer})
            </button>
          )}
          {update.note && (
            <p className={`w-full flex items-start gap-1 ${update.note.tone === 'error' ? 'text-red-600 dark:text-red-400' : ''}`} role="status">
              {update.note.tone === 'busy' && <Loader2 className="w-3 h-3 mt-0.5 flex-shrink-0 animate-spin" />}
              {update.note.tone === 'error' && <AlertTriangle className="w-3 h-3 mt-0.5 flex-shrink-0" />}
              <span>{update.note.text}</span>
            </p>
          )}
        </div>
      )}

      {/* Action Buttons */}
      <div className="card-actions flex flex-wrap items-center gap-2 pt-3 border-t border-border">
        {!computer.online && canWake(computer) ? (
          <WakeButton computer={computer} />
        ) : (
          <button
            onClick={(e) => { e.stopPropagation(); onConnect(); }}
            className={`flex-1 whitespace-nowrap py-2 px-3 rounded-lg font-medium transition-colors flex items-center justify-center gap-2 ${
              connected
                ? 'bg-destructive text-destructive-foreground hover:bg-destructive/90'
                : computer.online
                  ? 'bg-primary text-primary-foreground hover:bg-primary/90'
                  : 'bg-muted text-muted-foreground cursor-not-allowed'
            }`}
            disabled={!computer.online || connecting}
          >
            {connecting && <Loader2 className="w-4 h-4 animate-spin" />}
            {connected ? (
              <>
                <MousePointer2 className="w-4 h-4" />
                Bağlantıyı Kes
              </>
            ) : computer.online ? (
              <>
                <MousePointer2 className="w-4 h-4" />
                Bağlan
              </>
            ) : (
              <>
                <WifiOff className="w-4 h-4" />
                Çevrimdışı
              </>
            )}
          </button>
        )}
        {/* Works without the agent, so also at the Windows sign-in screen. */}
        {computer.os.toLowerCase() === 'windows' && (
          <button
            onClick={(e) => { e.stopPropagation(); onPrivateConnect(); }}
            className="flex-1 whitespace-nowrap py-2 px-3 rounded-lg border border-border font-medium transition-colors flex items-center justify-center gap-2 hover:bg-accent"
            title="Bilgisayarın kendi ekranı kilitli kalır, yalnız siz görür ve kullanırsınız. Windows giriş ekranındayken de bağlanır."
          >
            <Lock className="w-4 h-4" />
            Özel bağlan
          </button>
        )}
      </div>
    </div>
  );
}