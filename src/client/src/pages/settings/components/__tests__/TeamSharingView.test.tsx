import { describe, expect, it, vi, beforeEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import '@testing-library/jest-dom';
import { TeamSharingView } from '../TeamSharingView';
import { api } from '../../../../services/api';

vi.mock('../../../../services/api', () => ({
  api: {
    teams: {
      me: vi.fn(),
      get: vi.fn(),
    },
  },
}));

const myTeams = [
  { teamId: 'team-1', name: 'Alpha', teamRole: 'Owner' as const, memberCount: 2, projectCount: 1 },
  { teamId: 'team-2', name: 'Beta', teamRole: 'Contributor' as const, memberCount: 1, projectCount: 0 },
];

const detail = {
  teamId: 'team-1',
  name: 'Alpha',
  teamRole: 'Owner' as const,
  members: [
    {
      userId: 'user-1',
      name: 'Owner User',
      email: 'owner@example.com',
      globalRole: 'Contributor' as const,
      isActive: true,
      teamRole: 'Owner' as const,
      projectRoles: {},
    },
  ],
  projects: [{ projectId: 'project-1', title: 'Project One', deleted: false }],
};

function renderView() {
  return render(
    <MemoryRouter>
      <TeamSharingView />
    </MemoryRouter>,
  );
}

describe('TeamSharingView', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(api.teams.me).mockResolvedValue(myTeams);
    vi.mocked(api.teams.get).mockResolvedValue(detail);
  });

  it('lists all of the caller\'s teams read-only with members and projects', async () => {
    renderView();
    expect((await screen.findAllByText('Alpha')).length).toBeGreaterThanOrEqual(2);
    expect(screen.getByText('Beta')).toBeInTheDocument();
    expect(await screen.findByText('owner@example.com')).toBeInTheDocument();
    expect(screen.getByText('Project One')).toBeInTheDocument();
    // Read-only: no mutation controls anywhere.
    expect(screen.queryByRole('button', { name: /add|remove|delete|invite/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /create/i })).not.toBeInTheDocument();
    // Team Guides entry only for the Owner team.
    expect(screen.getByRole('link', { name: 'Team Guides' })).toHaveAttribute('href', '/teams/team-1/guides');
  });

  it('shows the empty state when the caller has no teams', async () => {
    vi.mocked(api.teams.me).mockResolvedValue([]);
    renderView();
    expect(await screen.findByText(/not a member of any team yet/i)).toBeInTheDocument();
    expect(api.teams.get).not.toHaveBeenCalled();
  });

  it('loads a different team on selection', async () => {
    const user = userEvent.setup();
    renderView();
    await screen.findAllByText('Alpha');
    await user.click(screen.getByText('Beta'));
    await waitFor(() => expect(api.teams.get).toHaveBeenCalledWith('team-2'));
  });
});
