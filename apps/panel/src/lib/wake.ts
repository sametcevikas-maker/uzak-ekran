import type { Computer } from '@/types';
import { getValidAccessToken } from '@/lib/auth';

// Same rewrite as lib/auth.ts: /api/control-plane/* -> <control plane>/api/v1/*
const API_BASE = '/api/control-plane';

/** A local network a computer was last on (control plane: internal/wake). */
interface WakeNetwork {
  wired?: boolean;
  /** Whether the network adapter is set to wake the computer; missing when unknown. */
  wake?: boolean;
}

function wakeNetworks(computer: Pick<Computer, 'metadata'>): WakeNetwork[] {
  try {
    const networks: unknown = JSON.parse(computer.metadata?.wake_networks ?? '[]');
    return Array.isArray(networks) ? networks : [];
  } catch {
    return [];
  }
}

/** Whether the control plane knows how to reach the computer while it sleeps. */
export const canWake = (computer: Pick<Computer, 'metadata'>) => wakeNetworks(computer).length > 0;

/** Why a computer probably did not wake up. */
export function notWokenText(computer: Pick<Computer, 'metadata'>): string {
  const networks = wakeNetworks(computer);
  if (networks.length > 0 && networks.every((n) => n.wake === false)) {
    return 'Açılmadı: bu bilgisayarın ağ kartında uyandırma kapalı.';
  }
  if (networks.length > 0 && networks.every((n) => !n.wired)) {
    return 'Açılmadı. Son bağlantısı kablosuzdu; çoğu bilgisayar kablosuzdan uyandırılamaz.';
  }
  return 'Açılmadı. Uykuda değil, tamamen kapalı olabilir ya da uyandırma ayarı kapalıdır.';
}

const ERRORS: Record<string, string> = {
  node_not_found: 'Bilgisayar bulunamadı.',
  no_address: 'Bu bilgisayarın ağ adresi bilinmiyor.',
  no_sender: 'Aynı ağda açık başka bir bilgisayar yok; sinyali onun göndermesi gerekiyor.',
  not_sent: 'Aynı ağdaki bilgisayar sinyali gönderemedi.',
  no_answer: 'Aynı ağdaki bilgisayar yanıt vermedi.',
};

/**
 * Has a computer that is awake on the same network send the waking packet, and returns that
 * computer's id, "" when it is one this account does not see. Throws with a message for the user.
 */
export async function wakeComputer(nodeId: string): Promise<string> {
  const token = await getValidAccessToken();
  if (!token) throw new Error('Oturum kapalı.');
  let res: Response;
  try {
    res = await fetch(`${API_BASE}/nodes/${encodeURIComponent(nodeId)}/wake`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}` },
    });
  } catch {
    throw new Error('Sunucuya ulaşılamadı.');
  }
  const body = (await res.json().catch(() => ({}))) as { via?: string; code?: string };
  if (res.ok) return body.via ?? '';
  throw new Error(ERRORS[body.code ?? ''] ?? `Sunucu isteği reddetti (${res.status}).`);
}
