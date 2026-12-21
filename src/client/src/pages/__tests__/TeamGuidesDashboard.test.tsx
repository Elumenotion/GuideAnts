import { describe, expect, it, vi, beforeEach } from 'vitest';
import userEvent from '@testing-library/user-event';
import { render, screen, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom';
import { MemoryRouter, Routes, Route } from 'react-router';
import { ToastProvider } from '../../components/common/Toast';
import TeamGuidesDashboard from '../TeamGuidesDashboard';
import { api } from '../../services/api';
import type { GuideDto, AssistantDto } from '../../types/guides';
import type { TeamReadDto } from '../../types/team';

vi.mock('../../tour/useRegisterTour', () => ({
  useRegisterTour: vi.fn(),
}));

vi.mock('../../services/api', () => ({
  api: {
    teams: { me: vi.fn() },
    projects: { getUserProjects: vi.fn() },
    teamGuides: {
      guides: {
        list: vi.fn(),
        delete: vi.fn(),
        export: vi.fn(),
        import: vi.fn(),
        getPublishedInProject: vi.fn(),
        publish: vi.fn(),
        validateFriendlyName: vi.fn(),
      },
      assistants: {
        list: vi.fn(),
        delete: vi.fn(),
        export: vi.fn(),
        import: vi.fn(),
      },
    },
  },
}));

const ownerTeam: TeamReadDto = {
  teamId: 'team-1',
  name: 'Alpha',
  teamRole: 'Owner',
  memberCount: 3,
  projectCount: 2,
};

const memberTeam: TeamReadDto = {
  teamId: 'team-1',
  name: 'Alpha',
  teamRole: 'Member',
  memberCount: 3,
  projectCount: 2,
};

const guide: GuideDto = {
  id: 'guide-1',
  name: 'Team Research',
  description: 'Private to Alpha',
  toolCount: 2,
  crewMemberCount: 1,
  created: '2026-01-01T00:00:00Z',
};

const assistant: AssistantDto = {
  id: 'assistant-1',
  name: 'Team Helper',
  description: 'Private assistant',
  toolCount: 1,
  crewNames: [],
  created: '2026-01-01T00:00:00Z',
};

function renderDashboard(initialPath = '/teams/team-1/guides') {
  return render(
    <ToastProvider>
      <MemoryRouter initialEntries={[initialPath]}>
        <Routes>
          <Route path="/teams/:teamId/guides" element={<TeamGuidesDashboard />} />
          <Route path="/teams/:teamId/guides/guide/new" element={<div>New guide editor</div>} />
          <Route path="/teams/:teamId/guides/guide/:guideId" element={<div>Guide editor</div>} />
          <Route path="/teams/:teamId/guides/assistant/new" element={<div>New assistant editor</div>} />
          <Route path="/teams/:teamId/guides/assistant/:assistantId" element={<div>Assistant editor</div>} />
        </Routes>
      </MemoryRouter>
    </ToastProvider>,
  );
}

describe('TeamGuidesDashboard', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(api.teams.me).mockResolvedValue([ownerTeam]);
    vi.mocked(api.teamGuides.guides.list).mockResolvedValue([guide]);
    vi.mocked(api.teamGuides.assistants.list).mockResolvedValue([assistant]);
    vi.mocked(api.teamGuides.guides.getPublishedInProject).mockResolvedValue(null);
    vi.mocked(api.projects.getUserProjects).mockResolvedValue([]);
  });

  it('lists only the team’s guides and assistants for an Owner', async () => {
    renderDashboard();

    expect(await screen.findByText('Team Research')).toBeInTheDocument();
    expect(api.teamGuides.guides.list).toHaveBeenCalledWith('team-1');
    expect(api.teamGuides.assistants.list).toHaveBeenCalledWith('team-1');

    await userEvent.setup().click(screen.getByRole('button', { name: /Assistants/ }));
    expect(await screen.findByText('Team Helper')).toBeInTheDocument();
  });

  it('creates a guide through the team route', async () => {
    const user = userEvent.setup();
    renderDashboard();

    await user.click(await screen.findByRole('button', { name: /Create Guide/i }));

    expect(await screen.findByText('New guide editor')).toBeInTheDocument();
  });

  it('edits a guide through the team route', async () => {
    const user = userEvent.setup();
    renderDashboard();

    await user.click(await screen.findByRole('button', { name: 'Edit' }));

    expect(await screen.findByText('Guide editor')).toBeInTheDocument();
  });

  it('deletes a guide through api.teamGuides with the teamId', async () => {
    const user = userEvent.setup();
    vi.mocked(api.teamGuides.guides.delete).mockResolvedValue(undefined);
    renderDashboard();

    await user.click(await screen.findByRole('button', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Delete' }));

    await waitFor(() => {
      expect(api.teamGuides.guides.delete).toHaveBeenCalledWith('team-1', 'guide-1');
    });
  });

  it('publishes only into projects of the same team', async () => {
    const user = userEvent.setup();
    vi.mocked(api.projects.getUserProjects).mockResolvedValue([
      { id: 'project-1', title: 'Alpha Project', description: '', created: '2026-01-01T00:00:00Z', canCreateContent: true, teamId: 'team-1', teamName: 'Alpha' },
      { id: 'project-2', title: 'Other Team Project', description: '', created: '2026-01-01T00:00:00Z', canCreateContent: true, teamId: 'team-2', teamName: 'Beta' },
    ]);
    vi.mocked(api.teamGuides.guides.publish).mockResolvedValue({ id: 'pub-1', guideId: 'guide-1' } as any);
    renderDashboard();

    await user.click(await screen.findByRole('button', { name: 'Publish' }));
    await user.selectOptions(await screen.findByLabelText(/Publish into project/i), 'project-1');

    const options = screen.getAllByRole('option').map((o) => o.textContent);
    expect(options).toContain('Alpha Project');
    expect(options).not.toContain('Other Team Project');

    await user.click(screen.getByRole('button', { name: 'Publish Guide' }));

    await waitFor(() => {
      expect(api.teamGuides.guides.publish).toHaveBeenCalledWith(
        'team-1',
        'guide-1',
        expect.objectContaining({ projectId: 'project-1' }),
      );
    });
  });

  it('shows no management actions to a team Member', async () => {
    vi.mocked(api.teams.me).mockResolvedValue([memberTeam]);
    renderDashboard();

    // The server guard is Owner-only, so a Member sees the denial state and
    // the list endpoints are never called.
    // The denial view has its own 'Team guides' heading; waiting for it
    // guarantees loadData has settled (the main UI shows a same-worded
    // Member banner before the denial state lands).
    expect(await screen.findByRole('heading', { name: 'Team guides' })).toBeInTheDocument();
    expect(screen.getByText(/You are a team Member/i)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Create Guide/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Create Assistant/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
    expect(api.teamGuides.guides.list).not.toHaveBeenCalled();
    expect(api.teamGuides.assistants.list).not.toHaveBeenCalled();
  });

  it('denies access when the caller is not a member of the team', async () => {
    vi.mocked(api.teams.me).mockResolvedValue([]);
    renderDashboard();

    expect(await screen.findByText(/do not have access/i)).toBeInTheDocument();
    expect(api.teamGuides.guides.list).not.toHaveBeenCalled();
  });

  it('does not offer global-admin-only surfaces from the team route', async () => {
    renderDashboard();

    expect(await screen.findByText('Team Research')).toBeInTheDocument();
    // No global guides navigation and no skill-store tab on the team surface.
    expect(screen.queryByText(/Skill Store/i)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Open Guides/i })).not.toBeInTheDocument();
  });
});
