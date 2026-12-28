'use client';

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Loader2, Monitor, Plus, X } from 'lucide-react';
import { KvmDesk, type DeskComputer } from '@/components/KvmDesk';
import { isMeshOnly } from '@/lib/computers';
import { arrange, besides, type Box } from '@/lib/desk';
import { fetchKvm, saveKvm, type Kvm, type KvmComputer, type KvmPlace, type KvmScreen } from '@/lib/kvm';
import { useAppStore } from '@/store';
import type { Computer } from '@/types';

const POLL_MS = 3000;
const UNKNOWN: KvmScreen[] = [{ x: 0, y: 0, width: 1920, height: 1080, primary: true }];

/** The computer's monitors, moved so that the top left one starts at 0,0. */
function monitorsOf(computer?: KvmComputer) {
  const screens = computer?.screens.length ? computer.screens : UNKNOWN;
  const [left, top] = [Math.min(...screens.map((s) => s.x)), Math.min(...screens.map((s) => s.y))];
  return {
    screens: screens.map((s) => ({ ...s, x: s.x - left, y: s.y - top })),
    width: Math.max(...screens.map((s) => s.x + s.width)) - left,
    height: Math.max(...screens.map((s) => s.y + s.height)) - top,
  };
}

const sidesOf = (p: KvmPlace) => [p.left, p.right, p.up, p.down].filter((id): id is string => !!id);

/** What keeps the mouse from a computer, in words; `works` when nothing does. */
function stateOf(place: KvmPlace, kvm: Kvm, computers: Computer[]): { works: boolean; text: string } {
  const nameOf = (id: string) => computers.find((c) => c.id === id)?.name ?? id;
  const find = (id: string) => kvm.computers.find((c) => c.id === id);
  const self = find(place.id);
  if (!computers.find((c) => c.id === place.id)?.online) return { works: false, text: 'Kapalı ya da çevrimdışı' };
  if (!self?.ready) return { works: false, text: 'Bu bilgisayardaki program eski, Bilgisayarlar sayfasından güncelleyin' };
  if (kvm.places.length < 2) return { works: false, text: 'Yanına bir bilgisayar daha ekleyin' };
  if (!kvm.on) return { works: false, text: 'Geçiş kapalı' };
  if (self.paused) return { works: false, text: 'Orada Ctrl+Alt+Shift+M ile durduruldu; aynı tuşlar yeniden açar' };
  // A side leads to one computer only: of two there, the other is reached by way of its neighbour.
  if (!kvm.places.some((p) => sidesOf(p).includes(place.id))) return { works: false, text: 'Fare buraya geçemiyor: kenarı başka bir bilgisayarla paylaşıyor' };
  const beside = sidesOf(place).filter((id) => find(id)?.ready);
  if (beside.length === 0) return { works: false, text: 'Yanında açık bilgisayar yok' };
  const missing = beside.filter((id) => !self.linked.includes(id));
  if (missing.length > 0) {
    return { works: false, text: `${missing.map(nameOf).join(', ')} aranıyor. Uzun sürerse iki bilgisayar aynı ağda değildir` };
  }
  return { works: true, text: 'Hazır' };
}

/** "Çoklu Ekran": which computers stand beside each other, for one mouse and keyboard (ADR-021). */
export function KvmView() {
  const all = useAppStore((s) => s.computers);
  const [kvm, setKvm] = useState<Kvm | null>(null);
  const [error, setError] = useState('');
  const [saving, setSaving] = useState(false);
  // An answer from before a change must not undo it on the screen.
  const change = useRef(0);

  const load = useCallback(async () => {
    const at = change.current;
    try {
      const answer = await fetchKvm();
      if (at === change.current) {
        setKvm(answer);
        setError('');
      }
    } catch (err) {
      if (at === change.current) setError((err as Error).message);
    }
  }, []);

  useEffect(() => {
    void load();
    const timer = setInterval(() => !document.hidden && void load(), POLL_MS);
    return () => clearInterval(timer);
  }, [load]);

  const save = async (on: boolean, boxes: Box[]) => {
    if (!kvm) return;
    const beside = besides(boxes);
    const places = boxes.map(({ id, x, y }) => ({ id, x, y, ...beside.get(id) }));
    const at = ++change.current;
    const before = kvm;
    setKvm({ ...kvm, on, places });
    setSaving(true);
    try {
      const answer = await saveKvm(on, places);
      if (at === change.current) {
        setKvm(answer);
        setError('');
      }
    } catch (err) {
      if (at === change.current) {
        setKvm(before);
        setError((err as Error).message);
      }
    } finally {
      if (at === change.current) {
        change.current++; // what was asked for meanwhile may be older
        setSaving(false);
      }
    }
  };

  const desk = useMemo((): DeskComputer[] => {
    if (!kvm) return [];
    const computers = kvm.places.map((p) => ({
      ...monitorsOf(kvm.computers.find((c) => c.id === p.id)),
      id: p.id,
      x: p.x,
      y: p.y,
      name: all.find((c) => c.id === p.id)?.name ?? p.id,
      works: stateOf(p, kvm, all).works,
    }));
    // A monitor may have been added or changed since they were placed.
    const boxes = arrange(computers);
    return computers.map((c, i) => ({ ...c, x: boxes[i].x, y: boxes[i].y }));
  }, [kvm, all]);

  const usable = useMemo(() => all.filter((c) => !isMeshOnly(c) && kvm?.computers.some((k) => k.id === c.id)), [all, kvm]);
  const addable = usable.filter((c) => !kvm?.places.some((p) => p.id === c.id));

  const add = (id: string) => {
    if (!kvm) return;
    const { width, height } = monitorsOf(kvm.computers.find((c) => c.id === id));
    const last = desk.reduce<Box | null>((a, b) => (a && a.x + a.width >= b.x + b.width ? a : b), null);
    const box = { id, width, height, x: last ? last.x + last.width : 0, y: last?.y ?? 0 };
    // Two computers beside each other are what this page is for: no second step to switch it on.
    void save(kvm.on || desk.length === 1, [...desk, box]);
  };

  const remove = (id: string) => kvm && void save(kvm.on, arrange(desk.filter((c) => c.id !== id)));

  return (
    <div className="mx-auto max-w-4xl space-y-4">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h2 className="flex items-center gap-2 text-xl font-semibold">
            <Monitor className="h-5 w-5" /> Çoklu Ekran
          </h2>
          <p className="mt-1 text-sm text-muted-foreground">
            Yan yana duran bilgisayarları tek fare ve klavyeyle kullanın: imleç ekranın kenarını geçince öbür bilgisayarda devam eder.
          </p>
        </div>
        {kvm && kvm.places.length > 1 && (
          <button
            type="button"
            role="switch"
            aria-checked={kvm.on}
            aria-label="Fare kenardan öbür bilgisayara geçsin"
            onClick={() => void save(!kvm.on, desk)}
            className="flex shrink-0 items-center gap-2 py-1 text-sm font-medium"
          >
            {kvm.on ? 'Açık' : 'Kapalı'}
            <span className={`relative h-6 w-11 rounded-full transition-colors ${kvm.on ? 'bg-green-600' : 'bg-muted-foreground/40'}`}>
              <span className={`absolute left-0.5 top-0.5 h-5 w-5 rounded-full bg-white transition-transform ${kvm.on ? 'translate-x-5' : ''}`} />
            </span>
          </button>
        )}
      </div>

      {error && (
        <p role="alert" className="rounded-lg border border-destructive/50 bg-destructive/10 px-3 py-2 text-sm">
          {error}
        </p>
      )}

      {!kvm ? (
        !error && <Loader2 className="mx-auto h-6 w-6 animate-spin text-muted-foreground" aria-label="Yükleniyor" />
      ) : (
        <section className="space-y-4 rounded-xl border border-border bg-card p-4">
          {desk.length > 0 && (
            <>
              <p className="text-sm text-muted-foreground">Bilgisayarları masanızda durdukları gibi sürükleyin.</p>
              <KvmDesk computers={desk} onMove={(boxes) => void save(kvm.on, boxes)} />
              <ul className="divide-y divide-border">
                {kvm.places.map((p) => {
                  const name = all.find((c) => c.id === p.id)?.name ?? p.id;
                  const state = stateOf(p, kvm, all);
                  return (
                    <li key={p.id} className="flex items-center gap-3 py-2">
                      <span className={`h-2.5 w-2.5 shrink-0 rounded-full ${state.works ? 'bg-green-500' : 'bg-muted-foreground/40'}`} aria-hidden="true" />
                      <span className="min-w-0 flex-1">
                        <span className="block truncate font-medium">{name}</span>
                        <span className="block text-sm text-muted-foreground">{state.text}</span>
                      </span>
                      <button
                        type="button"
                        onClick={() => remove(p.id)}
                        aria-label={`${name} masadan çıksın`}
                        className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg text-muted-foreground hover:bg-accent"
                      >
                        <X className="h-4 w-4" />
                      </button>
                    </li>
                  );
                })}
              </ul>
            </>
          )}

          {addable.length > 0 && (
            <div className="space-y-2">
              <p className="text-sm font-medium">{desk.length === 0 ? 'Yan yana duran bilgisayarları seçin' : 'Bilgisayar ekleyin'}</p>
              <div className="flex flex-wrap gap-2">
                {addable.map((c) => (
                  <button
                    key={c.id}
                    type="button"
                    onClick={() => add(c.id)}
                    disabled={saving}
                    className="inline-flex max-w-full items-center gap-2 rounded-lg border border-border px-3 py-2 text-sm hover:bg-accent disabled:opacity-50"
                  >
                    <Plus className="h-4 w-4 shrink-0" />
                    <span className="truncate">{c.name}</span>
                  </button>
                ))}
              </div>
            </div>
          )}

          {usable.length < 2 && <p className="text-sm text-muted-foreground">Bunun için en az iki bilgisayar gerekir. Yenisini Bilgisayarlar sayfasından ekleyebilirsiniz.</p>}
        </section>
      )}

      {kvm && kvm.places.length > 1 && (
        <ul className="list-disc space-y-1 pl-5 text-sm text-muted-foreground">
          <li>Geçmek için fareyi kenarda biraz daha itin. Ekranın köşelerinden ve bir şey sürüklerken geçilmez.</li>
          <li>Klavye imlecin olduğu bilgisayarda çalışır.</li>
          <li>
            <kbd className="rounded border border-border px-1">Ctrl+Alt+Shift+M</kbd> geçişi o bilgisayarda durdurur, imleç öbür taraftaysa geri getirir. Yeniden basınca açılır.
          </li>
          <li>Kilitli ya da yönetici izni soran bilgisayara geçilmez.</li>
        </ul>
      )}
    </div>
  );
}
