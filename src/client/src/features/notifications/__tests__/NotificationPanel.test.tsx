import React from 'react';
import { describe, it, expect, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom';
import { NotificationPanel } from '../NotificationPanel';
import { getRouterType } from '../../../utils/environment';
import type { BellEntry, ServerNotification, NotificationItem } from '../types';

vi.mock('../../../utils/environment', () => ({
  getRouterType: vi.fn(() => 'browser'),
}));

const NOW = new Date().toISOString();

function notif(over: Partial<ServerNotification> = {}): ServerNotification {
  return {
    id: 'n1', category: 'fileFailure', workKind: 'extraction', title: 'Extraction failed', errorText: 'boom',
    createdUtc: NOW, lastActivityUtc: NOW, itemCount: 1, fixedCount: 0, isMine: false, foundAtUpgrade: false,
    canRetry: true, items: [], ...over,
  };
}
const server = (n: ServerNotification): BellEntry => ({ source: 'server', key: n.id, sortTime: n.lastActivityUtc, notification: n });
const props = (entries: BellEntry[], over = {}) => ({
  entries, canRetry: true, onRetry: vi.fn(), onClearAll: vi.fn(), onNavigate: vi.fn(), ...over,
});
const item = (i: number, fixed = false): NotificationItem => ({
  id: `i${i}`, displayName: `file${i}.pdf`, failedUtc: NOW, fixedUtc: fixed ? NOW : null,
  link: { kind: 'contentFile', projectId: 'p1', fileId: `f${i}` },
});

describe('NotificationPanel', () => {
  it('shows the empty state', () => {
    render(<NotificationPanel {...props([])} />);
    expect(screen.getByText('No notifications yet. Failures and finished work will show up here.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Clear all' })).toBeDisabled();
  });
  it('shows 150 of 200 fixed', () => {
    render(<NotificationPanel {...props([server(notif({ itemCount: 200, fixedCount: 150 }))])} />);
    expect(screen.getByText('150 of 200 fixed')).toBeInTheDocument();
  });
  it('shows Fixed when fully fixed', () => {
    render(<NotificationPanel {...props([server(notif({ fixedCount: 1, fixedUtc: NOW }))])} />);
    expect(screen.getByText('Fixed just now')).toBeInTheDocument();
  });
  it('Show files lists items and "and 50 more"', async () => {
    const items = Array.from({ length: 3 }, (_, i) => item(i, i === 0));
    render(<NotificationPanel {...props([server(notif({ itemCount: 53, fixedCount: 1, items }))])} />);
    await userEvent.click(screen.getByRole('button', { name: 'Show files' }));
    expect(screen.getByText('file0.pdf')).toBeInTheDocument();
    expect(screen.getByText('file2.pdf')).toBeInTheDocument();
    expect(screen.getByText('and 50 more')).toBeInTheDocument();
  });
  it('shows Retry all only when canRetry', () => {
    const n = notif({ itemCount: 3, items: [item(0), item(1), item(2)] });
    const { rerender } = render(<NotificationPanel {...props([server(n)])} />);
    expect(screen.getByRole('button', { name: 'Retry all' })).toBeInTheDocument();
    rerender(<NotificationPanel {...props([server(n)], { canRetry: false })} />);
    expect(screen.queryByRole('button', { name: /Retry/ })).toBeNull();
  });
  it('single item shows Retry and calls onRetry', async () => {
    const p = props([server(notif({ items: [item(0)] }))]);
    render(<NotificationPanel {...p} />);
    await userEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(p.onRetry).toHaveBeenCalledWith('n1');
    expect(p.onNavigate).not.toHaveBeenCalled();
  });
  it('Clear all calls onClearAll', async () => {
    const p = props([server(notif())]);
    render(<NotificationPanel {...p} />);
    await userEvent.click(screen.getByRole('button', { name: 'Clear all' }));
    expect(p.onClearAll).toHaveBeenCalled();
  });
  it('shows the found-at-upgrade line', () => {
    render(<NotificationPanel {...props([server(notif({ foundAtUpgrade: true }))])} />);
    expect(screen.getByText('Found when notifications were turned on')).toBeInTheDocument();
  });
  it('clicking a single file failure navigates to its file', async () => {
    const p = props([server(notif({ items: [item(1)] }))]);
    render(<NotificationPanel {...p} />);
    await userEvent.click(screen.getByText('Extraction failed'));
    expect(p.onNavigate).toHaveBeenCalledWith('/projects/p1?section=contentFiles&item=f1');
  });
  it('clicking an item in a group uses the item link', async () => {
    const p = props([server(notif({ itemCount: 2, items: [item(1), item(2)] }))]);
    render(<NotificationPanel {...p} />);
    await userEvent.click(screen.getByRole('button', { name: 'Show files' }));
    await userEvent.click(screen.getByText('file2.pdf'));
    expect(p.onNavigate).toHaveBeenCalledWith('/projects/p1?section=contentFiles&item=f2');
  });
  it('shows a load error with Try again instead of the empty state', async () => {
    const p = props([], { loadError: 'Network Error', onRefresh: vi.fn() });
    render(<NotificationPanel {...p} />);
    expect(screen.getByRole('alert')).toHaveTextContent("Couldn't load notifications.");
    expect(screen.getByText('Network Error')).toBeInTheDocument();
    expect(screen.queryByText(/No notifications yet/)).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(p.onRefresh).toHaveBeenCalledTimes(1);
  });
  it('shows a short error line above existing entries when a refresh fails', async () => {
    const p = props([server(notif())], { loadError: 'Network Error', onRefresh: vi.fn() });
    render(<NotificationPanel {...p} />);
    expect(screen.getByRole('alert')).toHaveTextContent("Couldn't refresh notifications.");
    expect(screen.getByText('Extraction failed')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(p.onRefresh).toHaveBeenCalledTimes(1);
  });
  it('shows no error line without a load error', () => {
    render(<NotificationPanel {...props([server(notif())], { loadError: null, onRefresh: vi.fn() })} />);
    expect(screen.queryByRole('alert')).toBeNull();
  });
  it('chat-turn completions open the conversation in a new tab', () => {
    const n = notif({
      category: 'completion', workKind: 'scheduledJob' as never, canRetry: false,
      link: { kind: 'conversation', projectId: 'p1', notebookId: 'n1', conversationId: 'c1' },
    });
    render(<NotificationPanel {...props([server(n)])} />);
    const link = screen.getByRole('link', { name: /Extraction failed/ });
    expect(link).toHaveAttribute('href', '/projects/p1/notebooks/n1?c=c1');
    expect(link).toHaveAttribute('target', '_blank');
    expect(link).toHaveAttribute('rel', 'noreferrer');
  });
  it('chat-turn completions prefix the route for HashRouter', () => {
    vi.mocked(getRouterType).mockReturnValueOnce('hash');
    const n = notif({
      category: 'completion', workKind: 'scheduledJob' as never, canRetry: false,
      link: { kind: 'conversation', projectId: 'p1', notebookId: 'n1', conversationId: 'c1' },
    });
    render(<NotificationPanel {...props([server(n)])} />);
    const link = screen.getByRole('link', { name: /Extraction failed/ });
    expect(link).toHaveAttribute('href', '#/projects/p1/notebooks/n1?c=c1');
  });
  it('non-conversation links still navigate in place', async () => {
    const p = props([server(notif({
      category: 'completion', workKind: 'scheduledJob' as never, canRetry: false,
      link: { kind: 'notebook', projectId: 'p1', notebookId: 'n1' },
    }))]);
    render(<NotificationPanel {...p} />);
    await userEvent.click(screen.getByText('Extraction failed'));
    expect(p.onNavigate).toHaveBeenCalledWith('/projects/p1/notebooks/n1');
  });
  it('in-app errors show path text and do not navigate', async () => {
    const p = props([{ source: 'browser', key: 'b1', sortTime: NOW,
      error: { id: 'b1', type: 'error', title: 'Save failed', message: 'nope', occurredAt: NOW, path: '/projects/p9' } }]);
    render(<NotificationPanel {...p} />);
    expect(screen.getByText('/projects/p9')).toBeInTheDocument();
    await userEvent.click(screen.getByText('Save failed'));
    expect(p.onNavigate).not.toHaveBeenCalled();
  });
});
