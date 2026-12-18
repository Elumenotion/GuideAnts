import React from 'react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { act, render, renderHook } from '@testing-library/react';
import type { NotificationListResponse, ServerNotification } from '../types';

const showToast = vi.fn();
vi.mock('../../../components/common/Toast', () => ({
  useToast: () => ({ showToast, removeToast: vi.fn() }),
}));

let auth: { isAuthenticated: boolean; role: string | null; user: { id: string } | null };
vi.mock('../../../contexts/AuthContext', () => ({ useAuth: () => auth }));

const api = vi.hoisted(() => ({
  fetchNotifications: vi.fn(),
  markNotificationsOpened: vi.fn(),
  clearNotifications: vi.fn(),
  retryNotification: vi.fn(),
}));
vi.mock('../../../services/notificationsApi', () => api);

import { NotificationsProvider, useNotifications, NOTIFICATIONS_POLL_MS } from '../NotificationsProvider';
import { recordInAppError, getInAppErrors, setInAppErrorUser } from '../inAppErrorLog';

function mockAuth(over: Partial<typeof auth> = {}) {
  auth = { isAuthenticated: true, role: 'Contributor', user: { id: 'u1' }, ...over };
}

function notif(over: Partial<ServerNotification> = {}): ServerNotification {
  return {
    id: 'n1', category: 'completion', workKind: 'embeddingRebuild', title: 'Done', errorText: null,
    createdUtc: '2026-01-01T00:00:00Z', lastActivityUtc: '2026-01-01T00:00:00Z', itemCount: 1, fixedCount: 0,
    isMine: true, foundAtUpgrade: false, canRetry: false, items: [], ...over,
  };
}

function resp(notifications: ServerNotification[], unreadCount = 0): NotificationListResponse {
  return { serverTimeUtc: '2026-01-01T00:00:00Z', lastOpenedUtc: null, unreadCount, notifications };
}

const wrapper = ({ children }: { children: React.ReactNode }) => <NotificationsProvider>{children}</NotificationsProvider>;
function renderProvider() {
  return renderHook(() => useNotifications(), { wrapper });
}
async function flush() {
  await act(async () => { await vi.advanceTimersByTimeAsync(0); });
}
async function tick(ms: number) {
  await act(async () => { await vi.advanceTimersByTimeAsync(ms); });
}

describe('NotificationsProvider', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    window.localStorage.clear();
    setInAppErrorUser(null);
    showToast.mockClear();
    Object.values(api).forEach(m => m.mockReset());
    api.fetchNotifications.mockResolvedValue(resp([]));
    api.markNotificationsOpened.mockResolvedValue({ lastOpenedUtc: 'x' });
    api.clearNotifications.mockResolvedValue(undefined);
    mockAuth();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it('does not poll when anonymous or pending', async () => {
    mockAuth({ isAuthenticated: false, user: null });
    renderProvider();
    await tick(60_000);
    mockAuth({ isAuthenticated: true, role: 'Pending' });
    renderProvider();
    await tick(60_000);
    expect(api.fetchNotifications).not.toHaveBeenCalled();
  });

  it('polls on mount, every 30 s and when the tab becomes visible', async () => {
    renderProvider();
    await flush();
    expect(api.fetchNotifications).toHaveBeenCalledTimes(1);
    await tick(NOTIFICATIONS_POLL_MS);
    expect(api.fetchNotifications).toHaveBeenCalledTimes(2);
    Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'visible' });
    await act(async () => { document.dispatchEvent(new Event('visibilitychange')); });
    expect(api.fetchNotifications).toHaveBeenCalledTimes(3);
  });

  it('does not pop up entries that existed at page load', async () => {
    api.fetchNotifications.mockResolvedValue(resp([notif()]));
    renderProvider();
    await flush();
    await tick(NOTIFICATIONS_POLL_MS);
    expect(showToast).not.toHaveBeenCalled();
  });

  it('pops up a new completion of my work once', async () => {
    renderProvider();
    await flush();
    api.fetchNotifications.mockResolvedValue(resp([notif({ id: 'n2' })], 1));
    await tick(NOTIFICATIONS_POLL_MS);
    expect(showToast).toHaveBeenCalledTimes(1);
    expect(showToast).toHaveBeenCalledWith(expect.objectContaining({ type: 'success', title: 'Done', record: false }));
    await tick(NOTIFICATIONS_POLL_MS);
    expect(showToast).toHaveBeenCalledTimes(1);
  });

  it('pops up a system failure as an error toast with the error text', async () => {
    renderProvider();
    await flush();
    api.fetchNotifications.mockResolvedValue(resp([notif({ id: 'n3', category: 'systemFailure', title: 'Bad', errorText: 'boom' })], 1));
    await tick(NOTIFICATIONS_POLL_MS);
    expect(showToast).toHaveBeenCalledWith({ type: 'error', title: 'Bad', message: 'boom', record: false });
  });

  it('does not pop up shared file failures but counts them', async () => {
    const { result } = renderProvider();
    await flush();
    api.fetchNotifications.mockResolvedValue(resp([notif({ id: 'f1', category: 'fileFailure', isMine: false })], 1));
    await tick(NOTIFICATIONS_POLL_MS);
    expect(showToast).not.toHaveBeenCalled();
    expect(result.current!.unreadCount).toBe(1);
  });

  it('does not pop up entries found at upgrade', async () => {
    renderProvider();
    await flush();
    api.fetchNotifications.mockResolvedValue(resp([notif({ id: 'u9', category: 'systemFailure', foundAtUpgrade: true })], 1));
    await tick(NOTIFICATIONS_POLL_MS);
    expect(showToast).not.toHaveBeenCalled();
  });

  it('pops up again when an existing entry has newer activity', async () => {
    api.fetchNotifications.mockResolvedValue(resp([notif({ category: 'systemFailure' })]));
    renderProvider();
    await flush();
    api.fetchNotifications.mockResolvedValue(resp([notif({ category: 'systemFailure', lastActivityUtc: '2026-01-01T00:05:00Z' })]));
    await tick(NOTIFICATIONS_POLL_MS);
    expect(showToast).toHaveBeenCalledTimes(1);
  });

  it('adds in-app errors after last opened to the count and merges entries newest first', async () => {
    api.fetchNotifications.mockResolvedValue(resp([notif({ lastActivityUtc: '2000-01-01T00:00:00Z' })], 2));
    const { result } = renderProvider();
    await flush();
    act(() => { recordInAppError({ type: 'error', title: 'Oops' }); });
    expect(result.current!.unreadCount).toBe(3);
    expect(result.current!.entries.map(e => e.source)).toEqual(['browser', 'server']);
  });

  it('markOpened calls the API and zeroes the count', async () => {
    api.fetchNotifications.mockResolvedValue(resp([], 2));
    const { result } = renderProvider();
    await flush();
    act(() => { recordInAppError({ type: 'error', title: 'Oops' }); });
    expect(result.current!.unreadCount).toBe(3);
    api.fetchNotifications.mockResolvedValue(resp([], 0));
    await act(async () => { await result.current!.markOpened(); });
    expect(api.markNotificationsOpened).toHaveBeenCalled();
    expect(result.current!.unreadCount).toBe(0);
  });

  it('clearAll calls the API and empties in-app errors', async () => {
    const { result } = renderProvider();
    await flush();
    act(() => { recordInAppError({ type: 'error', title: 'Oops' }); });
    expect(getInAppErrors()).toHaveLength(1);
    await act(async () => { await result.current!.clearAll(); });
    expect(api.clearNotifications).toHaveBeenCalled();
    expect(getInAppErrors()).toHaveLength(0);
    expect(result.current!.entries).toHaveLength(0);
  });

  it('retry shows a success toast and refreshes; failure shows an error toast', async () => {
    api.retryNotification.mockResolvedValueOnce({ requeued: 3, skipped: 0 });
    const { result } = renderProvider();
    await flush();
    const before = api.fetchNotifications.mock.calls.length;
    await act(async () => { await result.current!.retry('n1'); });
    expect(showToast).toHaveBeenCalledWith({ type: 'success', title: 'Retry started', message: '3 file(s) queued' });
    expect(api.fetchNotifications.mock.calls.length).toBe(before + 1);
    api.retryNotification.mockRejectedValueOnce(new Error('nope'));
    await act(async () => { await result.current!.retry('n1'); });
    expect(showToast).toHaveBeenLastCalledWith(expect.objectContaining({ type: 'error', message: 'nope' }));
  });

  it('retry that queued nothing shows an info toast, not a success', async () => {
    api.retryNotification.mockResolvedValueOnce({ requeued: 0, skipped: 2 });
    const { result } = renderProvider();
    await flush();
    await act(async () => { await result.current!.retry('n1'); });
    expect(showToast).toHaveBeenCalledTimes(1);
    expect(showToast).toHaveBeenCalledWith({
      type: 'info', title: 'Nothing to retry', message: '2 file(s) skipped: already queued or no longer retryable',
    });
  });

  it('a failed poll sets loadError without a toast and does not throw', async () => {
    api.fetchNotifications.mockRejectedValue(new Error('down'));
    const { result } = renderProvider();
    await flush();
    expect(result.current!.loadError).toBe('down');
    expect(showToast).not.toHaveBeenCalled();
    api.fetchNotifications.mockResolvedValue(resp([]));
    await tick(NOTIFICATIONS_POLL_MS);
    expect(result.current!.loadError).toBeNull();
  });

  it('canRetry is true for Contributor and Admin only', async () => {
    mockAuth({ role: 'Reader' });
    expect(renderProvider().result.current!.canRetry).toBe(false);
    mockAuth({ role: 'Admin' });
    expect(renderProvider().result.current!.canRetry).toBe(true);
  });

  it('keeps the context value and callbacks stable across polls with unchanged data', async () => {
    const { result } = renderProvider();
    await flush();
    const first = result.current!;
    await tick(NOTIFICATIONS_POLL_MS);
    expect(result.current!.refresh).toBe(first.refresh);
    expect(result.current!.markOpened).toBe(first.markOpened);
    expect(result.current!.clearAll).toBe(first.clearAll);
    expect(result.current!.retry).toBe(first.retry);
  });

  it('re-reads in-app errors when the user changes and clears state on logout', async () => {
    mockAuth({ user: { id: 'a' } });
    const { result, rerender } = renderProvider();
    await flush();
    act(() => { recordInAppError({ type: 'error', title: 'A err' }); });
    expect(result.current!.entries).toHaveLength(1);
    mockAuth({ user: { id: 'b' } });
    rerender();
    await flush();
    expect(result.current!.entries).toHaveLength(0);
    mockAuth({ isAuthenticated: false, user: null });
    rerender();
    await flush();
    expect(result.current!.entries).toHaveLength(0);
    expect(result.current!.unreadCount).toBe(0);
  });

  it('useNotifications returns null outside the provider', () => {
    const { result } = renderHook(() => useNotifications());
    expect(result.current).toBeNull();
    render(<div />);
  });
});
