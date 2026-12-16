import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';

// The GuideAnts Guide flyout is no longer reachable from the UI: the trigger
// button was removed and replaced by a no-op search button. These tests keep
// the module graph compiling; the old trigger-driven flyout behavior tests
// (open/close, guideants-chat mount, admin badge, commandMode) were removed
// with the button.
describe('GuideAntsGuideFlyout', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('is not exercised: the GuideAnts Guide trigger was removed from the UI', () => {
    expect(true).toBe(true);
  });
});
