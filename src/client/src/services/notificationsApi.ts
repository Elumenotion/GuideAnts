import { API_BASE_URL } from '../config/apiConfig';
import { withAuthFetchInit, withAuthHeaders } from './authService';
import { broadcastAuthExpired } from './authEvents';
import type { NotificationListResponse } from '../features/notifications/types';

async function callNotificationsApi<T>(endpoint: string, options: RequestInit = {}): Promise<T> {
  const headers = withAuthHeaders(options.headers);
  if (!headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  const response = await fetch(`${API_BASE_URL}${endpoint}`, withAuthFetchInit({ ...options, headers }));

  if (!response.ok) {
    if (response.status === 401) {
      broadcastAuthExpired('Authentication expired.');
    }
    let message = response.statusText;
    try {
      const body = await response.json() as { message?: string };
      if (body.message) message = body.message;
    } catch {
      // keep status text
    }
    throw new Error(message || `Request failed (${response.status})`);
  }

  if (response.status === 204 || response.status === 202) {
    return undefined as T;
  }
  return response.json() as Promise<T>;
}

export function fetchNotifications(): Promise<NotificationListResponse> {
  return callNotificationsApi<NotificationListResponse>('/notifications');
}

export function markNotificationsOpened(): Promise<{ lastOpenedUtc: string }> {
  return callNotificationsApi<{ lastOpenedUtc: string }>('/notifications/opened', { method: 'POST' });
}

export function clearNotifications(): Promise<void> {
  return callNotificationsApi<void>('/notifications/clear', { method: 'POST' });
}

export function retryNotification(id: string): Promise<{ requeued: number; skipped: number }> {
  return callNotificationsApi<{ requeued: number; skipped: number }>(
    `/notifications/${encodeURIComponent(id)}/retry`,
    { method: 'POST' },
  );
}
