'use client';

import { useCallback, useEffect, useMemo, useState } from 'react';
import { AlertTriangle, ArrowLeftRight, Network, RefreshCw } from 'lucide-react';
import {
  buildLinks,
  fetchMeshPaths,
  formatAgo,
  formatBytes,
  formatLatency,
  relayHost,
  summarize,
  type LinkPath,
  type MeshLink,
  type MeshNodePaths,
  type MeshPaths,
  type MeshPeerPath,
} from '@/lib/mesh';

const POLL_MS = 5_000;

const PATH_STYLE: Record<LinkPath, { label: string; className: string; title: string }> = {
  direct: {
    label: 'Doğrudan',
    className: 'bg-green-100 text-green-800 dark:bg-green-900/40 dark:text-green-300',
    title: 'Paketler iki bilgisayar arasında doğrudan UDP ile gidiyor (NAT delindi).',
  },
  derp: {
    label: 'DERP',
    className: 'bg-amber-100 text-amber-800 dark:bg-amber-900/40 dark:text-amber-300',
    title: 'Doğrudan yol bulunamadı; paketler DERP rölesi üzerinden gidiyor (daha yavaş).',
  },
  mixed: {
    label: 'Doğrudan / DERP',
    className: 'bg-amber-100 text-amber-800 dark:bg-amber-900/40 dark:text-amber-300',
    title: 'Bir yön doğrudan, diğer yön röle üzerinden gidiyor; genelde birkaç saniye içinde ikisi de doğrudana geçer.',
  },
  none: {
    label: 'Trafik yok',
    className: 'bg-muted text-muted-foreground',
    title: 'Bu iki bilgisayar arasında henüz paket gönderilmedi; ilk pakette yol aranır.',
  },
  unknown: {
    label: 'Bilinmiyor',
    className: 'bg-muted text-muted-foreground',
    title: 'İki taraftan da güncel rapor yok (bilgisayarlar çevrimdışı olabilir).',
  },
};

export function PathBadge({ path }: { path: LinkPath }) {
  const s = PATH_STYLE[path];
  return (
    <span
      className={`inline-flex items-center whitespace-nowrap rounded-full px-2 py-0.5 text-xs font-medium ${s.className}`}
      title={s.title}
    >
      {s.label}
    </span>
  );
}

function directionText(p: MeshPeerPath | null, fresh: boolean): string {
  if (!p) return 'rapor yok';
  let text: string;
  switch (p.path) {
    case 'direct':
      text = `doğrudan${p.addr ? ` ${p.addr}` : ''}${p.latencyMs !== null ? `, ${formatLatency(p.latencyMs)}` : ''}`;
      break;
    case 'derp':
      text = `DERP${p.derp ? ` (${relayHost(p.derp)})` : ''}`;
      break;
    default:
      text = 'henüz trafik yok';
  }
  if (p.path !== 'none') text += ` · ↑${formatBytes(p.txBytes)} ↓${formatBytes(p.rxBytes)}`;
  return fresh ? text : `${text} (eski rapor)`;
}

function Direction({ from, to, p, fresh }: { from: string; to: string; p: MeshPeerPath | null; fresh: boolean }) {
  return (
    <div className={fresh ? '' : 'opacity-60'}>
      <span className="font-medium">
        {from} → {to}:
      </span>{' '}
      {directionText(p, fresh)}
    </div>
  );
}

function NodeName({ name, online }: { name: string; online: boolean }) {
  return (
    <span className="inline-flex items-center gap-2">
      <span
        className={`status-dot ${online ? 'status-connected' : 'status-disconnected'}`}
        aria-label={online ? 'çevrimiçi' : 'çevrimdışı'}
        title={online ? 'Çevrimiçi' : 'Çevrimdışı'}
      />
      <span className="font-medium">{name}</span>
    </span>
  );
}

function Tile({ label, value, hint }: { label: string; value: string; hint?: string }) {
  return (
    <div className="rounded-xl border border-border bg-card p-4">
      <div className="text-sm text-muted-foreground">{label}</div>
      <div className="mt-1 text-2xl font-semibold tabular-nums">{value}</div>
      {hint && <div className="mt-1 text-xs text-muted-foreground">{hint}</div>}
    </div>
  );
}

function LinksTable({ links, now }: { links: MeshLink[]; now: number }) {
  return (
    <div className="overflow-x-auto">
      <table className="w-full text-sm">
        <thead>
          <tr className="border-b border-border text-left text-muted-foreground">
            <th className="py-2 pr-4 font-medium">Bilgisayarlar</th>
            <th className="py-2 pr-4 font-medium">Yol</th>
            <th className="py-2 pr-4 font-medium">Gecikme</th>
            <th className="py-2 pr-4 font-medium">Son el sıkışma</th>
            <th className="py-2 font-medium">Yönler</th>
          </tr>
        </thead>
        <tbody>
          {links.map((l) => (
            <tr key={l.key} className="border-b border-border/60 align-top last:border-0">
              <td className="py-2 pr-4">
                <div className="flex flex-col gap-1">
                  <NodeName name={l.a.name} online={l.a.online} />
                  <NodeName name={l.b.name} online={l.b.online} />
                </div>
              </td>
              <td className="py-2 pr-4">
                <PathBadge path={l.path} />
              </td>
              <td className="py-2 pr-4 tabular-nums">{formatLatency(l.latencyMs)}</td>
              <td className="py-2 pr-4 whitespace-nowrap">{l.lastHandshake ? formatAgo(l.lastHandshake, now) : '—'}</td>
              <td className="py-2 text-xs text-muted-foreground space-y-0.5">
                <Direction from={l.a.name} to={l.b.name} p={l.ab} fresh={l.abFresh} />
                <Direction from={l.b.name} to={l.a.name} p={l.ba} fresh={l.baFresh} />
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function RelayCell({ node }: { node: MeshNodePaths }) {
  if (!node.reportedAt) return <span className="text-muted-foreground">—</span>;
  const home = node.relays.find((r) => r.home) ?? node.relays[0];
  if (!home) return <span className="text-muted-foreground">yok</span>;
  return (
    <span className="inline-flex items-center gap-2" title={home.url}>
      <span className={`status-dot ${home.connected ? 'status-connected' : 'status-disconnected'}`} />
      {relayHost(home.url)} {home.connected ? 'bağlı' : 'bağlı değil'}
    </span>
  );
}

function NodesTable({ nodes, now }: { nodes: MeshNodePaths[]; now: number }) {
  return (
    <div className="overflow-x-auto">
      <table className="w-full text-sm">
        <thead>
          <tr className="border-b border-border text-left text-muted-foreground">
            <th className="py-2 pr-4 font-medium">Bilgisayar</th>
            <th className="py-2 pr-4 font-medium">Mesh adresi</th>
            <th className="py-2 pr-4 font-medium">Ev rölesi</th>
            <th className="py-2 pr-4 font-medium">Eşler</th>
            <th className="py-2 font-medium">Son rapor</th>
          </tr>
        </thead>
        <tbody>
          {nodes.map((n) => {
            const direct = n.peers.filter((p) => p.path === 'direct').length;
            const relayed = n.peers.filter((p) => p.path === 'derp').length;
            return (
              <tr key={n.nodeId} className="border-b border-border/60 last:border-0">
                <td className="py-2 pr-4">
                  <NodeName name={n.name} online={n.online} />
                </td>
                <td className="py-2 pr-4 font-mono text-xs">{n.addresses[0] ?? '—'}</td>
                <td className="py-2 pr-4">
                  <RelayCell node={n} />
                </td>
                <td className="py-2 pr-4">
                  {n.reportedAt ? `${n.peers.length} eş: ${direct} doğrudan, ${relayed} DERP` : '—'}
                </td>
                <td className={`py-2 whitespace-nowrap ${n.stale ? 'text-amber-600 dark:text-amber-400' : ''}`}>
                  {n.reportedAt ? formatAgo(n.reportedAt, now) : 'rapor yok'}
                  {n.reportedAt && n.stale ? ' (eski)' : ''}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}

function Notice({ children }: { children: React.ReactNode }) {
  return (
    <div className="flex items-start gap-2 rounded-lg border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900 dark:border-amber-700 dark:bg-amber-950/40 dark:text-amber-200">
      <AlertTriangle className="mt-0.5 h-4 w-4 flex-shrink-0" />
      <div>{children}</div>
    </div>
  );
}

const ERRORS: Record<string, string> = {
  unsupported:
    'Control plane bu sürümde mesh yol bilgisi vermiyor. Control plane güncellenince bu sayfa dolacak.',
  unreachable: 'Control plane\'e ulaşılamadı. Birkaç saniye sonra yeniden denenecek.',
  error: 'Mesh durumu alınamadı.',
};

/**
 * Mesh page section: how each pair of computers reaches each other (direct
 * or through a DERP relay), the latency of direct paths, the last
 * WireGuard handshake, and each computer's relay connection. meshd reports
 * this to the control plane every 15 s and when a path changes.
 */
export function MeshView() {
  const [data, setData] = useState<MeshPaths | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [updatedAt, setUpdatedAt] = useState<number | null>(null);
  const [now, setNow] = useState(() => Date.now());

  const load = useCallback(async () => {
    setLoading(true);
    const res = await fetchMeshPaths();
    setLoading(false);
    setNow(Date.now());
    if (res.ok) {
      setData(res.data);
      setError(null);
      setUpdatedAt(Date.now());
    } else if (res.reason !== 'signed-out') {
      setError(ERRORS[res.reason] + (res.status && res.reason === 'error' ? ` (HTTP ${res.status})` : ''));
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    const tick = () => {
      if (!cancelled) load();
    };
    tick();
    const timer = setInterval(tick, POLL_MS);
    return () => {
      cancelled = true;
      clearInterval(timer);
    };
  }, [load]);

  const nodes = useMemo(() => data?.nodes ?? [], [data]);
  const links = useMemo(() => buildLinks(nodes), [nodes]);
  const summary = useMemo(() => summarize(nodes, links), [nodes, links]);
  const anyReport = nodes.some((n) => n.reportedAt);

  return (
    <div className="mx-auto max-w-6xl space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="flex items-center gap-2 text-xl font-semibold">
            <Network className="h-5 w-5" /> Mesh bağlantıları
          </h2>
          <p className="text-sm text-muted-foreground">
            Bilgisayarların birbirine doğrudan mı yoksa DERP rölesi üzerinden mi bağlandığı. Bilgisayarlar
            durumlarını 15 saniyede bir bildirir.
          </p>
        </div>
        <div className="flex items-center gap-3 text-xs text-muted-foreground">
          {updatedAt && <span>Güncellendi: {formatAgo(new Date(updatedAt).toISOString(), now)}</span>}
          <button
            type="button"
            onClick={load}
            disabled={loading}
            className="inline-flex items-center gap-1 rounded-md border border-border px-3 py-1.5 text-sm text-foreground hover:bg-accent disabled:opacity-50"
          >
            <RefreshCw className={`h-4 w-4 ${loading ? 'animate-spin' : ''}`} /> Yenile
          </button>
        </div>
      </div>

      {error && <Notice>{error}</Notice>}
      {data?.disabled && (
        <Notice>
          Mesh VPN bu control plane&apos;de kapalı: {data.disabled}. Bilgisayarlar mesh&apos;e katılmıyor.
        </Notice>
      )}

      {data && (
        <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
          <Tile label="Çevrimiçi bilgisayar" value={`${summary.online} / ${summary.nodes}`} />
          <Tile label="Doğrudan bağlantı" value={String(summary.direct)} hint="NAT delindi, en hızlı yol" />
          <Tile label="DERP üzerinden" value={String(summary.relayed)} hint="Röle üzerinden, daha yavaş" />
          <Tile label="Trafik yok / bilinmiyor" value={String(summary.noPath)} />
        </div>
      )}

      {data && nodes.length === 0 && !data.disabled && (
        <div className="rounded-xl border border-border bg-card p-8 text-center text-muted-foreground">
          Henüz mesh&apos;e katılan bilgisayar yok.
        </div>
      )}

      {data && nodes.length > 0 && !anyReport && (
        <Notice>
          Bilgisayarlar henüz yol bilgisi göndermedi. Control plane yeni başladıysa 15 saniye içinde gelir; gelmezse
          bilgisayarlardaki meshd eski sürümdür (ajan güncellenince gelir).
        </Notice>
      )}

      {links.length > 0 && (
        <section className="space-y-3 rounded-xl border border-border bg-card p-4">
          <h3 className="flex items-center gap-2 font-semibold">
            <ArrowLeftRight className="h-4 w-4" /> Bağlantılar
          </h3>
          <LinksTable links={links} now={now} />
        </section>
      )}

      {nodes.length > 0 && (
        <section className="space-y-3 rounded-xl border border-border bg-card p-4">
          <h3 className="font-semibold">Bilgisayarlar</h3>
          <NodesTable nodes={nodes} now={now} />
        </section>
      )}
    </div>
  );
}
