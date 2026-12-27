import { create } from 'zustand';
import { persist, devtools } from 'zustand/middleware';
import type { Company, Computer, ConnectionState, FileTransfer, ClipboardItem, Screenshot, Notification, Settings, AuthState } from '@/types';
import type { SynergyConfig, ScreenLayout, SynergyPeerState } from '@/lib/synergy/types';
import type { MeshAccess } from '@/lib/meshAccess';
import type { TouchMode } from '@/hooks/useTouchControl';
import type { MeetingList, MeetingPrefs } from '@/lib/meetings';
import type { Sharing } from '@/lib/sharing';

// Polyfill for crypto.randomUUID (Node.js < 14.17 / older browsers)
if (typeof globalThis.crypto === 'undefined') {
  globalThis.crypto = {} as Crypto;
}
if (typeof globalThis.crypto.randomUUID !== 'function') {
  globalThis.crypto.randomUUID = (() => `${Date.now()}-${Math.random().toString(36).slice(2,11)}-${Math.random().toString(36).slice(2,11)}`) as () => `${string}-${string}-${string}-${string}-${string}`;
}

interface AppState {
  // Auth
  auth: AuthState;
  setAuth: (auth: Partial<AuthState>) => void;
  logout: () => void;

  // Computers
  computers: Computer[];
  setComputers: (computers: Computer[]) => void;
  addComputer: (computer: Computer) => void;
  updateComputer: (id: string, updates: Partial<Computer>) => void;
  removeComputer: (id: string) => void;
  getComputer: (id: string) => Computer | undefined;

  /** From GET /companies: all of them for who runs the server, else the account's own. */
  companies: Company[] | null;
  setCompanies: (companies: Company[]) => void;

  /** Permissions between accounts (ADR-017), from GET /sharing. */
  sharing: Sharing | null;
  setSharing: (sharing: Sharing | null) => void;

  // Connections
  connections: Map<string, ConnectionState>;
  setConnection: (computerId: string, state: ConnectionState) => void;
  removeConnection: (computerId: string) => void;
  getConnection: (computerId: string) => ConnectionState | undefined;

  // File transfers
  fileTransfers: FileTransfer[];
  addFileTransfer: (transfer: FileTransfer) => void;
  updateFileTransfer: (id: string, updates: Partial<FileTransfer>) => void;
  removeFileTransfer: (id: string) => void;

  // Clipboard
  clipboardHistory: ClipboardItem[];
  addClipboardItem: (item: ClipboardItem) => void;
  setClipboardSynced: (id: string, synced: boolean) => void;

  // Screenshots
  screenshots: Screenshot[];
  addScreenshot: (screenshot: Screenshot) => void;
  removeScreenshot: (id: string) => void;

  // Notifications
  notifications: Notification[];
  addNotification: (notification: Omit<Notification, 'id' | 'timestamp' | 'read'>) => void;
  markNotificationRead: (id: string) => void;
  removeNotification: (id: string) => void;
  clearNotifications: () => void;

  // Settings
  settings: Settings;
  updateSettings: (settings: Partial<Settings>) => void;

  // Synergy
  synergyConfig: SynergyConfig | null;
  setSynergyConfig: (config: SynergyConfig) => void;
  updateSynergyConfig: (config: Partial<SynergyConfig>) => void;
  synergyLayout: ScreenLayout | null;
  setSynergyLayout: (layout: ScreenLayout) => void;
  synergyPeers: SynergyPeerState[];
  setSynergyPeers: (peers: SynergyPeerState[]) => void;
  synergyEnabled: boolean;
  setSynergyEnabled: (enabled: boolean) => void;

  // Mesh access (node approval), from GET /mesh/nodes
  meshAccess: MeshAccess | null;
  meshAccessError: string | null;
  setMeshAccess: (access: MeshAccess) => void;
  setMeshAccessError: (error: string | null) => void;

  // UI State
  sidebarOpen: boolean;
  setSidebarOpen: (open: boolean) => void;
  activeView: 'computers' | 'sharing' | 'settings' | 'transfers' | 'clipboard' | 'screenshots' | 'synergy' | 'mesh' | 'enrollment' | 'recordings' | 'meetings' | 'chat';
  setActiveView: (view: AppState['activeView']) => void;
  selectedComputerId: string | null;
  setSelectedComputerId: (id: string | null) => void;
  /** The computer the file transfer page works on; "" for the first connected one. */
  transferTargetId: string;
  setTransferTargetId: (id: string) => void;
  /** The computer open in the private mode (Windows Remote Desktop, ADR-007). */
  privateComputerId: string | null;
  setPrivateComputerId: (id: string | null) => void;
  /** The private mode shows the normal mode's video where it can; see hooks/useSessionVideo. */
  privateVideo: boolean;
  setPrivateVideo: (on: boolean) => void;
  /** What fingers do on the remote screen; see hooks/useTouchControl. */
  touchMode: TouchMode;
  setTouchMode: (mode: TouchMode) => void;
  /** The gestures were explained once on this device. */
  touchHintSeen: boolean;
  setTouchHintSeen: (seen: boolean) => void;
  // Meetings, from GET /meetings
  meetingList: MeetingList | null;
  meetingListError: string | null;
  setMeetingList: (list: MeetingList) => void;
  setMeetingListError: (error: string | null) => void;
  /** The meeting that is open: in its lobby, or joined. */
  meetingId: string | null;
  setMeetingId: (id: string | null) => void;
  /** Set when the open meeting is a call: the conversation it is in, and whether to start with the camera. */
  meetingCall: { chatId: string; video: boolean } | null;
  openCall: (meetingId: string, call: { chatId: string; video: boolean }) => void;
  /** A call that waits for an answer: go into it although nobody would hear this person? */
  deafCall: { chatId: string; video: boolean } | null;
  setDeafCall: (call: { chatId: string; video: boolean } | null) => void;
  /** The open meeting is a small window in the corner; the page under it can be seen. */
  meetingSmall: boolean;
  setMeetingSmall: (small: boolean) => void;
  /** How this browser last joined a meeting. */
  meetingPrefs: MeetingPrefs;
  setMeetingPrefs: (prefs: Partial<MeetingPrefs>) => void;
}

/** Signed in with an account that may use the computers, not only meetings. */
export const mayUseComputers = (state: AppState) => state.auth.authenticated && state.auth.user?.role !== 'meeting';

/** Runs the server: every company, and what they share. */
export const isOperator = (state: AppState) => state.auth.authenticated && state.auth.user?.role === 'admin';

/**
 * Adds, changes and removes the computers and accounts of a company, or of all of them. The
 * control plane decides; this only keeps buttons away that it would refuse.
 */
export const mayManage = (state: AppState) => isOperator(state) || (state.auth.authenticated && state.auth.user?.role === 'company_admin');

/** The pages of an account for meetings only. */
const MEETING_VIEWS: AppState['activeView'][] = ['chat', 'meetings', 'recordings'];

/** The pages of who manages computers. */
const MANAGER_VIEWS: AppState['activeView'][] = ['mesh', 'enrollment'];

/** Whether the account has a page. */
export function hasView(state: AppState, view: AppState['activeView']): boolean {
  if (!mayUseComputers(state)) return MEETING_VIEWS.includes(view);
  return mayManage(state) || !MANAGER_VIEWS.includes(view);
}

/** The page to show. */
export function shownView(state: AppState): AppState['activeView'] {
  if (hasView(state, state.activeView)) return state.activeView;
  return mayUseComputers(state) ? 'computers' : 'meetings';
}

const defaultSettings: Settings = {
  theme: 'dark',
  language: 'tr',
  autoConnect: false,
  clipboardSync: true,
  fileTransferNotifications: true,
  screenshotQuality: 90,
  bandwidthLimit: 0,
  preferredCodec: 'h264',
  hardwareAcceleration: true,
};

const defaultAuth: AuthState = {
  user: null,
  token: null,
  refreshToken: null,
  authenticated: false,
};

const defaultSynergyConfig: SynergyConfig = {
  enabled: false,
  layout: {
    screens: [],
    currentScreenId: '',
    version: 1,
  },
  hotkey: {
    modifiers: ['ctrl', 'alt', 'shift'],
    key: 'M',
  },
  edgeThreshold: 5,
  warpEnabled: true,
  focusFollowsMouse: true,
  debounceMs: 50,
};

export const useAppStore = create<AppState>()(
  devtools(
    persist(
      (set, get) => ({
        // Auth
        auth: defaultAuth,
        setAuth: (auth) => set((state) => ({ auth: { ...state.auth, ...auth } })),
        // Whoever signs in next may not see what this account saw.
        logout: () => set({ auth: defaultAuth, computers: [], companies: null, sharing: null, meshAccess: null, meshAccessError: null, meetingList: null, meetingListError: null }),

        // Computers
        computers: [],
        setComputers: (computers) => set({ computers }),
        addComputer: (computer) => set((state) => ({ computers: [...state.computers, computer] })),
        updateComputer: (id, updates) =>
          set((state) => ({
            computers: state.computers.map((c) => (c.id === id ? { ...c, ...updates } : c)),
          })),
        removeComputer: (id) =>
          set((state) => ({ computers: state.computers.filter((c) => c.id !== id) })),
        getComputer: (id) => get().computers.find((c) => c.id === id),

        companies: null,
        setCompanies: (companies) => set({ companies }),

        sharing: null,
        setSharing: (sharing) => set({ sharing }),

        // Connections
        connections: new Map(),
        setConnection: (computerId, state) =>
          set((prev) => {
            const newConnections = new Map(prev.connections);
            newConnections.set(computerId, state);
            return { connections: newConnections };
          }),
        removeConnection: (computerId) =>
          set((prev) => {
            const newConnections = new Map(prev.connections);
            newConnections.delete(computerId);
            return { connections: newConnections };
          }),
        getConnection: (computerId) => get().connections.get(computerId),

        // File transfers
        fileTransfers: [],
        addFileTransfer: (transfer) => set((state) => ({ fileTransfers: [transfer, ...state.fileTransfers] })),
        updateFileTransfer: (id, updates) =>
          set((state) => ({
            fileTransfers: state.fileTransfers.map((t) => (t.id === id ? { ...t, ...updates } : t)),
          })),
        removeFileTransfer: (id) =>
          set((state) => ({ fileTransfers: state.fileTransfers.filter((t) => t.id !== id) })),

        // Clipboard
        clipboardHistory: [],
        addClipboardItem: (item) => set((state) => ({ clipboardHistory: [item, ...state.clipboardHistory].slice(0, 100) })),
        setClipboardSynced: (id, synced) =>
          set((state) => ({
            clipboardHistory: state.clipboardHistory.map((i) => (i.id === id ? { ...i, synced } : i)),
          })),

        // Screenshots
        screenshots: [],
        addScreenshot: (screenshot) => set((state) => ({ screenshots: [screenshot, ...state.screenshots].slice(0, 20) })),
        removeScreenshot: (id) =>
          set((state) => ({ screenshots: state.screenshots.filter((s) => s.id !== id) })),

        // Notifications
        notifications: [],
        addNotification: (notification) =>
          set((state) => ({
            notifications: [
              {
                ...notification,
                id: crypto.randomUUID(),
                timestamp: new Date().toISOString(),
                read: false,
              },
              ...state.notifications.filter((n) => !n.key || n.key !== notification.key),
            ].slice(0, 50),
          })),
        markNotificationRead: (id) =>
          set((state) => ({
            notifications: state.notifications.map((n) => (n.id === id ? { ...n, read: true } : n)),
          })),
        removeNotification: (id) =>
          set((state) => ({ notifications: state.notifications.filter((n) => n.id !== id) })),
        clearNotifications: () => set({ notifications: [] }),

        // Settings
        settings: defaultSettings,
        updateSettings: (settings) => set((state) => ({ settings: { ...state.settings, ...settings } })),

        // Synergy
        synergyConfig: defaultSynergyConfig,
        setSynergyConfig: (config) => set({ synergyConfig: config }),
        updateSynergyConfig: (config) => set((state) => ({ synergyConfig: state.synergyConfig ? { ...state.synergyConfig, ...config } : null })),
        synergyLayout: null,
        setSynergyLayout: (layout) => set({ synergyLayout: layout }),
        synergyPeers: [],
        setSynergyPeers: (peers: SynergyPeerState[] | ((prev: SynergyPeerState[]) => SynergyPeerState[])) =>
          set((state) => ({ synergyPeers: typeof peers === 'function' ? peers(state.synergyPeers) : peers })),
        synergyEnabled: false,
        setSynergyEnabled: (enabled) => set({ synergyEnabled: enabled }),

        // Mesh access
        meshAccess: null,
        meshAccessError: null,
        setMeshAccess: (access) => set({ meshAccess: access, meshAccessError: null }),
        setMeshAccessError: (error) => set({ meshAccessError: error }),

        // UI State
        sidebarOpen: true,
        setSidebarOpen: (open) => set({ sidebarOpen: open }),
        activeView: 'computers',
        setActiveView: (view) => set({ activeView: view }),
        selectedComputerId: null,
        setSelectedComputerId: (id) => set({ selectedComputerId: id }),
        transferTargetId: '',
        setTransferTargetId: (id) => set({ transferTargetId: id }),
        privateComputerId: null,
        setPrivateComputerId: (id) => set({ privateComputerId: id }),
        privateVideo: true,
        setPrivateVideo: (on) => set({ privateVideo: on }),
        touchMode: 'pointer',
        setTouchMode: (mode) => set({ touchMode: mode }),
        touchHintSeen: false,
        setTouchHintSeen: (seen) => set({ touchHintSeen: seen }),
        meetingList: null,
        meetingListError: null,
        setMeetingList: (list) => set({ meetingList: list, meetingListError: null }),
        setMeetingListError: (error) => set({ meetingListError: error }),
        meetingId: null,
        setMeetingId: (id) => set({ meetingId: id, meetingCall: null, meetingSmall: false }),
        meetingCall: null,
        openCall: (meetingId, call) => set({ meetingId, meetingCall: call, meetingSmall: false }),
        deafCall: null,
        setDeafCall: (call) => set({ deafCall: call }),
        meetingSmall: false,
        setMeetingSmall: (small) => set({ meetingSmall: small }),
        meetingPrefs: { microphone: true, camera: true },
        setMeetingPrefs: (prefs) => set((state) => ({ meetingPrefs: { ...state.meetingPrefs, ...prefs } })),
      }),
      {
        name: 'uzek-panel-storage',
        version: 1,
        // Version 0 saved theme 'system' although the panel never applied a theme.
        migrate: (persisted, version) => {
          const state = persisted as Partial<AppState>;
          if (version < 1 && state.settings) state.settings = { ...state.settings, theme: 'dark' };
          return state as AppState;
        },
        partialize: (state) => ({
          settings: state.settings,
          auth: state.auth,
          // Sensitive items stay in memory only.
          clipboardHistory: state.clipboardHistory.filter((i) => !i.secret).slice(0, 20),
          synergyLayout: state.synergyLayout,
          synergyConfig: state.synergyConfig,
          privateVideo: state.privateVideo,
          touchMode: state.touchMode,
          touchHintSeen: state.touchHintSeen,
          meetingPrefs: state.meetingPrefs,
        }),
      }
    ),
    { name: 'AppStore' }
  )
);