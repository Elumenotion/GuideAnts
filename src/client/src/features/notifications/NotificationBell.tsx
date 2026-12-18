import { useCallback, useEffect, useRef, useState } from 'react';
import { FiBell } from 'react-icons/fi';
import { useNavigate } from 'react-router';
import { NotificationPanel } from './NotificationPanel';
import { useNotifications, type NotificationsContextValue } from './NotificationsProvider';

export function NotificationBell() {
  const notifications = useNotifications();
  // Inner component holds the router hook so pages without the provider (or a router) render nothing safely.
  return notifications ? <BellInner notifications={notifications} /> : null;
}

function BellInner({ notifications }: { notifications: NotificationsContextValue }) {
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!open) return undefined;
    const onPointerDown = (event: MouseEvent) => {
      if (rootRef.current && !rootRef.current.contains(event.target as Node)) setOpen(false);
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        setOpen(false);
        buttonRef.current?.focus();
      }
    };
    document.addEventListener('mousedown', onPointerDown);
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('mousedown', onPointerDown);
      document.removeEventListener('keydown', onKeyDown);
    };
  }, [open]);

  const { markOpened } = notifications;
  const toggle = useCallback(() => {
    if (!open) void markOpened();
    setOpen(!open);
  }, [open, markOpened]);

  const { unreadCount, entries, canRetry, loadError, retry, clearAll, refresh } = notifications;
  const label = unreadCount > 0 ? `Notifications, ${unreadCount} new` : 'Notifications';

  return (
    <div className="relative" ref={rootRef}>
      <button
        ref={buttonRef}
        type="button"
        onClick={toggle}
        aria-label={label}
        aria-expanded={open}
        aria-haspopup="true"
        title="Notifications"
        className="relative h-10 w-10 border rounded-md transition-colors flex items-center justify-center hover:bg-gray-50"
      >
        <FiBell className="h-4 w-4" />
        {unreadCount > 0 ? (
          <span
            data-testid="notification-badge"
            className="absolute -right-1 -top-1 min-w-[1.1rem] rounded-full bg-red-600 px-1 text-center text-[10px] font-semibold leading-[1.1rem] text-white"
          >
            {unreadCount > 99 ? '99+' : unreadCount}
          </span>
        ) : null}
      </button>
      {open ? (
        <div className="absolute right-0 z-50 mt-2">
          <NotificationPanel
            entries={entries}
            canRetry={canRetry}
            loadError={loadError}
            onRefresh={() => { void refresh(); }}
            onRetry={(id) => { void retry(id); }}
            onClearAll={() => { void clearAll(); }}
            onNavigate={(path) => { setOpen(false); navigate(path); }}
          />
        </div>
      ) : null}
    </div>
  );
}

NotificationBell.headerPinned = true;
