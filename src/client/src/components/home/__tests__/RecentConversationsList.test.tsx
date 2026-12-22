import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import RecentConversationsList from '../RecentConversationsList';
import { api } from '../../../services/api';

vi.mock('../../../services/api', () => ({
  api: {
    conversations: { getUserConversations: vi.fn() },
  },
}));

const conversation = (overrides: Record<string, unknown> = {}) => ({
  id: 'conv-1',
  title: 'My conversation',
  notebookId: 'nb-1',
  notebookTitle: 'My notebook',
  projectId: 'proj-1',
  projectTitle: 'My project',
  created: '2026-01-01T00:00:00Z',
  lastActivity: '2026-01-02T00:00:00Z',
  ...overrides,
});

describe('RecentConversationsList', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    (api.conversations.getUserConversations as ReturnType<typeof vi.fn>).mockResolvedValue({
      items: [],
      totalCount: 0,
      page: 1,
      pageSize: 10,
      totalPages: 0,
    });
  });

  it('renders a TEAM column between PROJECT and DATE', async () => {
    (api.conversations.getUserConversations as ReturnType<typeof vi.fn>).mockResolvedValue({
      items: [conversation({ teamName: 'Zebra Team' })],
      totalCount: 1,
      page: 1,
      pageSize: 10,
      totalPages: 1,
    });

    render(
      <MemoryRouter>
        <RecentConversationsList pageSize={10} />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Zebra Team')).toBeInTheDocument();
    const headers = screen.getAllByRole('columnheader').map((h) => h.textContent);
    expect(headers).toEqual(['Title', 'Notebook', 'Project', 'Team', 'Date']);
  });

  it('renders an empty TEAM cell when teamName is null or undefined', async () => {
    (api.conversations.getUserConversations as ReturnType<typeof vi.fn>).mockResolvedValue({
      items: [
        conversation({ id: 'conv-1', title: 'No team', teamName: null }),
        conversation({ id: 'conv-2', title: 'Legacy', teamName: undefined }),
      ],
      totalCount: 2,
      page: 1,
      pageSize: 10,
      totalPages: 1,
    });

    render(
      <MemoryRouter>
        <RecentConversationsList pageSize={10} />
      </MemoryRouter>,
    );

    expect(await screen.findByText('No team')).toBeInTheDocument();
    expect(screen.getByText('Legacy')).toBeInTheDocument();
    const rows = screen.getAllByRole('row').slice(1);
    expect(rows).toHaveLength(2);
    for (const row of rows) {
      const cells = row.querySelectorAll('td');
      expect(cells).toHaveLength(5);
      expect(cells[3].textContent).toBe('');
    }
  });
});
