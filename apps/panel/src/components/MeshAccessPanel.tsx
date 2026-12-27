'use client';

import { useCallback, useEffect, useState } from 'react';
import { useCompanies } from '@/hooks/useCompanies';
import { isOperator, useAppStore } from '@/store';
import {
  describeRule,
  fetchAclRules,
  loadMeshAccess,
  pendingMeshNodes,
  setMeshApproval,
  type AclRule,
  type MeshNode,
} from '@/lib/meshAccess';
import { AlertTriangle, CheckCircle2, Clock, Loader2, ShieldAlert, ShieldCheck } from 'lucide-react';

function formatTime(iso: string | null): string {
  if (!iso) return '-';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime()) || d.getFullYear() < 2000) return '-';
  return d.toLocaleString('tr-TR', { dateStyle: 'short', timeStyle: 'short' });
}

function meshAddress(n: MeshNode): string {
  return (n.addresses[0] ?? '').split('/')[0] || '-';
}

/**
 * Mesh VPN access: nodes waiting for approval, approved nodes and the ACL.
 * A node that has not been approved gets a mesh address but reaches no
 * other node, and no node reaches it.
 */
export function MeshAccessPanel() {
  const access = useAppStore((s) => s.meshAccess);
  const loadError = useAppStore((s) => s.meshAccessError);
  const operator = useAppStore(isOperator);
  const { labelOf } = useCompanies();
  const computers = useAppStore((s) => s.computers);
  const companyOf = (n: MeshNode) => labelOf(computers.find((c) => c.id === n.nodeId)?.company);
  const [busy, setBusy] = useState<string | null>(null);
  const [confirmRevoke, setConfirmRevoke] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [rules, setRules] = useState<AclRule[] | null>(null);
  const [rulesError, setRulesError] = useState<string | null>(null);

  const loadRules = useCallback(async () => {
    try {
      setRules(await fetchAclRules());
      setRulesError(null);
    } catch (err) {
      setRulesError(err instanceof Error ? err.message : 'Kurallar alınamadı.');
    }
  }, []);

  useEffect(() => {
    loadMeshAccess();
    if (operator) loadRules();
  }, [loadRules, operator]);

  const change = async (node: MeshNode, approve: boolean) => {
    setBusy(node.nodeId);
    setActionError(null);
    try {
      await setMeshApproval(node.nodeId, approve);
      setConfirmRevoke(null);
      await loadMeshAccess();
    } catch (err) {
      setActionError(`${node.name}: ${err instanceof Error ? err.message : 'işlem başarısız.'}`);
    } finally {
      setBusy(null);
    }
  };

  const pending = pendingMeshNodes(access);
  const approved = access ? access.nodes.filter((n) => n.approved) : [];

  return (
    <div className="max-w-6xl mx-auto space-y-6">
      <div>
        <h2 className="text-2xl font-bold mb-2">Mesh Ağı</h2>
        <p className="text-muted-foreground">
          Mesh&apos;e katılan her yeni bilgisayar siz onaylayana kadar hiçbir bilgisayara erişemez, ona da kimse erişemez.
        </p>
      </div>

      {access && !access.requireApproval && (
        <div role="alert" className="flex gap-3 p-4 rounded-lg border border-yellow-300 bg-yellow-50 text-yellow-900 dark:border-yellow-700 dark:bg-yellow-950/40 dark:text-yellow-200 text-sm">
          <ShieldAlert className="w-5 h-5 flex-shrink-0" />
          <p>
            Otomatik onay açık (<code>mesh.auto_approve</code>): kayıt anahtarını bilen her cihaz mesh&apos;e hemen katılır.
            Yalnız kapalı bir ağda kullanın.
          </p>
        </div>
      )}

      {loadError && (
        <div role="alert" className="p-3 rounded-lg border border-red-200 bg-red-50 text-red-700 dark:border-red-800 dark:bg-red-950/40 dark:text-red-300 text-sm">
          Mesh durumu alınamadı: {loadError}
        </div>
      )}
      {actionError && (
        <div role="alert" className="p-3 rounded-lg border border-red-200 bg-red-50 text-red-700 dark:border-red-800 dark:bg-red-950/40 dark:text-red-300 text-sm">
          {actionError}
        </div>
      )}

      {!access && !loadError && (
        <div className="flex items-center gap-2 text-muted-foreground">
          <Loader2 className="w-4 h-4 animate-spin" /> Yükleniyor...
        </div>
      )}

      {access && (
        <>
          <section className="bg-card border border-border rounded-xl p-6 space-y-4" aria-labelledby="mesh-pending">
            <h3 id="mesh-pending" className="flex items-center gap-2 text-lg font-semibold">
              <Clock className="w-5 h-5" />
              Onay bekleyenler ({pending.length})
            </h3>
            {pending.length === 0 ? (
              <p className="text-sm text-muted-foreground">Onay bekleyen bilgisayar yok.</p>
            ) : (
              <ul className="space-y-3">
                {pending.map((n) => (
                  <li key={n.nodeId} className="flex flex-wrap items-center justify-between gap-3 p-4 rounded-lg border border-border">
                    <div className="space-y-1">
                      <p className="font-medium">{n.name}</p>
                      <p className="text-sm text-muted-foreground">
                        {[companyOf(n), n.hostname, n.os, meshAddress(n)].filter((x) => x && x !== '-').join(' · ')}
                        {' · '}
                        {n.online ? 'çevrimiçi' : `son görülme ${formatTime(n.lastSeen)}`}
                      </p>
                      {n.name !== n.nodeId && <p className="text-xs text-muted-foreground">Kimlik: {n.nodeId}</p>}
                      {n.identityChanged && (
                        <p className="flex items-center gap-1 text-sm text-yellow-800 dark:text-yellow-300">
                          <AlertTriangle className="w-4 h-4" />
                          Daha önce onaylanmıştı ama başka bir anahtarla yeniden kaydoldu. Bunu siz yapmadıysanız onaylamayın.
                        </p>
                      )}
                    </div>
                    <button
                      onClick={() => change(n, true)}
                      disabled={busy !== null}
                      className="px-4 py-2 rounded-lg bg-primary text-primary-foreground font-medium hover:bg-primary/90 disabled:opacity-50"
                    >
                      {busy === n.nodeId ? 'Onaylanıyor...' : 'Onayla'}
                    </button>
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section className="bg-card border border-border rounded-xl p-6 space-y-4" aria-labelledby="mesh-approved">
            <h3 id="mesh-approved" className="flex items-center gap-2 text-lg font-semibold">
              <ShieldCheck className="w-5 h-5" />
              Onaylı bilgisayarlar ({approved.length})
            </h3>
            {approved.length === 0 ? (
              <p className="text-sm text-muted-foreground">
                {access.nodes.length === 0
                  ? 'Henüz mesh\'e bağlanan bilgisayar yok. Ajan kurulup mesh açıkken burada görünür.'
                  : 'Onaylı bilgisayar yok.'}
              </p>
            ) : (
              <div className="overflow-x-auto">
                <table className="w-full text-sm">
                  <thead>
                    <tr className="text-left text-muted-foreground border-b border-border">
                      <th className="py-2 pr-4 font-medium">Bilgisayar</th>
                      <th className="py-2 pr-4 font-medium">Mesh adresi</th>
                      <th className="py-2 pr-4 font-medium">Durum</th>
                      <th className="py-2 pr-4 font-medium">Onaylayan</th>
                      <th className="py-2 font-medium" />
                    </tr>
                  </thead>
                  <tbody>
                    {approved.map((n) => (
                      <tr key={n.nodeId} className="border-b border-border last:border-0">
                        <td className="py-2 pr-4">
                          <span className="font-medium">{n.name}</span>
                          <span className="text-muted-foreground">
                            {[n.os, companyOf(n)].filter(Boolean).map((x) => ` · ${x}`)}
                          </span>
                        </td>
                        <td className="py-2 pr-4 font-mono">{meshAddress(n)}</td>
                        <td className="py-2 pr-4">
                          {n.keyExpired ? (
                            <span className="text-yellow-700 dark:text-yellow-300">anahtar süresi doldu</span>
                          ) : n.online ? (
                            <span className="flex items-center gap-1 text-green-700 dark:text-green-400">
                              <CheckCircle2 className="w-4 h-4" /> çevrimiçi
                            </span>
                          ) : (
                            <span className="text-muted-foreground">çevrimdışı ({formatTime(n.lastSeen)})</span>
                          )}
                        </td>
                        <td className="py-2 pr-4 text-muted-foreground">
                          {n.approvedBy === 'auto' ? 'otomatik' : n.approvedBy || '-'}, {formatTime(n.approvedAt)}
                        </td>
                        <td className="py-2 text-right whitespace-nowrap">
                          {confirmRevoke === n.nodeId ? (
                            <span className="inline-flex gap-2">
                              <button
                                onClick={() => change(n, false)}
                                disabled={busy !== null}
                                className="px-3 py-1.5 rounded-lg bg-red-600 text-white hover:bg-red-700 disabled:opacity-50"
                              >
                                {busy === n.nodeId ? 'Kaldırılıyor...' : 'Evet, kaldır'}
                              </button>
                              <button
                                onClick={() => setConfirmRevoke(null)}
                                className="px-3 py-1.5 rounded-lg border border-border hover:bg-accent"
                              >
                                Vazgeç
                              </button>
                            </span>
                          ) : (
                            <button
                              onClick={() => setConfirmRevoke(n.nodeId)}
                              disabled={busy !== null}
                              className="px-3 py-1.5 rounded-lg border border-border hover:bg-accent disabled:opacity-50"
                              aria-label={`${n.name} onayını kaldır`}
                            >
                              Onayı kaldır
                            </button>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            <p className="text-xs text-muted-foreground">
              Onayı kaldırılan bilgisayar mesh&apos;ten hemen çıkar; adresi ve anahtarları saklanır, yeniden onaylanınca geri gelir.
            </p>
          </section>
        </>
      )}

      {operator && (
        <section className="bg-card border border-border rounded-xl p-6 space-y-3" aria-labelledby="mesh-acl">
          <h3 id="mesh-acl" className="text-lg font-semibold">
            Erişim kuralları (ACL)
          </h3>
          {rulesError && <p className="text-sm text-red-700 dark:text-red-400">Kurallar alınamadı: {rulesError}</p>}
          {rules && rules.length === 0 && (
            <p role="alert" className="text-sm text-red-700 dark:text-red-400">
              Kural yok: hiçbir bilgisayar diğerine erişemez.
            </p>
          )}
          {rules && rules.length > 0 && (
            <ol className="list-decimal list-inside space-y-1 text-sm">
              {rules.map((r, i) => (
                <li key={i}>{describeRule(r)}</li>
              ))}
            </ol>
          )}
          <p className="text-xs text-muted-foreground">
            Kurallar yukarıdan aşağı denenir, yalnız onaylı bilgisayarlara uygulanır; hiçbir kuralın izin vermediği trafik düşer.
            Kuralları control plane ayarındaki <code>policy.default_acl</code> ya da <code>POST /api/v1/policy</code> ile değiştirebilirsiniz.
            İki firmanın bilgisayarları, kurallar izin verse de birbirine erişemez.
          </p>
        </section>
      )}
    </div>
  );
}
