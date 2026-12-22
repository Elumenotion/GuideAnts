import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import {
  IN_APP_ERROR_LIMIT,
  clearInAppErrors,
  getInAppErrors,
  getInAppLastOpened,
  recordInAppError,
  setInAppErrorUser,
  setInAppLastOpened,
  subscribeInAppErrors,
} from '../inAppErrorLog';

describe('inAppErrorLog', () => {
  beforeEach(() => {
    localStorage.clear();
    setInAppErrorUser(null);
  });
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('keeps separate lists per user', () => {
    setInAppErrorUser('u1'); recordInAppError({ type: 'error', title: 'A' });
    setInAppErrorUser('u2'); expect(getInAppErrors()).toEqual([]);
    recordInAppError({ type: 'warning', title: 'B' });
    setInAppErrorUser('u1'); expect(getInAppErrors().map(e => e.title)).toEqual(['A']);
  });

  it('survives localStorage that throws', () => {
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error('quota'); });
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => { throw new Error('blocked'); });
    setInAppErrorUser('u1');
    expect(() => recordInAppError({ type: 'error', title: 'A' })).not.toThrow();
    expect(getInAppErrors()).toEqual([]);
    expect(getInAppLastOpened()).toBeNull();
    expect(() => setInAppLastOpened('2026-01-01T00:00:00Z')).not.toThrow();
    expect(() => clearInAppErrors()).not.toThrow();
  });

  it('ignores errors when no user is set', () => {
    recordInAppError({ type: 'error', title: 'A' });
    expect(getInAppErrors()).toEqual([]);
    expect(localStorage.length).toBe(0);
  });

  it('keeps the newest 100', () => {
    setInAppErrorUser('u1');
    for (let i = 1; i <= 105; i++) recordInAppError({ type: 'error', title: `E${i}` });
    const list = getInAppErrors();
    expect(IN_APP_ERROR_LIMIT).toBe(100);
    expect(list).toHaveLength(100);
    expect(list[0].title).toBe('E105');
  });

  it('stores path, id and occurredAt', () => {
    setInAppErrorUser('u1');
    recordInAppError({ type: 'warning', title: 'W', message: 'm' });
    const [e] = getInAppErrors();
    expect(e.path).toBe(window.location.pathname + window.location.hash);
    expect(e.id).toBeTruthy();
    expect(Number.isNaN(Date.parse(e.occurredAt))).toBe(false);
    expect(e.message).toBe('m');
  });

  it('clearInAppErrors empties the list', () => {
    setInAppErrorUser('u1');
    recordInAppError({ type: 'error', title: 'A' });
    clearInAppErrors();
    expect(getInAppErrors()).toEqual([]);
  });

  it('notifies subscribers on record and clear', () => {
    setInAppErrorUser('u1');
    const listener = vi.fn();
    const unsub = subscribeInAppErrors(listener);
    recordInAppError({ type: 'error', title: 'A' });
    expect(listener).toHaveBeenCalledTimes(1);
    clearInAppErrors();
    expect(listener).toHaveBeenCalledTimes(2);
    unsub();
    recordInAppError({ type: 'error', title: 'B' });
    expect(listener).toHaveBeenCalledTimes(2);
  });

  it('round-trips last opened per user', () => {
    setInAppErrorUser('u1');
    expect(getInAppLastOpened()).toBeNull();
    setInAppLastOpened('2026-01-01T00:00:00.000Z');
    expect(getInAppLastOpened()).toBe('2026-01-01T00:00:00.000Z');
    setInAppErrorUser('u2');
    expect(getInAppLastOpened()).toBeNull();
  });

  it('returns [] for corrupt stored data', () => {
    setInAppErrorUser('u1');
    localStorage.setItem('guideants.notifications.inAppErrors.u1', '{bad');
    expect(getInAppErrors()).toEqual([]);
  });

  it('notifies subscribers only when the user actually changes', () => {
    const listener = vi.fn();
    const unsubscribe = subscribeInAppErrors(listener);
    setInAppErrorUser('notify-user');
    expect(listener).toHaveBeenCalledTimes(1);
    setInAppErrorUser('notify-user');
    expect(listener).toHaveBeenCalledTimes(1);
    setInAppErrorUser(null);
    expect(listener).toHaveBeenCalledTimes(2);
    unsubscribe();
  });
});
