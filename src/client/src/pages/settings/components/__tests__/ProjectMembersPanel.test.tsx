import { describe, expect, it, vi, beforeEach } from 'vitest';
import userEvent from '@testing-library/user-event';
import { render, screen, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom';
import { ToastProvider } from '../../../../components/common/Toast';
import { ProjectMembersPanel } from '../ProjectMembersPanel';
import { api } from '../../../../services/api';

vi.mock('../../../../services/api', () => ({
  api: {
    projectRoles: {
      list: vi.fn(),
      availableUsers: vi.fn(),
      add: vi.fn(),
      changeRole: vi.fn(),
      remove: vi.fn(),
      replace: vi.fn(),
    },
  },
}));

const members = [
  {
    userId: 'user-owner',
    name: 'Owner User',
    email: 'owner@example.com',
    globalRole: 'Contributor' as const,
    isActive: true,
    projectRole: 'Owner' as const,
    assignedByUserId: 'admin-1',
  },
  {
    userId: 'user-reader',
    name: 'Reader User',
    email: 'reader@example.com',
    globalRole: 'Contributor' as const,
    isActive: true,
    projectRole: 'Reader' as const,
    assignedByUserId: 'user-owner',
  },
];

const availableUsers = [
  {
    userId: 'user-available',
    name: 'Available User',
    email: 'available@example.com',
    globalRole: 'Contributor' as const,
    isActive: true,
    projectRole: 'Reader' as const,
    assignedByUserId: null,
  },
];

function renderPanel() {
  return render(
    <ToastProvider>
      <ProjectMembersPanel projectId="project-1" title="Project One" />
    </ToastProvider>,
  );
}

describe('ProjectMembersPanel', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(api.projectRoles.list).mockResolvedValue(members);
    vi.mocked(api.projectRoles.availableUsers).mockResolvedValue(availableUsers);
  });

  it('renders members and the available-users picker limited to team members', async () => {
    renderPanel();

    expect(await screen.findByText('Owner User')).toBeInTheDocument();
    expect(screen.getByText('Reader User')).toBeInTheDocument();
    expect(screen.getByRole('option', { name: /Available User/ })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /Owner User/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /Reader User/ })).not.toBeInTheDocument();
  });

  it('adds a member with the selected project role', async () => {
    vi.mocked(api.projectRoles.add).mockResolvedValue({
      projectId: 'project-1',
      title: 'Project One',
      members: [...members, { ...availableUsers[0], projectRole: 'Contributor' }],
    });
    vi.mocked(api.projectRoles.list).mockResolvedValueOnce(members).mockResolvedValueOnce([
      ...members,
      { ...availableUsers[0], projectRole: 'Contributor' },
    ]);
    vi.mocked(api.projectRoles.availableUsers).mockResolvedValueOnce(availableUsers).mockResolvedValueOnce([]);

    renderPanel();

    await screen.findByText('Owner User');
    await userEvent.selectOptions(screen.getByLabelText(/Add team member/i), 'user-available');
    await userEvent.selectOptions(screen.getByLabelText('Project role'), 'Contributor');
    await userEvent.click(screen.getByRole('button', { name: /Add project member/i }));

    await waitFor(() => expect(api.projectRoles.add).toHaveBeenCalledWith('project-1', 'user-available', 'Contributor'));
  });

  it('changes a member role', async () => {
    vi.mocked(api.projectRoles.changeRole).mockResolvedValue({
      projectId: 'project-1',
      title: 'Project One',
      members: members.map((member) => (member.userId === 'user-reader' ? { ...member, projectRole: 'Contributor' } : member)),
    });

    renderPanel();

    await screen.findByText('Reader User');
    await userEvent.selectOptions(screen.getByLabelText('Project role for Reader User'), 'Contributor');

    await waitFor(() => expect(api.projectRoles.changeRole).toHaveBeenCalledWith('project-1', 'user-reader', 'Contributor'));
  });

  it('surfaces the Owner-immovable guard message', async () => {
    vi.mocked(api.projectRoles.changeRole).mockRejectedValue(new Error('The project Owner cannot be demoted.'));

    renderPanel();

    await screen.findByText('Owner User');
    await userEvent.selectOptions(screen.getByLabelText('Project role for Owner User'), 'Reader');

    expect(await screen.findByText(/The project Owner cannot be demoted/i)).toBeInTheDocument();
  });

  it('removes a member after confirmation', async () => {
    vi.mocked(api.projectRoles.remove).mockResolvedValue({
      projectId: 'project-1',
      title: 'Project One',
      members: [members[0]],
    });

    renderPanel();

    await screen.findByText('Reader User');
    await userEvent.click(screen.getByRole('button', { name: /Remove Reader User from project/i }));
    await userEvent.click(screen.getByRole('button', { name: /^Remove member$/i }));

    await waitFor(() => expect(api.projectRoles.remove).toHaveBeenCalledWith('project-1', 'user-reader'));
  });
});
