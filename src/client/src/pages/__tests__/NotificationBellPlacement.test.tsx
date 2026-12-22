import React from 'react';
import { describe, it, expect, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import '@testing-library/jest-dom';

vi.mock('../../features/notifications/NotificationsProvider', () => ({
  useNotifications: () => ({
    entries: [], unreadCount: 0, canRetry: false, loadError: null,
    markOpened: vi.fn(), clearAll: vi.fn(), retry: vi.fn(), refresh: vi.fn(),
  }),
}));

import { HeaderActionsBar } from '../../components/common/HeaderActionsBar';
import { SettingsButton } from '../../components/common/SettingsButton';
import { NotificationBell } from '../../features/notifications/NotificationBell';

describe('NotificationBell placement', () => {
  it('comes right after Open Settings in DOM order', () => {
    render(
      <MemoryRouter>
        <HeaderActionsBar>
          <SettingsButton />
          <NotificationBell />
        </HeaderActionsBar>
      </MemoryRouter>,
    );
    const names = screen.getAllByRole('button').map((b) => b.getAttribute('aria-label'));
    expect(names.indexOf('Notifications')).toBe(names.indexOf('Open Settings') + 1);
  });
});
