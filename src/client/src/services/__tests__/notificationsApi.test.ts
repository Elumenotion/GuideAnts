import { describe, it, expect, vi, beforeEach } from 'vitest';

const mockBroadcastAuthExpired = vi.fn();
vi.mock('../authEvents', () => ({
  broadcastAuthExpired: (...args: unknown[]) => mockBroadcastAuthExpired(...args),
}));
vi.mock('../authService', () => ({
  withAuthFetchInit: (init: RequestInit) => ({ ...init, credentials: 'include' }),
  withAuthHeaders: () => new Headers(),
}));

import { API_BASE_URL } from '../../config/apiConfig';
import { clearNotifications, fetchNotifications, markNotificationsOpened, retryNotification } from '../notificationsApi';

const mockFetch = vi.fn();

describe('notificationsApi', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    // @ts-ignore
    global.fetch = mockFetch;
  });

  it('fetchNotifications calls GET ${API_BASE_URL}/notifications', async () => {
    const body = { serverTimeUtc: 'x', unreadCount: 0, notifications: [] };
    mockFetch.mockResolvedValue({ ok: true, status: 200, json: vi.fn().mockResolvedValue(body) });
    await expect(fetchNotifications()).resolves.toEqual(body);
    expect(mockFetch).toHaveBeenCalledWith(`${API_BASE_URL}/notifications`, expect.objectContaining({ credentials: 'include' }));
  });

  it('retryNotification POSTs /notifications/abc/retry', async () => {
    mockFetch.mockResolvedValue({ ok: true, status: 200, json: vi.fn().mockResolvedValue({ requeued: 2, skipped: 1 }) });
    await expect(retryNotification('abc')).resolves.toEqual({ requeued: 2, skipped: 1 });
    expect(mockFetch).toHaveBeenCalledWith(
      `${API_BASE_URL}/notifications/abc/retry`,
      expect.objectContaining({ method: 'POST' }),
    );
  });

  it('markNotificationsOpened and clearNotifications POST', async () => {
    mockFetch.mockResolvedValue({ ok: true, status: 200, json: vi.fn().mockResolvedValue({ lastOpenedUtc: 't' }) });
    await expect(markNotificationsOpened()).resolves.toEqual({ lastOpenedUtc: 't' });
    expect(mockFetch).toHaveBeenLastCalledWith(`${API_BASE_URL}/notifications/opened`, expect.objectContaining({ method: 'POST' }));
    mockFetch.mockResolvedValue({ ok: true, status: 204 });
    await expect(clearNotifications()).resolves.toBeUndefined();
    expect(mockFetch).toHaveBeenLastCalledWith(`${API_BASE_URL}/notifications/clear`, expect.objectContaining({ method: 'POST' }));
  });

  it('broadcasts auth expired on 401', async () => {
    mockFetch.mockResolvedValue({ ok: false, status: 401, statusText: 'Unauthorized', json: vi.fn().mockRejectedValue(new Error('x')) });
    await expect(fetchNotifications()).rejects.toThrow('Unauthorized');
    expect(mockBroadcastAuthExpired).toHaveBeenCalled();
  });
});
