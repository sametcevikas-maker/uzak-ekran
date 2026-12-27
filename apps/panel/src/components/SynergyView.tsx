'use client';

import React, { useMemo, useState } from 'react';
import { Monitor, Plus, Send } from 'lucide-react';
import { useAppStore } from '@/store';
import { useWebRTC } from './WebRTCProvider';
import { SynergyLayoutEditor } from './SynergyLayoutEditor';
import { SynergySettingsPanel } from './SynergySettingsPanel';
import { isMeshOnly } from '@/lib/computers';
import { applyPlacements, placementsOf, removeScreen, screenForComputer } from '@/lib/synergy/arrange';
import type { ScreenLayout, SynergyConfig } from '@/lib/synergy/types';

const EMPTY_LAYOUT: ScreenLayout = { screens: [], currentScreenId: '', version: 1 };

/**
 * Multi-screen (KVM) page: arrange the computers' screens and send the layout
 * and settings to every connected agent.
 */
export function SynergyView() {
  const computers = useAppStore((s) => s.computers);
  const storedLayout = useAppStore((s) => s.synergyLayout);
  const setSynergyLayout = useAppStore((s) => s.setSynergyLayout);
  const config = useAppStore((s) => s.synergyConfig);
  const updateSynergyConfig = useAppStore((s) => s.updateSynergyConfig);
  const { connections, sendSynergyLayout, sendSynergyConfig } = useWebRTC();

  const layout = storedLayout ?? EMPTY_LAYOUT;
  const [dirty, setDirty] = useState(false);
  const [status, setStatus] = useState<string | null>(null);
  const [toAdd, setToAdd] = useState('');

  const connected = useMemo(
    () => computers.filter((c) => connections.get(c.id)?.status === 'connected'),
    [computers, connections]
  );
  const onlineScreenIds = useMemo(
    () => new Set(layout.screens.filter((s) => connected.some((c) => c.hostname === s.computerId)).map((s) => s.id)),
    [layout.screens, connected]
  );
  const addable = computers.filter((c) => c.hostname && !isMeshOnly(c) && !layout.screens.some((s) => s.computerId === c.hostname));

  const changeLayout = (next: ScreenLayout) => {
    if (!next.screens.some((s) => s.id === next.currentScreenId)) {
      next = { ...next, currentScreenId: next.screens[0]?.id ?? '' };
    }
    setSynergyLayout(next);
    setDirty(true);
    setStatus(null);
  };

  const addComputer = () => {
    const computer = computers.find((c) => c.id === toAdd);
    if (!computer) return;
    const screens = [...layout.screens, screenForComputer(computer.hostname, computer.name || computer.hostname)];
    // The new screen goes to the right of the others; links are recomputed.
    changeLayout(applyPlacements({ ...layout, screens }, placementsOf(screens)));
    setToAdd('');
  };

  const changeConfig = (change: Partial<SynergyConfig>) => {
    updateSynergyConfig(change);
    setDirty(true);
    setStatus(null);
  };

  const sendToAgents = () => {
    if (!config) return;
    const fullConfig: SynergyConfig = { ...config, layout };
    for (const c of connected) {
      // Layout first: the config switches Synergy on, and it should start with the new links.
      sendSynergyLayout(c.id, layout);
      sendSynergyConfig(c.id, fullConfig);
    }
    setDirty(false);
    setStatus(`${connected.length} bilgisayara gönderildi.`);
  };

  return (
    <div className="mx-auto max-w-5xl space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-xl font-semibold flex items-center gap-2">
            <Monitor className="w-5 h-5" /> Çoklu ekran düzeni
          </h2>
          <p className="text-sm text-muted-foreground">
            Bilgisayarların ekranlarını masanızdaki gibi dizin; fare kenardan komşu ekrana geçer.
          </p>
        </div>
        <div className="flex items-center gap-3">
          {dirty && <span className="text-xs text-amber-600 dark:text-amber-400">Gönderilmemiş değişiklik var</span>}
          {status && !dirty && <span className="text-xs text-muted-foreground">{status}</span>}
          <button
            type="button"
            onClick={sendToAgents}
            disabled={connected.length === 0 || layout.screens.length === 0}
            title={connected.length === 0 ? 'Göndermek için önce bir bilgisayara bağlanın' : undefined}
            className="inline-flex items-center gap-2 rounded-lg bg-primary px-4 py-2 text-sm font-medium text-primary-foreground hover:bg-primary/90 disabled:opacity-50 disabled:cursor-not-allowed"
          >
            <Send className="w-4 h-4" />
            Bağlı bilgisayarlara gönder ({connected.length})
          </button>
        </div>
      </div>

      <section className="rounded-xl border border-border bg-card p-4 space-y-4">
        <SynergyLayoutEditor
          layout={layout}
          onLayoutChange={changeLayout}
          onRemoveScreen={(id) => changeLayout(removeScreen(layout, id))}
          onlineScreenIds={onlineScreenIds}
        />

        <div className="flex flex-wrap items-center gap-2">
          <select
            value={toAdd}
            onChange={(e) => setToAdd(e.target.value)}
            className="rounded-md border border-border bg-background px-2 py-1.5 text-sm"
            aria-label="Eklenecek bilgisayar"
          >
            <option value="">{addable.length ? 'Bilgisayar seçin…' : 'Eklenecek bilgisayar yok'}</option>
            {addable.map((c) => (
              <option key={c.id} value={c.id}>
                {c.name || c.hostname} {c.online ? '' : '(çevrimdışı)'}
              </option>
            ))}
          </select>
          <button
            type="button"
            onClick={addComputer}
            disabled={!toAdd}
            className="inline-flex items-center gap-1 rounded-md border border-border px-3 py-1.5 text-sm hover:bg-accent disabled:opacity-50"
          >
            <Plus className="w-4 h-4" /> Ekle
          </button>
          <span className="text-xs text-muted-foreground">
            Ekran boyutu varsayılan 1920×1080; seçip düzeltebilirsiniz.
          </span>
        </div>
      </section>

      <SynergySettingsPanel
        config={config ? { ...config, layout } : null}
        onConfigChange={changeConfig}
        onEnable={() => changeConfig({ enabled: true })}
        onDisable={() => changeConfig({ enabled: false })}
        onToggle={() => changeConfig({ enabled: !config?.enabled })}
        isEnabled={!!config?.enabled}
      />
    </div>
  );
}

export default SynergyView;
