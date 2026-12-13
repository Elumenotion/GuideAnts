import { describe, expect, it } from 'vitest';
import {
  deriveSharedDisplayState,
  SHARED_DISPLAY_STATE_LABELS,
  isPathInsideSharedFolder,
} from '../sharedDisplayState';

describe('deriveSharedDisplayState (plan E2)', () => {
  it('maps Active + Linked to Linked', () => {
    expect(deriveSharedDisplayState('Active', 'Linked')).toBe('Linked');
  });

  it('maps Active + no link (list summary) to LinkError conservatively', () => {
    // The summary-only path passes null; unmatched states collapse to the
    // conservative, visible outcome — never PendingRestart.
    expect(deriveSharedDisplayState('Active', null)).toBe('LinkError');
  });

  it('maps Error folder status to LinkError regardless of link', () => {
    expect(deriveSharedDisplayState('Error', 'Linked')).toBe('LinkError');
    expect(deriveSharedDisplayState('Error', null)).toBe('LinkError');
  });

  it('maps LinkError / PendingLink to LinkError', () => {
    expect(deriveSharedDisplayState('Active', 'LinkError')).toBe('LinkError');
    expect(deriveSharedDisplayState('Active', 'PendingLink')).toBe('LinkError');
  });

  it('never returns PendingRestart — the state R12 says cannot occur', () => {
    const states = ['Active', 'Error', 'Removed'] as const;
    const links = ['PendingLink', 'Linked', 'LinkError', 'Unlinked', null] as const;
    for (const status of states) {
      for (const link of links) {
        const result = deriveSharedDisplayState(status, link);
        expect(result).not.toBe('PendingRestart');
        expect(['Linked', 'LinkError']).toContain(result);
      }
    }
  });

  it('labels Linked as Shared (the shared badge, not the host-mount badge)', () => {
    expect(SHARED_DISPLAY_STATE_LABELS.Linked).toBe('Shared');
  });
});

describe('isPathInsideSharedFolder', () => {
  it('matches the exact leaf', () => {
    expect(isPathInsideSharedFolder('TeamShare', 'TeamShare')).toBe(true);
  });

  it('matches children but not siblings with a shared prefix', () => {
    expect(isPathInsideSharedFolder('TeamShare/inner/file.md', 'TeamShare')).toBe(true);
    expect(isPathInsideSharedFolder('TeamShareX/file.md', 'TeamShare')).toBe(false);
    expect(isPathInsideSharedFolder('Other/file.md', 'TeamShare')).toBe(false);
  });

  it('rejects empty inputs', () => {
    expect(isPathInsideSharedFolder('', 'TeamShare')).toBe(false);
    expect(isPathInsideSharedFolder('TeamShare/x', '')).toBe(false);
  });
});
