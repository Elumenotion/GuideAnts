const KEY_PREFIX = 'guideants.notifications.popped.';
const MAX_ENTRIES = 200;

/**
 * Cross-tab guard so each entry activity pops up in only one tab.
 * Returns true when the caller should show the pop-up. If storage is unavailable
 * it returns true (a duplicate pop-up beats a missed one).
 */
export function claimPopup(userId: string, notificationId: string, lastActivityUtc: string): boolean {
  const key = KEY_PREFIX + userId;
  try {
    let ledger: Record<string, string> = {};
    const raw = window.localStorage.getItem(key);
    if (raw) {
      const parsed: unknown = JSON.parse(raw);
      if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
        ledger = parsed as Record<string, string>;
      }
    }
    if (ledger[notificationId] === lastActivityUtc) return false;
    ledger[notificationId] = lastActivityUtc;
    const newest = Object.entries(ledger)
      .sort((a, b) => (a[1] < b[1] ? 1 : a[1] > b[1] ? -1 : 0))
      .slice(0, MAX_ENTRIES);
    window.localStorage.setItem(key, JSON.stringify(Object.fromEntries(newest)));
    return true;
  } catch {
    return true;
  }
}
