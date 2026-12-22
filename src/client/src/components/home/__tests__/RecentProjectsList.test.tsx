import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import RecentProjectsList from '../RecentProjectsList';

vi.mock('../common/ConfirmationDialog', () => ({
  ConfirmationDialog: () => null,
}));

const noop = vi.fn();

const baseProps = {
  loading: false,
  menuOpen: null as string | null,
  contextMenuPosition: { x: 0, y: 0 },
  copyLoading: null as string | null,
  deleteLoading: null as string | null,
  showDeleteConfirm: false,
  projectToDelete: null as string | null,
  onToggleMenu: noop,
  onEdit: noop,
  onCopy: noop,
  onDelete: noop,
  onDeleteConfirm: noop,
  onDeleteCancel: noop,
};

describe('RecentProjectsList', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('shows the team name under the description when present', () => {
    render(
      <MemoryRouter>
        <RecentProjectsList
          {...baseProps}
          projects={[
            { id: 'p1', title: 'Alpha', description: 'First project', created: '2026-01-01', teamName: 'Zebra Team' },
            { id: 'p2', title: 'Beta', description: 'Second project', created: '2026-01-02', teamName: 'Alpha Team' },
          ]}
        />
      </MemoryRouter>,
    );

    expect(screen.getByText('Zebra Team')).toBeInTheDocument();
    expect(screen.getByText('Alpha Team')).toBeInTheDocument();
  });

  it('omits the team name line when teamName is null or undefined', () => {
    render(
      <MemoryRouter>
        <RecentProjectsList
          {...baseProps}
          projects={[
            { id: 'p1', title: 'Alpha', description: 'First project', created: '2026-01-01', teamName: null },
            { id: 'p2', title: 'Beta', description: 'Second project', created: '2026-01-02' },
          ]}
        />
      </MemoryRouter>,
    );

    expect(screen.getByText('Alpha')).toBeInTheDocument();
    expect(screen.getByText('Beta')).toBeInTheDocument();
    expect(screen.queryByText(/team/i)).not.toBeInTheDocument();
  });
});
