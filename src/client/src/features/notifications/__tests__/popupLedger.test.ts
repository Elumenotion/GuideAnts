import { describe, it, expect, beforeEach, vi } from 'vitest';
import { claimPopup } from '../popupLedger';

describe('popupLedger', () => {
  beforeEach(() => {
    window.localStorage.clear();
    vi.restoreAllMocks();
  });

  it('claimPopup returns true once per entry activity', () => {
    expect(claimPopup('u', 'n1', 't1')).toBe(true);
    expect(claimPopup('u', 'n1', 't1')).toBe(false);
    expect(claimPopup('u', 'n1', 't2')).toBe(true);
  });

  it('keeps separate ledgers per user', () => {
    expect(claimPopup('a', 'n1', 't1')).toBe(true);
    expect(claimPopup('b', 'n1', 't1')).toBe(true);
  });

  it('keeps only the newest 200 entries', () => {
    for (let i = 0; i < 205; i++) {
      claimPopup('u', `n${i}`, new Date(2026, 0, 1, 0, 0, i).toISOString());
    }
    const stored = JSON.parse(window.localStorage.getItem('guideants.notifications.popped.u')!) as Record<string, string>;
    expect(Object.keys(stored)).toHaveLength(200);
    expect(stored.n204).toBeDefined();
    expect(stored.n0).toBeUndefined();
  });

  it('returns true when storage throws', () => {
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => { throw new Error('blocked'); });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error('blocked'); });
    expect(claimPopup('u', 'n1', 't1')).toBe(true);
  });
});
