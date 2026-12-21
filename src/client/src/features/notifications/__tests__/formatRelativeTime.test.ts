import { describe, it, expect } from 'vitest';
import { formatRelativeTime } from '../formatRelativeTime';

const now = new Date('2026-01-02T12:00:00Z');
describe('formatRelativeTime', () => {
  it('just now under 60 s', () => expect(formatRelativeTime('2026-01-02T11:59:30Z', now)).toBe('just now'));
  it('minutes', () => expect(formatRelativeTime('2026-01-02T11:55:00Z', now)).toBe('5 min ago'));
  it('hours', () => expect(formatRelativeTime('2026-01-02T09:00:00Z', now)).toBe('3 h ago'));
  it('days', () => expect(formatRelativeTime('2025-12-30T12:00:00Z', now)).toBe('3 d ago'));
  it('parses offsets as dates, not strings', () => expect(formatRelativeTime('2026-01-02T13:55:00+02:00', now)).toBe('5 min ago'));
  it('future clamps to just now', () => expect(formatRelativeTime('2026-01-02T12:05:00Z', now)).toBe('just now'));
});
