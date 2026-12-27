'use client';

import { useAppStore } from '@/store';
import { useWebRTC } from './WebRTCProvider';
import { ComputerCard } from './ComputerCard';
import { Plus, Loader2, WifiOff, Search, Filter } from 'lucide-react';
import { useState } from 'react';
import type { Computer } from '@/types';
import { useConnectComputer, useOpenComputer } from '@/hooks/useOpenComputer';
import { useAgentRelease } from '@/hooks/useAgentRelease';
import { refreshComputers } from '@/hooks/useComputerList';
import { isPhone } from '@/lib/computers';
import { requestAgentUpdate } from '@/lib/agentUpdate';
import { deleteComputer } from '@/lib/enrollment';

export function ComputerGrid() {
  const { computers: registered, selectedComputerId, setSelectedComputerId, setPrivateComputerId, addNotification, setActiveView, setTransferTargetId } = useAppStore();
  const { disconnect, connections } = useWebRTC();
  const openComputer = useOpenComputer();
  const connectComputer = useConnectComputer();
  const latestAgent = useAgentRelease();
  const [searchQuery, setSearchQuery] = useState('');
  const [showOffline, setShowOffline] = useState(true);

  const computers = registered.filter((computer) => !isPhone(computer));
  const filteredComputers = computers.filter((computer) => {
    const matchesSearch = computer.name.toLowerCase().includes(searchQuery.toLowerCase()) ||
      computer.hostname.toLowerCase().includes(searchQuery.toLowerCase());
    const matchesStatus = showOffline || computer.online;
    return matchesSearch && matchesStatus;
  });

  const onlineCount = computers.filter((c) => c.online).length;
  const connectedCount = Array.from(connections.values()).filter((c) => c.status === 'connected').length;

  const handleConnect = async (computer: any) => {
    if (!computer.online) {
      addNotification({
        type: 'warning',
        title: 'Bilgisayar Çevrimdışı',
        message: `${computer.name} şu anda çevrimdışı. Bağlanamazsınız.`,
      });
      return;
    }

    const existingConnection = connections.get(computer.id);
    if (existingConnection?.status === 'connected') {
      await disconnect(computer.id);
      return;
    }

    await openComputer(computer);
  };

  /** A tap on the card itself, not on its button: opens the remote screen. */
  const handleOpen = (computer: any) => {
    const status = connections.get(computer.id)?.status;
    if (status === 'connected' || status === 'connecting') setSelectedComputerId(computer.id);
    else void handleConnect(computer);
  };

  const handleUpdate = async (computer: { id: string; name: string }, version: string) => {
    try {
      await requestAgentUpdate(computer.id, version);
      await refreshComputers();
    } catch (error) {
      addNotification({
        type: 'error',
        title: 'Güncelleme başlatılamadı',
        message: `${computer.name}: ${error instanceof Error ? error.message : 'Sunucuya ulaşılamadı.'}`,
      });
    }
  };

  /** The file transfer page, on a session with this computer; the remote screen stays closed. */
  const handleFiles = async (computer: Computer) => {
    const status = connections.get(computer.id)?.status;
    if (status !== 'connected' && status !== 'connecting' && !(await connectComputer(computer))) return;
    setTransferTargetId(computer.id);
    setActiveView('transfers');
  };

  const handleRemove = async (computer: Computer) => {
    try {
      await deleteComputer(computer.id);
      if (connections.has(computer.id)) disconnect(computer.id);
      if (selectedComputerId === computer.id) setSelectedComputerId(null);
      await refreshComputers();
    } catch (error) {
      addNotification({
        type: 'error',
        title: 'Bilgisayar kaldırılamadı',
        message: `${computer.name}: ${error instanceof Error ? error.message : 'Sunucuya ulaşılamadı.'}`,
      });
    }
  };

  const handleAddComputer = () => {
    // This will open the invite modal
    const event = new CustomEvent('open-invite-modal');
    window.dispatchEvent(event);
  };

  if (computers.length === 0) {
    return (
      <div className="flex h-full items-center justify-center">
        <div className="text-center p-8">
          <div className="w-16 h-16 mx-auto mb-4 bg-muted rounded-xl flex items-center justify-center">
            <Plus className="w-8 h-8 text-muted-foreground" />
          </div>
          <h2 className="text-xl font-semibold mb-2">Henüz bilgisayar eklenmemiş</h2>
          <p className="text-muted-foreground mb-6">
            Yeni bir bilgisayar eklemek için aşağıdaki butona tıklayın.
          </p>
          <button
            onClick={handleAddComputer}
            className="px-6 py-2.5 bg-primary text-primary-foreground rounded-lg font-medium hover:bg-primary/90 transition-colors flex items-center gap-2 mx-auto"
          >
            <Plus className="w-4 h-4" />
            Bilgisayar Ekle
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="h-full flex flex-col">
      {/* Header */}
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-4 mb-6">
        <div>
          <h2 className="text-2xl font-bold">Bilgisayarlarım</h2>
          <p className="text-muted-foreground">
            {onlineCount} çevrimiçi / {computers.length} toplam
            {connectedCount > 0 && <span className="ml-2 text-primary">· {connectedCount} bağlı</span>}
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-3">
          <div className="relative w-full sm:w-64">
            <Search className="absolute left-3 top-1/2 -translate-y-1/2 w-4 h-4 text-muted-foreground" />
            <input
              type="text"
              placeholder="Ara..."
              value={searchQuery}
              onChange={(e) => setSearchQuery(e.target.value)}
              className="w-full pl-10 pr-4 py-2 border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring"
            />
          </div>

          <label className="flex items-center gap-2 text-sm text-muted-foreground cursor-pointer">
            <input
              type="checkbox"
              checked={showOffline}
              onChange={(e) => setShowOffline(e.target.checked)}
              className="rounded border-input"
            />
            Çevrimdışılarını göster
          </label>

          <button
            onClick={handleAddComputer}
            className="px-4 py-2 bg-primary text-primary-foreground rounded-lg font-medium hover:bg-primary/90 transition-colors flex items-center gap-2"
          >
            <Plus className="w-4 h-4" />
            Ekle
          </button>
        </div>
      </div>

      {/* Grid */}
      <div className="flex-1 overflow-auto">
        <div
          className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-4"
          role="list"
          aria-label="Bilgisayar listesi"
        >
          {filteredComputers.map((computer) => (
            <ComputerCard
              key={computer.id}
              computer={computer}
              connected={connections.get(computer.id)?.status === 'connected'}
              connecting={connections.get(computer.id)?.status === 'connecting'}
              onConnect={() => handleConnect(computer)}
              onPrivateConnect={() => setPrivateComputerId(computer.id)}
              onSelect={() => handleOpen(computer)}
              selected={selectedComputerId === computer.id}
              latestAgent={latestAgent}
              onUpdate={(version) => handleUpdate(computer, version)}
              onFiles={() => handleFiles(computer)}
              onRemove={() => handleRemove(computer)}
            />
          ))}

          {/* Add Computer Card */}
          <button
            onClick={handleAddComputer}
            className="group relative border-2 border-dashed border-border rounded-xl p-6 flex flex-col items-center justify-center gap-4 hover:border-primary/50 hover:bg-accent/50 transition-all min-h-[200px]"
          >
            <div className="w-16 h-16 rounded-xl bg-muted flex items-center justify-center group-hover:bg-primary/10 transition-colors">
              <Plus className="w-8 h-8 text-muted-foreground group-hover:text-primary transition-colors" />
            </div>
            <span className="text-muted-foreground group-hover:text-foreground transition-colors font-medium">
              Yeni Bilgisayar Ekle
            </span>
            <span className="text-xs text-muted-foreground">Tek kullanımlık anahtar oluştur</span>
          </button>
        </div>

        {filteredComputers.length === 0 && computers.length > 0 && (
          <div className="text-center py-12">
            <WifiOff className="w-12 h-12 mx-auto text-muted-foreground/50 mb-4" />
            <h3 className="text-lg font-medium">Sonuç bulunamadı</h3>
            <p className="text-muted-foreground mt-1">
              {searchQuery ? 'Aramanızla eşleşen bilgisayar yok.' : 'Çevrimiçi bilgisayar bulunamadı.'}
            </p>
          </div>
        )}
      </div>
    </div>
  );
}