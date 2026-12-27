import type { RecordingStatus } from '@/lib/recordings';
import type { RemoteDisplay } from '@/lib/displays';

export interface Computer {
  id: string;
  name: string;
  hostname: string;
  os: string;
  arch: string;
  version: string;
  publicKey: string;
  endpoints: string[];
  derpRegion: string;
  tags: string[];
  capabilities: string[];
  lastSeen: string;
  registeredAt: string;
  online: boolean;
  metadata: Record<string, string>;
  /** ID of the company it belongs to (ADR-016); "" for one shared from another. */
  company?: string;
  /** The nine digits others ask for permission with (ADR-017). */
  number?: string;
  /** Set when it belongs to somebody else, who gave this account permission to connect. */
  shared?: { owner: string; expiresAt?: string };
  /** The account that is signed in in the program's window there; its name is '' without one. */
  signedIn?: { email: string; name: string };
  // Runtime state
  connected?: boolean;
  connectionQuality?: 'excellent' | 'good' | 'fair' | 'poor';
  stats?: ComputerStats;
}

export interface ComputerStats {
  cpuUsage: number;
  memoryUsage: number;
  diskUsage: DiskUsage[];
  uptime: number;
  topProcesses: ProcessInfo[];
  networkRx: number;
  networkTx: number;
}

export interface DiskUsage {
  device: string;
  mountpoint: string;
  total: number;
  used: number;
  free: number;
  percent: number;
}

export interface ProcessInfo {
  pid: number;
  name: string;
  cpuPercent: number;
  memoryPercent: number;
}

export interface ConnectionState {
  computerId: string;
  status: 'connecting' | 'connected' | 'disconnected' | 'failed';
  /** False while Windows does not let the agent capture the screen (locked); older agents do not tell. */
  screenAvailable?: boolean;
  /** Remote Desktop shows the agent's Windows session: the private mode is open. */
  inRemoteDesktop?: boolean;
  /** Whether the agent records what this session shows; undefined from agents that cannot. */
  recording?: RecordingStatus;
  /** The computer's screens, and the id of the one in the picture; older agents do not tell. */
  displays?: RemoteDisplay[];
  shownDisplay?: string;
  /** The media path dropped for a moment and the browser is trying to get it back. */
  reconnecting?: boolean;
  peerId?: string;
  quality?: 'excellent' | 'good' | 'fair' | 'poor';
  latency?: number;
  bitrate?: number;
  fps?: number;
  error?: string;
}

export interface FileTransfer {
  id: string;
  computerId: string;
  fileName: string;
  fileSize: number;
  progress: number;
  /** Bytes moved so far (protocol v1 transfers). */
  transferred?: number;
  /** Bytes per second. */
  speed: number;
  /** Seconds left at the current speed; null or missing while unknown. */
  eta?: number | null;
  /** 'offered': a computer pushed it (Explorer "Send to") and it waits for the user. */
  status: 'offered' | 'pending' | 'transferring' | 'paused' | 'completed' | 'failed' | 'cancelled';
  direction: 'upload' | 'download';
  localPath?: string;
  remotePath?: string;
  startedAt: string;
  completedAt?: string;
  error?: string;
}

export interface ClipboardItem {
  id: string;
  type: 'text' | 'image' | 'files';
  /** Plain text, or a PNG data URL for image items. */
  content: string;
  /** HTML version of a text item, when the source provided one. */
  html?: string;
  /** PNG data URL of an image that came with text. */
  imageUrl?: string;
  /** The source application (e.g. a password manager) marked it as sensitive. */
  secret?: boolean;
  /** Files copied on the computer (type 'files'); each can be downloaded by its path. */
  files?: { name: string; path: string }[];
  timestamp: string;
  sourceComputerId: string;
  synced: boolean;
}

export interface Screenshot {
  id: string;
  computerId: string;
  dataUrl: string;
  timestamp: string;
  width: number;
  height: number;
}

export interface InviteCode {
  code: string;
  expiresAt: string;
  computerId?: string;
  used: boolean;
}

/** Accounts and computers of one company do not see those of another (ADR-016). */
export interface Company {
  id: string;
  name: string;
  accounts: number;
  computers: number;
  /** personal or company, for one that somebody made by signing up. */
  kind?: string;
  signed_up?: boolean;
  /** How much the company may have; for somebody who signed up, and only in their own. storage is in bytes. */
  limits?: { computers: number; accounts: number; storage: number };
  /** What its files and recordings take, in bytes. */
  storage?: number;
}

export interface User {
  id: string;
  email: string;
  name: string;
  /** See ROLES in lib/accounts.ts; missing in sessions saved by older panels. */
  role?: string;
  /** ID of the account's company. */
  company?: string;
  /** Defined in the server's settings: the panel cannot change it. */
  builtin?: boolean;
  twoFactorEnabled: boolean;
  createdAt: string;
}

export interface AuthState {
  user: User | null;
  token: string | null;
  refreshToken: string | null;
  authenticated: boolean;
}

export interface Notification {
  id: string;
  type: 'info' | 'success' | 'warning' | 'error';
  title: string;
  message: string;
  timestamp: string;
  read: boolean;
  action?: {
    label: string;
    onClick: () => void;
  };
  /** Takes the place of the last one with the same key. */
  key?: string;
}

export interface Settings {
  theme: 'light' | 'dark' | 'system';
  language: 'tr' | 'en';
  autoConnect: boolean;
  clipboardSync: boolean;
  fileTransferNotifications: boolean;
  screenshotQuality: number;
  bandwidthLimit: number;
  preferredCodec: 'h264' | 'vp9' | 'av1';
  hardwareAcceleration: boolean;
}