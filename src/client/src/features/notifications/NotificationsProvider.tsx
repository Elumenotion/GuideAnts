import React, { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { useAuth } from '../../contexts/AuthContext';
import { useToast } from '../../components/common/Toast';
import {
  clearNotifications,
  fetchNotifications,
  markNotificationsOpened,
  retryNotification,
} from '../../services/notificationsApi';
import {
  clearInAppErrors,
  getInAppErrors,
  getInAppLastOpened,
  setInAppErrorUser,
  setInAppLastOpened,
  subscribeInAppErrors,
} from './inAppErrorLog';
import { claimPopup } from './popupLedger';
import type { BellEntry, NotificationListResponse } from './types';

export interface NotificationsContextValue {
  entries: BellEntry[];
  unreadCount: number;
  canRetry: boolean;
  loadError: string | null;
  markOpened(): Promise<void>;
  clearAll(): Promise<void>;
  retry(notificationId: string): Promise<void>;
  refresh(): Promise<void>;
}

export const NOTIFICATIONS_POLL_MS = 30_000;

const NotificationsContext = createContext<NotificationsContextValue | null>(null);

export function useNotifications(): NotificationsContextValue | null {
  return useContext(NotificationsContext);
}

function messageOf(error: unknown, fallback: string): string {
  if (error instanceof Error && error.message) return error.message;
  if (typeof error === 'string' && error) return error;
  return fallback;
}

export function NotificationsProvider({ children, pollIntervalMs = NOTIFICATIONS_POLL_MS }: {
  children: React.ReactNode;
  pollIntervalMs?: number;
}) {
  const { isAuthenticated, user, role } = useAuth();
  const { showToast } = useToast();
  const showToastRef = useRef(showToast);
  showToastRef.current = showToast;

  const userId = user?.id ?? null;
  const active = isAuthenticated && userId !== null && role !== 'Pending';
  const activeUserId = active ? userId : null;

  const [data, setData] = useState<NotificationListResponse | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [inAppVersion, setInAppVersion] = useState(0);

  const activeUserRef = useRef<string | null>(null);
  const baselineRef = useRef<Map<string, string> | null>(null);
  const pollInFlight = useRef<Promise<void> | null>(null);

  const poll = useCallback(async (afterInFlight = false): Promise<void> => {
    const forUser = activeUserRef.current;
    if (!forUser) return;
    if (pollInFlight.current) {
      if (!afterInFlight) return pollInFlight.current;
      // an action just changed server state: a poll already in flight may predate it, so fetch again
      await pollInFlight.current;
      if (activeUserRef.current !== forUser) return;
    }
    const run = (async () => {
      try {
        const response = await fetchNotifications();
        if (activeUserRef.current !== forUser) return;
        const baseline = baselineRef.current;
        const next = new Map<string, string>();
        for (const n of response.notifications) {
          next.set(n.id, n.lastActivityUtc);
          if (!baseline) continue;
          const seen = baseline.get(n.id);
          const isNew = seen === undefined || n.lastActivityUtc > seen;
          if (!isNew) continue;
          if (!n.isMine || n.foundAtUpgrade) continue;
          if (n.category !== 'completion' && n.category !== 'systemFailure') continue;
          if (!claimPopup(forUser, n.id, n.lastActivityUtc)) continue;
          showToastRef.current({
            type: n.category === 'completion' ? 'success' : 'error',
            title: n.title,
            message: n.errorText ?? undefined,
            record: false,
          });
        }
        baselineRef.current = next;
        setData(response);
        setLoadError(null);
      } catch (error) {
        if (activeUserRef.current !== forUser) return;
        setLoadError(messageOf(error, 'Could not load notifications'));
      }
    })();
    pollInFlight.current = run;
    try {
      await run;
    } finally {
      if (pollInFlight.current === run) pollInFlight.current = null;
    }
  }, []);

  useEffect(() => {
    activeUserRef.current = activeUserId;
    baselineRef.current = null;
    pollInFlight.current = null;
    setData(null);
    setLoadError(null);
    setInAppErrorUser(activeUserId);
    setInAppVersion(v => v + 1);
    if (!activeUserId) return undefined;

    void poll();
    const interval = setInterval(() => { void poll(); }, pollIntervalMs);
    const onVisibility = () => {
      if (document.visibilityState === 'visible') void poll();
    };
    const onFocus = () => { void poll(); };
    document.addEventListener('visibilitychange', onVisibility);
    window.addEventListener('focus', onFocus);
    return () => {
      clearInterval(interval);
      document.removeEventListener('visibilitychange', onVisibility);
      window.removeEventListener('focus', onFocus);
      activeUserRef.current = null;
      setInAppErrorUser(null);
    };
  }, [activeUserId, pollIntervalMs, poll]);

  useEffect(() => subscribeInAppErrors(() => setInAppVersion(v => v + 1)), []);

  const canRetry = role === 'Contributor' || role === 'Admin';

  const { entries, unreadCount } = useMemo(() => {
    if (!activeUserId) return { entries: [] as BellEntry[], unreadCount: 0 };
    const errors = getInAppErrors();
    const lastOpened = getInAppLastOpened();
    const unreadErrors = errors.filter(e => !lastOpened || e.occurredAt > lastOpened).length;
    const merged: BellEntry[] = [
      ...(data?.notifications ?? []).map((notification): BellEntry => ({
        source: 'server', key: `server:${notification.id}`, sortTime: notification.lastActivityUtc, notification,
      })),
      ...errors.map((error): BellEntry => ({
        source: 'browser', key: `browser:${error.id}`, sortTime: error.occurredAt, error,
      })),
    ];
    merged.sort((a, b) => (a.sortTime < b.sortTime ? 1 : a.sortTime > b.sortTime ? -1 : 0));
    return { entries: merged, unreadCount: (data?.unreadCount ?? 0) + unreadErrors };
    // inAppVersion is the change signal for localStorage-backed in-app errors
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [activeUserId, data, inAppVersion]);

  const refresh = useCallback(() => poll(true), [poll]);

  const markOpened = useCallback(async () => {
    try {
      await markNotificationsOpened();
      setInAppLastOpened(new Date().toISOString());
      setData(d => (d ? { ...d, unreadCount: 0 } : d));
    } catch {
      // the next poll shows the true state; nothing to tell the user
    }
    await poll(true);
  }, [poll]);

  const clearAll = useCallback(async () => {
    try {
      await clearNotifications();
      clearInAppErrors();
    } catch (error) {
      showToastRef.current({ type: 'error', title: 'Could not clear notifications', message: messageOf(error, 'Please try again.') });
    }
    await poll(true);
  }, [poll]);

  const retry = useCallback(async (notificationId: string) => {
    try {
      const result = await retryNotification(notificationId);
      if (result.requeued > 0) {
        showToastRef.current({ type: 'success', title: 'Retry started', message: `${result.requeued} file(s) queued` });
      } else {
        // Not an error (so not recorded in the bell), but not a success either: say why nothing happened.
        showToastRef.current({
          type: 'info',
          title: 'Nothing to retry',
          message: result.skipped > 0
            ? `${result.skipped} file(s) skipped: already queued or no longer retryable`
            : 'No files needed a retry.',
        });
      }
    } catch (error) {
      showToastRef.current({ type: 'error', title: 'Retry failed', message: messageOf(error, 'Please try again.') });
    }
    await poll(true);
  }, [poll]);

  const value = useMemo<NotificationsContextValue>(() => ({
    entries, unreadCount, canRetry, loadError, markOpened, clearAll, retry, refresh,
  }), [entries, unreadCount, canRetry, loadError, markOpened, clearAll, retry, refresh]);

  return <NotificationsContext.Provider value={value}>{children}</NotificationsContext.Provider>;
}
