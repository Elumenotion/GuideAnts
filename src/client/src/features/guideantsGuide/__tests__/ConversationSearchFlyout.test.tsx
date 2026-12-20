import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom';

vi.unmock('../ConversationSearchFlyout');

const searchMock = vi.fn();
const assignMock = vi.fn();

vi.mock('../../../services/api', () => ({
  api: {
    conversations: {
      search: (query: unknown) => searchMock(query),
    },
  },
}));

/** jsdom's window.location is non-configurable; swap in a stand-in per test. */
function stubLocation(overrides: Partial<Location>): () => void {
  const original = window.location;
  Object.defineProperty(window, 'location', {
    configurable: true,
    writable: true,
    value: { ...original, ...overrides },
  });
  return () => {
    Object.defineProperty(window, 'location', {
      configurable: true,
      writable: true,
      value: original,
    });
  };
}

import { ConversationSearchFlyout } from '../ConversationSearchFlyout';
import type { ConversationSearchResultDto } from '../../../types/conversation';

const RESULT: ConversationSearchResultDto = {
  conversationId: 'conv-1',
  title: 'Quarterly planning',
  lastActivity: new Date().toISOString(),
  weight: 3,
  url: '/projects/proj-1/notebooks/noteb-1?conversation=conv-1',
};

describe('ConversationSearchFlyout scope selector', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    searchMock.mockResolvedValue([]);
  });

  it('notebook scope: offers notebook, project and global', () => {
    render(
      <ConversationSearchFlyout
        initialScope="notebook"
        projectId="proj-1"
        notebookId="noteb-1"
        onClose={vi.fn()}
      />
    );
    const group = screen.getByRole('group', { name: 'Search scope' });
    expect(within(group).getByRole('button', { name: 'This notebook' })).toBeInTheDocument();
    expect(within(group).getByRole('button', { name: 'This project' })).toBeInTheDocument();
    expect(within(group).getByRole('button', { name: 'All conversations' })).toBeInTheDocument();
  });

  it('project scope: offers project and global but not notebook', () => {
    render(
      <ConversationSearchFlyout initialScope="project" projectId="proj-1" onClose={vi.fn()} />
    );
    const group = screen.getByRole('group', { name: 'Search scope' });
    expect(within(group).getByRole('button', { name: 'This project' })).toBeInTheDocument();
    expect(within(group).getByRole('button', { name: 'All conversations' })).toBeInTheDocument();
    expect(within(group).queryByRole('button', { name: 'This notebook' })).not.toBeInTheDocument();
  });

  it('global scope: offers global only', () => {
    render(<ConversationSearchFlyout initialScope="global" onClose={vi.fn()} />);
    const group = screen.getByRole('group', { name: 'Search scope' });
    expect(within(group).getByRole('button', { name: 'All conversations' })).toBeInTheDocument();
    expect(within(group).queryByRole('button', { name: 'This project' })).not.toBeInTheDocument();
    expect(within(group).queryByRole('button', { name: 'This notebook' })).not.toBeInTheDocument();
  });

  it('preserves API ordering (date desc, then weight desc)', async () => {
    // Regression: the flyout used to re-sort by date alone, discarding the
    // weight tiebreak the API applies. API order must reach the list as-is.
    const olderHeavy: ConversationSearchResultDto = {
      conversationId: 'conv-old-heavy',
      title: 'Older heavy match',
      lastActivity: '2026-12-18T10:00:00Z',
      weight: 10,
      url: '/projects/proj-1/notebooks/noteb-1?conversation=conv-old-heavy',
    };
    const newerLight: ConversationSearchResultDto = {
      conversationId: 'conv-new-light',
      title: 'Newer light match',
      lastActivity: '2026-12-19T10:00:00Z',
      weight: 1,
      url: '/projects/proj-1/notebooks/noteb-1?conversation=conv-new-light',
    };
    // API order: date desc dominates weight (newer first), weight breaks
    // same-date ties.
    searchMock.mockResolvedValue([newerLight, olderHeavy]);
    const user = userEvent.setup();
    render(
      <ConversationSearchFlyout initialScope="global" onClose={vi.fn()} />
    );
    await user.type(screen.getByPlaceholderText('Search for conversations...'), 'match');
    const newer = await screen.findByRole('button', { name: 'Newer light match' });
    const older = screen.getByRole('button', { name: 'Older heavy match' });
    expect(newer.compareDocumentPosition(older) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('changing the selection re-searches with the new scope', async () => {
    const user = userEvent.setup();
    render(
      <ConversationSearchFlyout
        initialScope="project"
        projectId="proj-1"
        onClose={vi.fn()}
      />
    );
    await user.type(screen.getByPlaceholderText('Search for conversations...'), 'plan');
    await waitFor(() => expect(searchMock).toHaveBeenCalled());
    expect(searchMock).toHaveBeenLastCalledWith(
      expect.objectContaining({ search: 'plan', scope: 'project', projectId: 'proj-1' })
    );

    await user.click(screen.getByRole('button', { name: 'All conversations' }));
    await waitFor(() =>
      expect(searchMock).toHaveBeenLastCalledWith(
        expect.objectContaining({ search: 'plan', scope: 'global' })
      )
    );
    expect(
      screen.getByRole('button', { name: 'All conversations' })
    ).toHaveAttribute('aria-pressed', 'true');
  });

  it('clicking a result loads the notebook URL with the conversation param', async () => {
    searchMock.mockResolvedValue([RESULT]);
    const onClose = vi.fn();
    const restore = stubLocation({
      pathname: '/',
      search: '',
      assign: assignMock as unknown as (url: string) => void,
    });
    try {
      const user = userEvent.setup();
      render(
        <ConversationSearchFlyout
          initialScope="global"
          projectId="proj-1"
          notebookId="noteb-1"
          onClose={onClose}
        />
      );
      await user.type(screen.getByPlaceholderText('Search for conversations...'), 'quarterly');
      const link = await screen.findByRole('button', { name: 'Quarterly planning' });
      await user.click(link);

      expect(onClose).toHaveBeenCalledTimes(1);
      expect(assignMock).toHaveBeenCalledWith('/projects/proj-1/notebooks/noteb-1?c=conv-1');
    } finally {
      restore();
    }
  });

  it('same notebook: assigns to ?c= (no same-route no-op)', async () => {
    searchMock.mockResolvedValue([RESULT]);
    const restore = stubLocation({
      pathname: '/projects/proj-1/notebooks/noteb-1',
      search: '',
      assign: assignMock as unknown as (url: string) => void,
    });
    try {
      const user = userEvent.setup();
      render(
        <ConversationSearchFlyout
          initialScope="notebook"
          projectId="proj-1"
          notebookId="noteb-1"
          onClose={vi.fn()}
        />
      );
      await user.type(screen.getByPlaceholderText('Search for conversations...'), 'quarterly');
      const link = await screen.findByRole('button', { name: 'Quarterly planning' });
      await user.click(link);

      expect(assignMock).toHaveBeenCalledWith('/projects/proj-1/notebooks/noteb-1?c=conv-1');
    } finally {
      restore();
    }
  });

  it('same notebook with a stale ?c= still assigns directly', async () => {
    // Regression: a stale ?c= in the URL must not change behavior; the
    // page reads '?c=' only at mount, so every click is a full load.
    searchMock.mockResolvedValue([RESULT]);
    const restore = stubLocation({
      pathname: '/projects/proj-1/notebooks/noteb-1',
      search: '?c=stale-convo',
      assign: assignMock as unknown as (url: string) => void,
    });
    try {
      const user = userEvent.setup();
      render(
        <ConversationSearchFlyout
          initialScope="notebook"
          projectId="proj-1"
          notebookId="noteb-1"
          onClose={vi.fn()}
        />
      );
      await user.type(screen.getByPlaceholderText('Search for conversations...'), 'quarterly');
      const link = await screen.findByRole('button', { name: 'Quarterly planning' });
      await user.click(link);

      expect(assignMock).toHaveBeenCalledWith('/projects/proj-1/notebooks/noteb-1?c=conv-1');
    } finally {
      restore();
    }
  });
});
