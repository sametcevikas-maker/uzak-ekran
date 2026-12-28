import { request } from '@/lib/accounts';
import type { Beside } from '@/lib/desk';

// One mouse and keyboard for the computers that stand beside each other (ADR-021).

/** A monitor, in pixels of the computer's desktop. */
export interface KvmScreen {
  x: number;
  y: number;
  width: number;
  height: number;
  primary?: boolean;
}

/** Where a computer stands, and which ones are beside it. */
export interface KvmPlace extends Beside {
  id: string;
  x: number;
  y: number;
}

export interface KvmComputer {
  id: string;
  /** Its agent is connected and new enough. */
  ready: boolean;
  /** Someone there stopped the crossing with Ctrl+Alt+Shift+M. */
  paused: boolean;
  /** The computers that it has a connection to now. */
  linked: string[];
  /** Empty until its agent has told. */
  screens: KvmScreen[];
}

/** GET /api/v1/kvm: the computers that this account may use. */
export interface Kvm {
  on: boolean;
  places: KvmPlace[];
  computers: KvmComputer[];
}

const MESSAGES: Record<string, string> = {
  node_not_found: 'Bilgisayarlardan biri artık yok ya da onu kullanma yetkiniz kalmadı. Sayfayı yenileyin.',
  other_company: 'Yalnız aynı firmanın bilgisayarları yan yana konabilir.',
  bad_request: 'Sunucu bu dizilişi kabul etmedi. Sayfayı yenileyip yeniden deneyin.',
  storage: 'Sunucu veritabanına yazamadı; değişiklik yapılmadı.',
};

export const fetchKvm = async () => (await request('/kvm', undefined, MESSAGES)) as Kvm;

export const saveKvm = async (on: boolean, places: KvmPlace[]) =>
  (await request('/kvm', { method: 'PUT', body: JSON.stringify({ on, places }) }, MESSAGES)) as Kvm;
