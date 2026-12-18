import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import '@testing-library/jest-dom';

const ctx = vi.hoisted(() => ({ value: null as unknown }));
vi.mock('../NotificationsProvider', () => ({ useNotifications: () => ctx.value }));

import { NotificationBell } from '../NotificationBell';

function value(unreadCount: number) {
  return {
    entries: [], unreadCount, canRetry: false, loadError: null,
    markOpened: vi.fn().mockResolvedValue(undefined), clearAll: vi.fn(), retry: vi.fn(), refresh: vi.fn(),
  };
}
const renderBell = () => render(<MemoryRouter><NotificationBell /></MemoryRouter>);

describe('NotificationBell', () => {
  beforeEach(() => { ctx.value = value(0); });

  it('renders nothing without the provider', () => {
    ctx.value = null;
    const { container } = renderBell();
    expect(container).toBeEmptyDOMElement();
  });
  it('is pinned', () => {
    expect((NotificationBell as unknown as { headerPinned?: boolean }).headerPinned).toBe(true);
  });
  it('hides the badge at zero', () => {
    renderBell();
    expect(screen.queryByTestId('notification-badge')).toBeNull();
    expect(screen.getByRole('button', { name: 'Notifications' })).toBeInTheDocument();
  });
  it('shows 3', () => {
    ctx.value = value(3);
    renderBell();
    expect(screen.getByTestId('notification-badge')).toHaveTextContent('3');
    expect(screen.getByRole('button', { name: 'Notifications, 3 new' })).toBeInTheDocument();
  });
  it('shows 99+ for 120', () => {
    ctx.value = value(120);
    renderBell();
    expect(screen.getByTestId('notification-badge')).toHaveTextContent('99+');
  });
  it('opening calls markOpened and shows the panel', async () => {
    const v = value(2);
    ctx.value = v;
    renderBell();
    const btn = screen.getByRole('button', { name: 'Notifications, 2 new' });
    await userEvent.click(btn);
    expect(v.markOpened).toHaveBeenCalledTimes(1);
    expect(screen.getByText('No notifications yet. Failures and finished work will show up here.')).toBeInTheDocument();
    expect(btn).toHaveAttribute('aria-expanded', 'true');
  });
  it('Escape closes the panel', async () => {
    renderBell();
    await userEvent.click(screen.getByRole('button', { name: 'Notifications' }));
    expect(screen.getByText(/No notifications yet/)).toBeInTheDocument();
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByText(/No notifications yet/)).toBeNull();
  });
  it('shows a failed load in the panel and Try again refreshes', async () => {
    const v = { ...value(0), loadError: 'Network Error' };
    ctx.value = v;
    renderBell();
    await userEvent.click(screen.getByRole('button', { name: 'Notifications' }));
    expect(screen.getByText("Couldn't load notifications.")).toBeInTheDocument();
    expect(screen.queryByText(/No notifications yet/)).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(v.refresh).toHaveBeenCalledTimes(1);
  });
  it('outside click closes the panel', async () => {
    renderBell();
    await userEvent.click(screen.getByRole('button', { name: 'Notifications' }));
    await userEvent.click(document.body);
    expect(screen.queryByText(/No notifications yet/)).toBeNull();
  });
});
