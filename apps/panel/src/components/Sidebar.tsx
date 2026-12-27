'use client';

import { hasView, shownView, useAppStore } from '@/store';
import { unreadCount, useChatStore } from '@/store/chat';
import { pendingMeshNodes } from '@/lib/meshAccess';
import { LayoutDashboard, Settings, Download, Clipboard, Camera, Film, Monitor, Network, KeyRound, MessageSquare, Share2, Video, ChevronLeft, ChevronRight } from 'lucide-react';

const NAV_ITEMS = [
  { id: 'computers', label: 'Bilgisayarlar', icon: LayoutDashboard },
  { id: 'sharing', label: 'Paylaşım', icon: Share2 },
  { id: 'chat', label: 'Sohbet', icon: MessageSquare },
  { id: 'meetings', label: 'Toplantılar', icon: Video },
  { id: 'transfers', label: 'Dosya Transferleri', icon: Download },
  { id: 'clipboard', label: 'Ortak Pano', icon: Clipboard },
  { id: 'synergy', label: 'Çoklu Ekran', icon: Monitor },
  { id: 'mesh', label: 'Mesh Ağı', icon: Network },
  { id: 'enrollment', label: 'Cihaz Kaydı', icon: KeyRound },
  { id: 'screenshots', label: 'Ekran Görüntüleri', icon: Camera },
  { id: 'recordings', label: 'Kayıtlar', icon: Film },
  { id: 'settings', label: 'Ayarlar', icon: Settings },
] as const;

interface SidebarProps {
  /** On a phone: a drawer that slides over the page. Without it, a fixed column. */
  drawer?: { open: boolean; onClose: () => void };
}

export function Sidebar({ drawer }: SidebarProps) {
  const state = useAppStore();
  const { sidebarOpen: columnOpen, setSidebarOpen, setActiveView } = state;
  const items = NAV_ITEMS.filter((item) => hasView(state, item.id));
  const activeView = useAppStore(shownView);
  const sidebarOpen = drawer ? true : columnOpen;
  // Nodes waiting for approval, shown as a badge on "Mesh Ağı".
  const meshPending = pendingMeshNodes(useAppStore((s) => s.meshAccess)).length;
  const meetingsLive = useAppStore((s) => s.meetingList?.meetings.filter((m) => m.people > 0 && !m.endedAt).length ?? 0);
  const unread = useChatStore(unreadCount);
  const requests = useAppStore((s) => s.sharing?.incoming.length ?? 0);
  const badges: Partial<Record<(typeof NAV_ITEMS)[number]['id'], [count: number, what: string]>> = {
    sharing: [requests, 'bağlanma isteği'],
    chat: [unread, 'okunmamış mesaj'],
    mesh: [meshPending, 'bilgisayar onay bekliyor'],
    meetings: [meetingsLive, 'toplantı sürüyor'],
  };

  return (
    <>
    {drawer?.open && <div className="fixed inset-0 z-40 bg-black/50" onClick={drawer.onClose} aria-hidden="true" />}
    <aside
      className={`fixed left-0 top-0 z-40 app-height bg-card border-r border-border transition-all duration-300 ${
        sidebarOpen ? 'w-64' : 'w-20'
      } ${drawer && !drawer.open ? '-translate-x-full invisible' : ''}`}
    >
      <div className="flex h-full flex-col">
        {/* Logo */}
        <div className="flex h-16 items-center justify-between px-4 border-b border-border">
          <div className="flex items-center gap-3">
            <div className="w-8 h-8 bg-primary rounded-lg flex items-center justify-center">
              <svg className="w-5 h-5 text-primary-foreground" fill="none" stroke="currentColor" viewBox="0 0 24 24">
                <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M9 19v-6a2 2 0 00-2-2H5a2 2 0 00-2 2v6a2 2 0 002 2h2a2 2 0 002-2zm0 0V9a2 2 0 012-2h2a2 2 0 012 2v10m-6 0a2 2 0 002 2h2a2 2 0 002-2m0 0V5a2 2 0 012-2h2a2 2 0 012 2v14a2 2 0 01-2 2h-2a2 2 0 01-2-2z" />
              </svg>
            </div>
            {sidebarOpen && (
              <span className="font-semibold text-lg">UzakEkran</span>
            )}
          </div>
          <button
            onClick={() => (drawer ? drawer.onClose() : setSidebarOpen(!sidebarOpen))}
            className="p-1.5 rounded-lg hover:bg-accent transition-colors"
            aria-label={sidebarOpen ? 'Kapat' : 'Aç'}
          >
            {sidebarOpen ? <ChevronLeft className="w-5 h-5" /> : <ChevronRight className="w-5 h-5" />}
          </button>
        </div>

        {/* Navigation */}
        <nav className="flex-1 px-2 py-4 space-y-1 overflow-y-auto">
          {items.map((item) => {
            const Icon = item.icon;
            const isActive = activeView === item.id;
            const [badge, what] = badges[item.id] ?? [0, ''];
            return (
              <button
                key={item.id}
                onClick={() => {
                  setActiveView(item.id as any);
                  drawer?.onClose();
                }}
                className={`flex items-center gap-3 w-full px-3 py-2.5 rounded-lg transition-all ${
                  isActive
                    ? 'bg-primary text-primary-foreground'
                    : 'text-muted-foreground hover:bg-accent hover:text-foreground'
                }`}
                title={sidebarOpen ? undefined : item.label}
              >
                <span className="relative flex-shrink-0">
                  <Icon className="w-5 h-5" />
                  {badge > 0 && !sidebarOpen && (
                    <span className="absolute -top-1 -right-1 w-2.5 h-2.5 rounded-full bg-red-500" aria-hidden="true" />
                  )}
                </span>
                {sidebarOpen && <span className="font-medium">{item.label}</span>}
                {badge > 0 && sidebarOpen && (
                  <span
                    className="ml-auto min-w-[1.25rem] px-1.5 rounded-full bg-red-500 text-white text-xs font-semibold text-center"
                    title={`${badge} ${what}`}
                  >
                    {badge > 99 ? '99+' : badge}
                  </span>
                )}
              </button>
            );
          })}
        </nav>

        {/* Bottom - Version info */}
        <div className="p-4 border-t border-border">
          {sidebarOpen && (
            <div className="text-xs text-muted-foreground">
              <p>UzakEkran Panel v0.0.1</p>
              <p className="mt-1">Mesh Remote Desktop</p>
            </div>
          )}
        </div>
      </div>
    </aside>
    </>
  );
}