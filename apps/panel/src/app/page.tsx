'use client';

import { useState } from 'react';
import dynamic from 'next/dynamic';
import { COMPACT_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import { mayUseComputers, shownView, useAppStore } from '@/store';
import { useSocket } from '@/components/SocketProvider';
import { useComputerList } from '@/hooks/useComputerList';
import { useMeshAccess } from '@/hooks/useMeshAccess';
import { useMeetingList } from '@/hooks/useMeetingList';
import { useMeetingLink } from '@/hooks/useMeetingLink';
import { useChatConnection } from '@/hooks/useChatConnection';
import { useDesktop } from '@/hooks/useDesktop';
import { useSharingUpdates } from '@/hooks/useSharing';
import { leavePush } from '@/lib/push';
import { AuthScreen } from '@/components/AuthScreen';
import { Sidebar } from '@/components/Sidebar';
import { ComputerGrid } from '@/components/ComputerGrid';
import { ConnectionModal } from '@/components/ConnectionModal';
import { PrivateDesktop } from '@/components/PrivateDesktop';
import { SettingsPanel } from '@/components/SettingsPanel';
import { FileTransferPanel } from '@/components/FileTransferPanel';
import { ClipboardPanel } from '@/components/ClipboardPanel';
import { ScreenshotPanel } from '@/components/ScreenshotPanel';
import { RecordingsPanel } from '@/components/RecordingsPanel';
import { InviteModal } from '@/components/InviteModal';
import { SynergyView } from '@/components/SynergyView';
import { MeshAccessPanel } from '@/components/MeshAccessPanel';
import { MeshView } from '@/components/MeshView';
import { EnrollmentPanel } from '@/components/EnrollmentPanel';
import { MeetingsPanel } from '@/components/meeting/MeetingsPanel';
import { ChatPage } from '@/components/chat/ChatPage';
import { DeafCall } from '@/components/chat/DeafCall';
import { IncomingCall } from '@/components/chat/IncomingCall';
import { ConnectById } from '@/components/sharing/ConnectById';
import { IncomingRequest } from '@/components/sharing/IncomingRequest';
import { SharingPage } from '@/components/sharing/SharingPage';
import { LogOut } from 'lucide-react';

// Only for whoever opens a meeting: it brings LiveKit's client along.
const Meeting = dynamic(() => import('@/components/meeting/Meeting'), { ssr: false });

export default function Dashboard() {
  const {
    sidebarOpen,
    setSidebarOpen,
    auth,
    logout,
    selectedComputerId,
    setSelectedComputerId,
    meetingId,
    setMeetingId,
  } = useAppStore();
  const computersAllowed = useAppStore(mayUseComputers);
  const activeView = useAppStore(shownView);
  // SocketProvider opens (and keeps) the control plane socket while signed in.
  const { connected: socketConnected } = useSocket();
  useComputerList();
  useMeshAccess();
  useMeetingList();
  useMeetingLink();
  useChatConnection();
  useDesktop();
  useSharingUpdates();
  // On a phone the sidebar is a drawer over the page, closed until asked for.
  const compact = useMediaQuery(COMPACT_QUERY);
  const [drawerOpen, setDrawerOpen] = useState(false);

  if (!auth.authenticated) {
    return <AuthScreen />;
  }

  return (
    <div className="app-height w-full flex overflow-hidden bg-background">
      {/* Sidebar */}
      <Sidebar drawer={compact ? { open: drawerOpen, onClose: () => setDrawerOpen(false) } : undefined} />

      {/* Main Content */}
      <div className={`flex-1 min-w-0 flex flex-col overflow-hidden transition-all compact:ml-0 ${sidebarOpen ? 'ml-64' : 'ml-20'}`}>
        {/* Top Bar */}
        <header className="h-16 compact:h-14 shrink-0 border-b border-border bg-card/50 backdrop-blur-sm flex items-center justify-between px-4 compact:px-2 z-10">
          <div className="flex items-center gap-4 compact:gap-2 min-w-0">
            <button
              onClick={() => (compact ? setDrawerOpen(true) : setSidebarOpen(!sidebarOpen))}
              className="p-2 rounded-lg hover:bg-accent transition-colors"
              aria-label="Menü"
            >
              <svg className="w-5 h-5" fill="none" stroke="currentColor" viewBox="0 0 24 24">
                <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M4 6h16M4 12h16M4 18h16" />
              </svg>
            </button>
            <h1 className="text-xl compact:text-base font-semibold truncate">UzakEkran Panel</h1>
          </div>

          <div className="flex shrink-0 items-center gap-3 compact:gap-2">
            {/* Connection Status */}
            {computersAllowed && (
              <div className="flex items-center gap-2 text-sm">
                <span
                  className={`status-dot ${socketConnected ? 'status-connected' : 'status-disconnected'}`}
                />
                <span className="text-muted-foreground">
                  {socketConnected ? 'Bağlı' : 'Bağlantı kesildi'}
                </span>
              </div>
            )}

            {/* User Menu */}
            <div className="flex items-center gap-2 pl-4 compact:pl-2 border-l border-border">
              <div className="w-8 h-8 rounded-full bg-primary flex compact:hidden items-center justify-center text-primary-foreground font-medium">
                {auth.user?.name?.[0]?.toUpperCase() || 'U'}
              </div>
              <span className="text-sm hidden sm:block">{auth.user?.name}</span>
              <button
                onClick={async () => {
                  await leavePush();
                  // A session that ran out keeps the meeting: signing in goes back to it.
                  setMeetingId(null);
                  logout();
                  // Ends the open sessions, and leaves nothing for who signs in next.
                  window.location.reload();
                }}
                className="p-2 rounded-lg hover:bg-accent transition-colors"
                aria-label="Çıkış yap"
                title="Çıkış yap"
              >
                <LogOut className="w-4 h-4" />
              </button>
            </div>
          </div>
        </header>

        {/* Content Area */}
        <main className={activeView === 'chat' ? 'min-h-0 flex-1' : 'flex-1 overflow-auto p-4'}>
          {activeView === 'computers' && <ComputerGrid />}
          {activeView === 'sharing' && <SharingPage />}
          {activeView === 'chat' && <ChatPage />}
          {activeView === 'meetings' && <MeetingsPanel />}
          {activeView === 'settings' && <SettingsPanel />}
          {activeView === 'transfers' && <FileTransferPanel />}
          {activeView === 'clipboard' && <ClipboardPanel />}
          {activeView === 'screenshots' && <ScreenshotPanel />}
          {activeView === 'recordings' && <RecordingsPanel />}
          {activeView === 'synergy' && <SynergyView />}
          {activeView === 'enrollment' && <EnrollmentPanel />}
          {activeView === 'mesh' && (
            <div className="space-y-6">
              <MeshAccessPanel />
              <MeshView />
            </div>
          )}
        </main>
      </div>

      {/* Modals */}
      <ConnectionModal />
      <PrivateDesktop />
      <InviteModal />
      <ConnectById />
      {/* After the others: a meeting stays on top of a remote computer. */}
      {meetingId && <Meeting key={meetingId} id={meetingId} />}
      <IncomingRequest />
      <DeafCall />
      <IncomingCall />
    </div>
  );
}
