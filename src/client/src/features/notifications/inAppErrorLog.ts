import type { InAppError } from './types';

export const IN_APP_ERROR_LIMIT = 100;

const ERRORS_KEY_PREFIX = 'guideants.notifications.inAppErrors.';
const LAST_OPENED_KEY_PREFIX = 'guideants.notifications.inAppLastOpened.';

let currentUserId: string | null = null;
const listeners = new Set<() => void>();

export function setInAppErrorUser(userId: string | null): void {
  if (currentUserId === userId) return;
  currentUserId = userId;
  notify();
}

function notify(): void {
  listeners.forEach(listener => {
    try {
      listener();
    } catch {
      // a failing listener must not break the others
    }
  });
}

function readErrors(userId: string): InAppError[] {
  try {
    const raw = window.localStorage.getItem(ERRORS_KEY_PREFIX + userId);
    if (!raw) return [];
    const parsed: unknown = JSON.parse(raw);
    return Array.isArray(parsed) ? (parsed as InAppError[]) : [];
  } catch {
    return [];
  }
}

function writeErrors(userId: string, errors: InAppError[]): void {
  try {
    window.localStorage.setItem(ERRORS_KEY_PREFIX + userId, JSON.stringify(errors));
  } catch {
    // storage unavailable or full: drop silently
  }
}

function newId(): string {
  try {
    return crypto.randomUUID();
  } catch {
    return `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
  }
}

export function recordInAppError(entry: { type: 'error' | 'warning'; title: string; message?: string }): void {
  if (!currentUserId) return;
  const error: InAppError = {
    id: newId(),
    type: entry.type,
    title: entry.title,
    message: entry.message,
    occurredAt: new Date().toISOString(),
    path: window.location.pathname + window.location.hash,
  };
  const next = [error, ...readErrors(currentUserId)].slice(0, IN_APP_ERROR_LIMIT);
  writeErrors(currentUserId, next);
  notify();
}

export function getInAppErrors(): InAppError[] {
  return currentUserId ? readErrors(currentUserId) : [];
}

export function clearInAppErrors(): void {
  if (!currentUserId) return;
  try {
    window.localStorage.removeItem(ERRORS_KEY_PREFIX + currentUserId);
  } catch {
    // ignore
  }
  notify();
}

export function getInAppLastOpened(): string | null {
  if (!currentUserId) return null;
  try {
    return window.localStorage.getItem(LAST_OPENED_KEY_PREFIX + currentUserId);
  } catch {
    return null;
  }
}

export function setInAppLastOpened(iso: string): void {
  if (!currentUserId) return;
  try {
    window.localStorage.setItem(LAST_OPENED_KEY_PREFIX + currentUserId, iso);
  } catch {
    // ignore
  }
  notify();
}

export function subscribeInAppErrors(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}
