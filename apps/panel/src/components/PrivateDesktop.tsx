'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { AlertTriangle, CheckCircle, Loader2, Lock, X } from 'lucide-react';
import { TOUCH_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import { useOpenComputer } from '@/hooks/useOpenComputer';
import { useSessionVideo } from '@/hooks/useSessionVideo';
import {
  PrivateDesktopError,
  WRONG_LOGIN,
  createSession,
  desktopSize,
  fetchTarget,
  releaseScreen,
  rememberUser,
  rememberedUser,
  saveAddress,
  targetProblem,
  type PrivateTarget,
} from '@/lib/privateDesktop';
import { loadGuacamole, supportedMedia, type SessionEnd } from '@/lib/privateSession';
import { isOperator, useAppStore } from '@/store';
import type { Computer } from '@/types';
import { PRIVATE_BAR_HEIGHT, PrivateScreen } from './PrivateScreen';
import { useWebRTC } from './WebRTCProvider';

/** Windows needs a moment to bring its own screen back before the agent can show it. */
const SCREEN_BACK_MS = 2000;

/**
 * The private mode: Windows Remote Desktop through the control plane (ADR-007). The
 * computer's own screen shows its lock screen meanwhile, and it works at the Windows
 * sign-in screen, where no agent runs.
 */
export function PrivateDesktop() {
  const { privateComputerId, setPrivateComputerId, getComputer } = useAppStore();
  const computer = privateComputerId ? getComputer(privateComputerId) : undefined;
  if (!computer) return null;
  return <PrivateComputer key={computer.id} computer={computer} onClose={() => setPrivateComputerId(null)} />;
}

const messageOf = (error: unknown) =>
  error instanceof PrivateDesktopError ? error.message : 'Beklenmedik bir hata oluştu.';

function PrivateComputer({ computer, onClose }: { computer: Computer; onClose: () => void }) {
  const { addNotification, privateVideo } = useAppStore();
  const operator = useAppStore(isOperator);
  const { connections, disconnect, setRecording } = useWebRTC();
  const openComputer = useOpenComputer();
  const touchDevice = useMediaQuery(TOUCH_QUERY);
  const [target, setTarget] = useState<PrivateTarget | null>(null);
  const [username, setUsername] = useState(() => rememberedUser(computer.id));
  // In memory only, so that a dropped connection can be opened again.
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [ticket, setTicket] = useState<string | null>(null);
  const [connected, setConnected] = useState(false);
  const [switching, setSwitching] = useState(false);
  const switchingRef = useRef(false);
  const { video, live, handOver } = useSessionVideo(computer, privateVideo && connected);

  const loadTarget = useCallback(async () => {
    try {
      setTarget(await fetchTarget(computer.id));
    } catch (e) {
      setTarget(null);
      setError(messageOf(e));
    }
  }, [computer.id]);
  useEffect(() => void loadTarget(), [loadTarget]);
  // Ready by the time the password is typed.
  useEffect(() => void loadGuacamole().catch(() => {}), []);

  const open = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const guac = await loadGuacamole();
      const status = connections.get(computer.id)?.status;
      if (status === 'connected' || status === 'connecting') await disconnect(computer.id);
      const box = { width: window.innerWidth, height: window.innerHeight - PRIVATE_BAR_HEIGHT };
      const session = await createSession(computer.id, {
        username: username.trim(),
        password,
        ...desktopSize(box, touchDevice),
        ...supportedMedia(guac),
        timezone: Intl.DateTimeFormat().resolvedOptions().timeZone ?? '',
      });
      rememberUser(computer.id, username.trim());
      setTicket(session.ticket);
    } catch (err) {
      setError(messageOf(err));
      void loadTarget();
    } finally {
      setBusy(false);
    }
  };

  const handleEnd = ({ code, reason }: SessionEnd) => {
    // Giving the screen back ends the session too; switchToNormal goes on from there.
    if (switchingRef.current) return;
    setConnected(false);
    if (reason === null) {
      onClose();
      return;
    }
    if (code === WRONG_LOGIN) setPassword('');
    setError(reason);
    setTicket(null);
  };

  const switchToNormal = async () => {
    switchingRef.current = true;
    setSwitching(true);
    try {
      await releaseScreen(computer.id);
    } catch (e) {
      switchingRef.current = false;
      setSwitching(false);
      addNotification({ type: 'error', title: 'Ekran geri verilemedi', message: messageOf(e) });
      return;
    }
    // With the video already coming, the normal mode's window waits for the screen itself.
    if (!handOver()) await new Promise((resolve) => setTimeout(resolve, SCREEN_BACK_MS));
    onClose();
    await openComputer(computer);
  };

  if (ticket) {
    return (
      <PrivateScreen
        name={computer.name}
        ticket={ticket}
        video={video}
        videoLive={live}
        recording={connections.get(computer.id)?.recording}
        onRecord={(on) => setRecording(computer.id, on)}
        onConnected={() => setConnected(true)}
        onEnd={handleEnd}
        onSwitchToNormal={() => void switchToNormal()}
        switching={switching}
      />
    );
  }

  const problem = target && targetProblem(target);
  const input = 'mt-1 w-full rounded-lg border border-input bg-background px-3 py-2 text-base focus:outline-none focus:ring-2 focus:ring-ring';

  return (
    <div className="fixed inset-0 z-50 flex overflow-y-auto bg-black/50 p-4">
      <div role="dialog" aria-modal="true" aria-labelledby="private-title" className="m-auto w-full max-w-md rounded-xl border border-border bg-card p-5 shadow-xl">
        <div className="flex items-start justify-between gap-3">
          <h2 id="private-title" className="flex items-center gap-2 text-lg font-semibold">
            <Lock className="h-5 w-5 text-primary" />
            Özel bağlan: {computer.name}
          </h2>
          <button type="button" onClick={onClose} className="rounded-lg p-1 hover:bg-accent" aria-label="Kapat">
            <X className="h-5 w-5" />
          </button>
        </div>
        <p className="mt-1 text-sm text-muted-foreground">
          Bilgisayarın kendi ekranı kilitli kalır; görüntüyü yalnız siz görür, yalnız siz kullanırsınız. Bilgisayar Windows giriş
          ekranındayken de çalışır.
        </p>

        {error && (
          <div role="alert" className="mt-3 flex gap-2 rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700 dark:border-red-800 dark:bg-red-950/40 dark:text-red-300">
            <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />
            <span>{error}</span>
          </div>
        )}
        {target && (
          <p className={`mt-3 flex gap-2 text-sm ${problem ? 'text-yellow-700 dark:text-yellow-300' : 'text-green-700 dark:text-green-400'}`}>
            {problem ? <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" /> : <CheckCircle className="mt-0.5 h-4 w-4 shrink-0" />}
            {problem ?? `Uzak masaüstü hazır (${target.reachable})`}
          </p>
        )}

        <form onSubmit={open} className="mt-3 space-y-3">
          <label className="block text-sm font-medium">
            Windows kullanıcısı
            <input
              value={username}
              onChange={(e) => setUsername(e.target.value)}
              className={input}
              required
              autoFocus={!username}
              autoComplete="off"
              autoCapitalize="none"
              spellCheck={false}
              placeholder="ornek@outlook.com ya da kullanıcı adı"
            />
          </label>
          <label className="block text-sm font-medium">
            Windows parolası
            <input
              type="password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              className={input}
              required
              autoFocus={!!username}
              // Not "current-password": the browser would fill in the panel's own password.
              autoComplete="new-password"
            />
          </label>
          <p className="text-xs text-muted-foreground">
            PIN değil, hesabın parolası. Microsoft hesabıyla giriliyorsa e-posta adresini ve o hesabın parolasını yazın. Parola
            kaydedilmez.
          </p>
          <button
            type="submit"
            disabled={busy || target?.enabled === false}
            className="flex w-full items-center justify-center gap-2 rounded-lg bg-primary py-2.5 font-medium text-primary-foreground hover:bg-primary/90 disabled:opacity-50"
          >
            {busy ? <Loader2 className="h-4 w-4 animate-spin" /> : <Lock className="h-4 w-4" />}
            {busy ? 'Bağlanıyor...' : 'Özel bağlan'}
          </button>
        </form>

        {target?.enabled && operator && (
          <AddressField
            key={target.manual}
            computerId={computer.id}
            target={target}
            open={!!problem}
            onSaved={() => {
              setError(null);
              void loadTarget();
            }}
          />
        )}
      </div>
    </div>
  );
}

interface AddressFieldProps {
  computerId: string;
  target: PrivateTarget;
  open: boolean;
  onSaved: () => void;
}

/** The computer's address, for one whose agent has not reported any or whose reported one is wrong. */
function AddressField({ computerId, target, open, onSaved }: AddressFieldProps) {
  const [address, setAddress] = useState(target.manual);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    setError(null);
    try {
      await saveAddress(computerId, address.trim());
      onSaved();
    } catch (err) {
      setError(messageOf(err));
    } finally {
      setSaving(false);
    }
  };

  return (
    <details className="mt-3 border-t border-border pt-3 text-sm" open={open}>
      <summary className="cursor-pointer text-muted-foreground">Bilgisayarın adresi</summary>
      <form onSubmit={save} className="mt-2 flex gap-2">
        <input
          value={address}
          onChange={(e) => setAddress(e.target.value)}
          aria-label="Bilgisayarın adresi"
          className="min-w-0 flex-1 rounded-lg border border-input bg-background px-3 py-1.5 text-base"
          placeholder={target.addresses[0] ?? '100.64.0.10'}
          autoCapitalize="none"
          spellCheck={false}
        />
        <button type="submit" disabled={saving} className="rounded-lg border border-border px-3 py-1.5 hover:bg-accent disabled:opacity-50">
          Kaydet
        </button>
      </form>
      <p className="mt-1 text-xs text-muted-foreground">Boş bırakılırsa bilgisayarın kendi bildirdiği adres kullanılır.</p>
      {error && <p role="alert" className="mt-1 text-red-700 dark:text-red-400">{error}</p>}
    </details>
  );
}
