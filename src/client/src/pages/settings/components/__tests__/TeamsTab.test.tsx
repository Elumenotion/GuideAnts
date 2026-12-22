import { describe, expect, it, vi, beforeEach } from 'vitest';
import userEvent from '@testing-library/user-event';
import { render, screen, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ToastProvider } from '../../../../components/common/Toast';
import { TeamsTab } from '../TeamsTab';
import { api } from '../../../../services/api';

vi.mock('../../../../contexts/AuthContext', () => ({
  useAuth: () => ({ role: 'Admin' }),
}));

vi.mock('../../../../services/api', () => ({
  api: {
    adminTeams: {
      list: vi.fn(),
      create: vi.fn(),
      get: vi.fn(),
      rename: vi.fn(),
      remove: vi.fn(),
      addMember: vi.fn(),
      changeMemberRole: vi.fn(),
      removeMember: vi.fn(),
    },
    adminUsers: {
      list: vi.fn(),
      approve: vi.fn(),
      changeRole: vi.fn(),
      deactivate: vi.fn(),
      reactivate: vi.fn(),
      setPassword: vi.fn(),
    },
  },
}));

const summary = {
  teamId: 'team-1',
  name: 'Alpha',
  memberCount: 1,
  projectCount: 2,
  createdByUserId: 'admin-1',
  created: '2026-01-01T00:00:00Z',
};

const detail = {
  teamId: 'team-1',
  name: 'Alpha',
  createdByUserId: 'admin-1',
  created: '2026-01-01T00:00:00Z',
  projectCount: 2,
  members: [
    {
      userId: 'user-owner',
      name: 'Owner User',
      email: 'owner@example.com',
      globalRole: 'Contributor' as const,
      isActive: true,
      teamRole: 'Owner' as const,
      projectRoles: {},
    },
  ],
  projects: [
    { projectId: 'project-1', title: 'Project One', deleted: false },
    { projectId: 'project-2', title: 'Project Two', deleted: false },
  ],
};

const approvedUser = {
  userId: 'user-approved',
  name: 'Approved User',
  email: 'approved@example.com',
  role: 'Contributor' as const,
  isActive: true,
  mustChangePassword: false,
  created: '2026-01-01T00:00:00Z',
};

function renderTeamsTab() {
  return render(
    <ToastProvider>
      <TeamsTab />
    </ToastProvider>,
  );
}

describe('TeamsTab', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(api.adminTeams.list).mockResolvedValue([summary]);
    vi.mocked(api.adminTeams.get).mockResolvedValue(detail);
    vi.mocked(api.adminUsers.list).mockResolvedValue([approvedUser]);
  });

  it('shows the D11 structure: Teams, Team members, and Users sub-views', async () => {
    renderTeamsTab();

    expect(screen.getByRole('tab', { name: 'Teams' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Team members' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Users' })).toBeInTheDocument();
    expect(await screen.findByText('Alpha')).toBeInTheDocument();
  });

  it('creates a team and selects it for member management', async () => {
    const user = userEvent.setup();
    vi.mocked(api.adminTeams.create).mockResolvedValue(detail);
    renderTeamsTab();

    await user.type(await screen.findByLabelText('New team name'), 'Beta');
    await user.click(screen.getByRole('button', { name: /Create team/i }));

    await waitFor(() => {
      expect(api.adminTeams.create).toHaveBeenCalledWith('Beta');
    });
    expect(await screen.findByText('Owner User')).toBeInTheDocument();
  });

  it('adds an approved user to a team', async () => {
    const user = userEvent.setup();
    vi.mocked(api.adminTeams.addMember).mockResolvedValue(detail);
    renderTeamsTab();

    await user.click(await screen.findByText('Alpha'));
    const picker = await screen.findByLabelText('Add existing approved user');
    await user.selectOptions(picker, 'user-approved');
    await user.click(screen.getByRole('button', { name: /Add member/i }));

    await waitFor(() => {
      expect(api.adminTeams.addMember).toHaveBeenCalledWith('team-1', 'user-approved', 'Contributor');
    });
  });

  it('removes a member after confirmation', async () => {
    const user = userEvent.setup();
    vi.mocked(api.adminTeams.removeMember).mockResolvedValue(detail);
    renderTeamsTab();

    await user.click(await screen.findByText('Alpha'));
    await user.click(await screen.findByLabelText('Remove Owner User from team'));
    await user.click(await screen.findByRole('button', { name: /Remove member/i }));

    await waitFor(() => {
      expect(api.adminTeams.removeMember).toHaveBeenCalledWith('team-1', 'user-owner');
    });
  });

  it('surfaces the last-Owner guard message from the server', async () => {
    const user = userEvent.setup();
    vi.mocked(api.adminTeams.removeMember).mockRejectedValueOnce(
      new Error('Cannot remove the last team Owner.'),
    );
    renderTeamsTab();

    await user.click(await screen.findByText('Alpha'));
    await user.click(await screen.findByLabelText('Remove Owner User from team'));
    await user.click(await screen.findByRole('button', { name: /Remove member/i }));

    expect(await screen.findByText(/Cannot remove the last team Owner/i)).toBeInTheDocument();
  });

  it('requires explicit confirmation naming the team and its project count before deleting', async () => {
    const user = userEvent.setup();
    vi.mocked(api.adminTeams.remove).mockResolvedValue(undefined);
    renderTeamsTab();

    await user.click(await screen.findByLabelText('Delete team Alpha'));
    const dialog = await screen.findByText(/Delete team Alpha\?/i);
    expect(dialog).toBeInTheDocument();
    expect(screen.getByText(/2 projects/i)).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /^Delete team$/i }));

    await waitFor(() => {
      expect(api.adminTeams.remove).toHaveBeenCalledWith('team-1');
    });
  });

  it('approves a pending user from the Users sub-view before adding them to a team', async () => {
    const user = userEvent.setup();
    const pendingUser = {
      userId: 'user-pending',
      name: 'Pending User',
      email: 'pending@example.com',
      role: 'Pending' as const,
      isActive: false,
      mustChangePassword: false,
      created: '2026-01-01T00:00:00Z',
    };
    vi.mocked(api.adminUsers.list).mockResolvedValue([pendingUser]);
    vi.mocked(api.adminUsers.approve).mockResolvedValue(undefined as never);
    renderTeamsTab();

    await user.click(screen.getByRole('tab', { name: 'Users' }));
    await user.click(await screen.findByLabelText('Approve user'));

    await waitFor(() => {
      expect(api.adminUsers.approve).toHaveBeenCalledWith('user-pending', 'Contributor');
    });
  });
});
