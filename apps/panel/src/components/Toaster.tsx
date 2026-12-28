'use client';

import { useEffect, useState } from 'react';
import { useAppStore } from '@/store';
import type { Notification } from '@/types';
import { X, CheckCircle, AlertCircle, AlertTriangle, Info } from 'lucide-react';

/**
 * How long a toast stays before it closes itself; 0 means until it is closed.
 * One left on screen covers what is under it, such as the button that takes a file.
 */
function lifetime({ type, action }: Notification) {
  if (type === 'error') return 0;
  if (action) return 30_000;
  return type === 'warning' ? 10_000 : 6_000;
}

/** Closes its toast when the time is up. Draws nothing: the toast keeps this component's styles. */
function AutoDismiss({ notification, dismiss }: { notification: Notification; dismiss: (id: string) => void }) {
  const ms = lifetime(notification);
  const { id } = notification;
  useEffect(() => {
    if (!ms) return;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const arm = () => {
      clearTimeout(timer);
      // Nobody reads a page that is not on screen: the clock starts when it is.
      if (document.visibilityState !== 'hidden') timer = setTimeout(() => dismiss(id), ms);
    };
    arm();
    document.addEventListener('visibilitychange', arm);
    return () => {
      clearTimeout(timer);
      document.removeEventListener('visibilitychange', arm);
    };
  }, [id, ms, dismiss]);
  return null;
}

export function Toaster() {
  const { notifications, removeNotification } = useAppStore();
  // A meeting that fills the page has its buttons, hanging up among them, at the bottom.
  const overMeeting = useAppStore((s) => !!s.meetingId && !s.meetingSmall);
  const [visibleNotifications, setVisibleNotifications] = useState<Notification[]>([]);

  useEffect(() => {
    const unread = notifications.filter((n) => !n.read).slice(0, 5);
    setVisibleNotifications(unread);
  }, [notifications]);

  const getIcon = (type: Notification['type']) => {
    switch (type) {
      case 'success': return <CheckCircle className="w-5 h-5 text-green-500" />;
      case 'error': return <AlertCircle className="w-5 h-5 text-red-500" />;
      case 'warning': return <AlertTriangle className="w-5 h-5 text-yellow-500" />;
      default: return <Info className="w-5 h-5 text-blue-500" />;
    }
  };

  const getBgColor = (type: Notification['type']) => {
    switch (type) {
      case 'success': return 'bg-green-50 border-green-200 dark:bg-green-950 dark:border-green-800';
      case 'error': return 'bg-red-50 border-red-200 dark:bg-red-950 dark:border-red-800';
      case 'warning': return 'bg-yellow-50 border-yellow-200 dark:bg-yellow-950 dark:border-yellow-800';
      default: return 'bg-blue-50 border-blue-200 dark:bg-blue-950 dark:border-blue-800';
    }
  };

  if (visibleNotifications.length === 0) return null;

  return (
    <div className={`fixed ${overMeeting ? 'bottom-20' : 'bottom-4'} right-4 z-50 flex flex-col gap-2 w-80 max-w-[calc(100vw-2rem)]`}>
      {visibleNotifications.map((notification) => (
        <div
          key={notification.id}
          className={`flex items-start gap-3 p-4 rounded-lg border shadow-lg animate-slide-in ${getBgColor(notification.type)}`}
        >
          <AutoDismiss notification={notification} dismiss={removeNotification} />
          {getIcon(notification.type)}
          <div className="flex-1 min-w-0">
            <p className="font-medium text-foreground">{notification.title}</p>
            <p className="text-sm text-muted-foreground mt-1">{notification.message}</p>
            {notification.action && (
              <button
                onClick={() => {
                  notification.action?.onClick();
                  removeNotification(notification.id);
                }}
                className="mt-2 text-sm text-primary hover:underline"
              >
                {notification.action.label}
              </button>
            )}
          </div>
          <button
            onClick={() => removeNotification(notification.id)}
            className="text-muted-foreground hover:text-foreground p-1"
          >
            <X className="w-4 h-4" />
          </button>
        </div>
      ))}
      <style jsx>{`
        @keyframes slide-in {
          from {
            opacity: 0;
            transform: translateX(100%);
          }
          to {
            opacity: 1;
            transform: translateX(0);
          }
        }
        .animate-slide-in {
          animation: slide-in 0.3s ease-out;
        }
      `}</style>
    </div>
  );
}