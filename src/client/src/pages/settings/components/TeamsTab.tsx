import { useCallback, useEffect, useMemo, useState } from 'react';
import { useAuth } from '../../../contexts/AuthContext';
import { TeamSharingView } from './TeamSharingView';
import { FaPlus, FaRedo, FaSpinner, FaTrash, FaUserPlus, FaUsers } from 'react-icons/fa';
import { api } from '../../../services/api';
import type { AdminUserSummaryDto } from '../../../services/api';
import type { TeamDetailDto, TeamMemberSummaryDto, TeamRole, TeamSummaryDto } from '../../../types/team';
import { useToast } from '../../../components/common/Toast';
import { ConfirmationDialog } from '../../../components/common/ConfirmationDialog';
import { getErrorMessage } from '../utils';
import { IconActionButton, TextActionButton } from './shared/ActionButtons';
import { UsersSubView } from './UsersTab';
import { ProjectMembersPanel } from './ProjectMembersPanel';

type SubView = 'teams' | 'members' | 'users';

interface ConfirmAction {
  kind: 'delete-team' | 'remove-member';
  team?: TeamSummaryDto | TeamDetailDto;
  member?: TeamMemberSummaryDto;
}

function hasActiveOwner(detail: TeamDetailDto): boolean {
  return detail.members.some((member) => member.teamRole === 'Owner' && member.isActive);
}

export function TeamsTab() {
  const { role } = useAuth();
  if (role !== 'Admin') {
    return <TeamSharingView />;
  }
  return <AdminTeamsTab />;
}

function AdminTeamsTab() {
  const { showToast } = useToast();
  const [subView, setSubView] = useState<SubView>('teams');
  const [teams, setTeams] = useState<TeamSummaryDto[]>([]);
  const [selectedTeamId, setSelectedTeamId] = useState<string | null>(null);
  const [staffingProjectId, setStaffingProjectId] = useState<string | null>(null);
  const [detail, setDetail] = useState<TeamDetailDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [detailLoading, setDetailLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [detailError, setDetailError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [newTeamName, setNewTeamName] = useState('');
  const [creating, setCreating] = useState(false);
  const [renaming, setRenaming] = useState(false);
  const [renameValue, setRenameValue] = useState('');
  const [confirmAction, setConfirmAction] = useState<ConfirmAction | null>(null);
  const [busyMemberId, setBusyMemberId] = useState<string | null>(null);
  const [approvedUsers, setApprovedUsers] = useState<AdminUserSummaryDto[]>([]);
  const [selectedUserId, setSelectedUserId] = useState('');
  const [selectedTeamRole, setSelectedTeamRole] = useState<TeamRole>('Member');
  const [addingMember, setAddingMember] = useState(false);

  const loadTeams = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      setTeams(await api.adminTeams.list());
    } catch (loadError) {
      setError(getErrorMessage(loadError, 'Failed to load teams.'));
    } finally {
      setLoading(false);
    }
  }, []);

  const loadDetail = useCallback(async (teamId: string) => {
    setDetailLoading(true);
    setDetailError(null);
    try {
      const nextDetail = await api.adminTeams.get(teamId);
      setDetail(nextDetail);
      setRenameValue(nextDetail.name);
    } catch (loadError) {
      setDetailError(getErrorMessage(loadError, 'Failed to load team details.'));
    } finally {
      setDetailLoading(false);
    }
  }, []);

  const loadApprovedUsers = useCallback(async () => {
    try {
      const users = await api.adminUsers.list({ status: 'active' });
      setApprovedUsers(users.filter((user) => user.role !== 'Pending' && user.isActive));
    } catch {
      setApprovedUsers([]);
    }
  }, []);

  useEffect(() => {
    void loadTeams();
  }, [loadTeams]);

  useEffect(() => {
    if (selectedTeamId) {
      void loadDetail(selectedTeamId);
    }
  }, [selectedTeamId, loadDetail]);

  useEffect(() => {
    if (subView === 'members') {
      void loadApprovedUsers();
    }
  }, [subView, loadApprovedUsers]);

  const selectTeam = (teamId: string) => {
    setSelectedTeamId(teamId);
    setStaffingProjectId(null);
    setDetail(null);
    setActionError(null);
    setSubView('members');
  };

  const refreshDetail = useCallback(async () => {
    if (selectedTeamId) {
      await loadDetail(selectedTeamId);
    }
    await loadTeams();
  }, [selectedTeamId, loadDetail, loadTeams]);

  const handleCreateTeam = async () => {
    const name = newTeamName.trim();
    if (!name) {
      return;
    }

    setCreating(true);
    setActionError(null);
    try {
      const created = await api.adminTeams.create(name);
      setNewTeamName('');
      showToast({ type: 'success', title: `Created team ${created.name}` });
      await loadTeams();
      selectTeam(created.teamId);
    } catch (createError) {
      setActionError(getErrorMessage(createError, 'Unable to create team.'));
    } finally {
      setCreating(false);
    }
  };

  const handleRenameTeam = async () => {
    if (!detail || !renameValue.trim() || renameValue.trim() === detail.name) {
      return;
    }

    setRenaming(true);
    setActionError(null);
    try {
      await api.adminTeams.rename(detail.teamId, renameValue.trim());
      showToast({ type: 'success', title: `Renamed team to ${renameValue.trim()}` });
      await refreshDetail();
    } catch (renameError) {
      setActionError(getErrorMessage(renameError, 'Unable to rename team.'));
    } finally {
      setRenaming(false);
    }
  };

  const handleAddMember = async () => {
    if (!detail || !selectedUserId) {
      return;
    }

    setAddingMember(true);
    setActionError(null);
    try {
      await api.adminTeams.addMember(detail.teamId, selectedUserId, selectedTeamRole);
      setSelectedUserId('');
      showToast({ type: 'success', title: 'Member added' });
      await refreshDetail();
    } catch (addError) {
      setActionError(getErrorMessage(addError, 'Unable to add member.'));
    } finally {
      setAddingMember(false);
    }
  };

  const handleChangeMemberRole = async (member: TeamMemberSummaryDto, role: TeamRole) => {
    if (!detail || role === member.teamRole) {
      return;
    }

    setBusyMemberId(member.userId);
    setActionError(null);
    try {
      await api.adminTeams.changeMemberRole(detail.teamId, member.userId, role);
      showToast({ type: 'success', title: `Updated team role for ${member.name}` });
      await refreshDetail();
    } catch (roleError) {
      setActionError(getErrorMessage(roleError, 'Unable to change team role.'));
    } finally {
      setBusyMemberId(null);
    }
  };

  const confirmPendingAction = async () => {
    if (!confirmAction) {
      return;
    }

    setActionError(null);
    try {
      if (confirmAction.kind === 'delete-team' && confirmAction.team) {
        await api.adminTeams.remove(confirmAction.team.teamId);
        showToast({ type: 'success', title: `Deleted team ${confirmAction.team.name}` });
        if (selectedTeamId === confirmAction.team.teamId) {
          setSelectedTeamId(null);
          setDetail(null);
          setSubView('teams');
        }
        await loadTeams();
      } else if (confirmAction.kind === 'remove-member' && confirmAction.team && confirmAction.member) {
        await api.adminTeams.removeMember(confirmAction.team.teamId, confirmAction.member.userId);
        showToast({ type: 'success', title: `Removed ${confirmAction.member.name} from team` });
        await refreshDetail();
      }
      setConfirmAction(null);
    } catch (confirmError) {
      setActionError(getErrorMessage(confirmError, 'Operation failed.'));
      setConfirmAction(null);
    }
  };

  const availableUsers = useMemo(() => {
    const memberIds = new Set(detail?.members.map((member) => member.userId) ?? []);
    return approvedUsers.filter((user) => !memberIds.has(user.userId));
  }, [approvedUsers, detail]);

  const renderTeamsList = () => (
    <div className="space-y-4">
      <div className="rounded border border-gray-200 bg-white p-5 shadow-sm">
        <div className="mb-5 flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 className="text-lg font-semibold text-gray-900">Teams</h2>
            <p className="mt-1 text-sm text-gray-600">Create, rename, and delete teams. Select a team to manage its members.</p>
          </div>
          <TextActionButton tone="neutral" icon={<FaRedo />} disabled={loading} onClick={() => void loadTeams()}>
            Refresh
          </TextActionButton>
        </div>

        <div className="flex flex-wrap items-end gap-3">
          <label className="block flex-1 min-w-56">
            <span className="mb-1 block text-sm font-medium text-gray-700">New team name</span>
            <input
              type="text"
              value={newTeamName}
              onChange={(event) => setNewTeamName(event.target.value)}
              className="w-full rounded border border-gray-300 px-3 py-2 text-sm text-gray-900 shadow-sm focus:border-blue-500 focus:outline-none focus:ring-1 focus:ring-blue-500"
            />
          </label>
          <TextActionButton tone="primary" icon={creating ? <FaSpinner className="animate-spin" /> : <FaPlus />} disabled={creating || !newTeamName.trim()} onClick={() => void handleCreateTeam()}>
            Create team
          </TextActionButton>
        </div>
        {actionError ? (
          <div className="mt-4 rounded border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700" role="alert">
            {actionError}
          </div>
        ) : null}
      </div>

      <div className="rounded border border-gray-200 bg-white p-5 shadow-sm">
        {loading ? (
          <div className="text-sm text-gray-600">Loading teams...</div>
        ) : error ? (
          <div className="rounded border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700" role="alert">
            {error}
          </div>
        ) : teams.length === 0 ? (
          <div className="text-sm text-gray-600">No teams yet. Create one above.</div>
        ) : (
          <div className="overflow-x-auto">
            <table className="min-w-full text-sm text-left text-gray-700">
              <thead className="text-xs uppercase text-gray-500 border-b border-gray-200">
                <tr>
                  <th className="px-3 py-2 font-semibold">Name</th>
                  <th className="px-3 py-2 font-semibold">Members</th>
                  <th className="px-3 py-2 font-semibold">Projects</th>
                  <th className="px-3 py-2 font-semibold text-right">Actions</th>
                </tr>
              </thead>
              <tbody>
                {teams.map((team) => (
                  <tr key={team.teamId} className="border-b border-gray-100">
                    <td className="px-3 py-2">
                      <button type="button" className="font-medium text-blue-600 hover:underline" onClick={() => selectTeam(team.teamId)}>
                        {team.name}
                      </button>
                    </td>
                    <td className="px-3 py-2">{team.memberCount}</td>
                    <td className="px-3 py-2">{team.projectCount}</td>
                    <td className="px-3 py-2">
                      <div className="flex items-center justify-end gap-1">
                        <IconActionButton label="Manage team members" tone="info" icon={<FaUsers />} onClick={() => selectTeam(team.teamId)} />
                        <IconActionButton label={`Delete team ${team.name}`} tone="danger" icon={<FaTrash />} onClick={() => setConfirmAction({ kind: 'delete-team', team })} />
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );

  const renderMembers = () => {
    if (!selectedTeamId) {
      return <div className="text-sm text-gray-600">Select a team to see its members.</div>;
    }

    if (detailLoading) {
      return <div className="text-sm text-gray-600">Loading team details...</div>;
    }

    if (detailError) {
      return (
        <div className="rounded border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700" role="alert">
          {detailError}
        </div>
      );
    }

    if (!detail) {
      return <div className="text-sm text-gray-600">Loading team details...</div>;
    }

    return (
      <div className="space-y-4">
        <div className="rounded border border-gray-200 bg-white p-5 shadow-sm">
          <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
            <div>
              <h2 className="text-lg font-semibold text-gray-900">Team members</h2>
              <p className="mt-1 text-sm text-gray-600">
                {detail.name} — {detail.projectCount} project{detail.projectCount === 1 ? '' : 's'}
              </p>
            </div>
            <TextActionButton tone="neutral" icon={<FaRedo />} disabled={detailLoading} onClick={() => void loadDetail(detail.teamId)}>
              Refresh
            </TextActionButton>
          </div>

          <div className="flex flex-wrap items-end gap-3">
            <label className="block min-w-48">
              <span className="mb-1 block text-sm font-medium text-gray-700">Team name</span>
              <input
                type="text"
                value={renameValue}
                onChange={(event) => setRenameValue(event.target.value)}
                className="w-full rounded border border-gray-300 px-3 py-2 text-sm text-gray-900 shadow-sm focus:border-blue-500 focus:outline-none focus:ring-1 focus:ring-blue-500"
              />
            </label>
            <TextActionButton tone="primary" disabled={renaming || !renameValue.trim() || renameValue.trim() === detail.name} onClick={() => void handleRenameTeam()}>
              Rename team
            </TextActionButton>
          </div>

          {!hasActiveOwner(detail) ? (
            <div className="mt-4 rounded border border-amber-200 bg-amber-50 px-3 py-2 text-sm text-amber-800" role="alert">
              This team has no active Owner. Ownership is never assigned automatically: promote an existing member
              to Owner, or add a new approved user as Owner, from this view.
            </div>
          ) : null}

          {actionError ? (
            <div className="mt-4 rounded border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700" role="alert">
              {actionError}
            </div>
          ) : null}

          {detail.projects.length > 0 ? (
            <div className="mt-4">
              <h3 className="mb-2 text-sm font-medium text-gray-700">Projects</h3>
              <ul className="space-y-1 text-sm text-gray-700">
                {detail.projects.map((project) => (
                  <li key={project.projectId} className="flex items-center justify-between gap-3">
                    <span>{project.title}{project.deleted ? ' (deleted)' : ''}</span>
                    <TextActionButton
                      tone={staffingProjectId === project.projectId ? 'primary' : 'neutral'}
                      icon={<FaUsers />}
                      disabled={project.deleted}
                      onClick={() => setStaffingProjectId(staffingProjectId === project.projectId ? null : project.projectId)}
                    >
                      {staffingProjectId === project.projectId ? 'Hide members' : 'Manage members'}
                    </TextActionButton>
                  </li>
                ))}
              </ul>
            </div>
          ) : null}

          {staffingProjectId ? (
            <div className="mt-4 rounded border border-gray-200 bg-gray-50 p-4">
              <h3 className="mb-3 text-sm font-medium text-gray-700">Project members</h3>
              <ProjectMembersPanel
                projectId={staffingProjectId}
                title={detail.projects.find((project) => project.projectId === staffingProjectId)?.title ?? ''}
              />
            </div>
          ) : null}
        </div>

        <div className="rounded border border-gray-200 bg-white p-5 shadow-sm">
          <div className="mb-4 flex flex-wrap items-end gap-3">
            <label className="block min-w-56">
              <span className="mb-1 block text-sm font-medium text-gray-700">Add existing approved user</span>
              <select
                value={selectedUserId}
                onChange={(event) => setSelectedUserId(event.target.value)}
                className="w-full rounded border border-gray-300 px-3 py-2 text-sm text-gray-900 shadow-sm focus:border-blue-500 focus:outline-none focus:ring-1 focus:ring-blue-500"
              >
                <option value="">Select a user</option>
                {availableUsers.map((user) => (
                  <option key={user.userId} value={user.userId}>
                    {user.name} ({user.email}) — {user.role}
                  </option>
                ))}
              </select>
            </label>
            <label className="block">
              <span className="mb-1 block text-sm font-medium text-gray-700">Team role</span>
              <select
                value={selectedTeamRole}
                onChange={(event) => setSelectedTeamRole(event.target.value as TeamRole)}
                className="rounded border border-gray-300 px-3 py-2 text-sm text-gray-900 shadow-sm focus:border-blue-500 focus:outline-none focus:ring-1 focus:ring-blue-500"
              >
                <option value="Owner">Owner</option>
                <option value="Member">Member</option>
              </select>
            </label>
            <TextActionButton tone="primary" icon={addingMember ? <FaSpinner className="animate-spin" /> : <FaUserPlus />} disabled={addingMember || !selectedUserId} onClick={() => void handleAddMember()}>
              Add member
            </TextActionButton>
          </div>

          {detail.members.length === 0 ? (
            <div className="text-sm text-gray-600">No members yet.</div>
          ) : (
            <div className="overflow-x-auto">
              <table className="min-w-full text-sm text-left text-gray-700">
                <thead className="text-xs uppercase text-gray-500 border-b border-gray-200">
                  <tr>
                    <th className="px-3 py-2 font-semibold">Name</th>
                    <th className="px-3 py-2 font-semibold">Email</th>
                    <th className="px-3 py-2 font-semibold">Global role</th>
                    <th className="px-3 py-2 font-semibold">Team role</th>
                    <th className="px-3 py-2 font-semibold text-right">Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {detail.members.map((member) => (
                    <tr key={member.userId} className="border-b border-gray-100">
                      <td className="px-3 py-2">{member.name}</td>
                      <td className="px-3 py-2">{member.email}</td>
                      <td className="px-3 py-2">{member.globalRole}</td>
                      <td className="px-3 py-2">
                        <select
                          aria-label={`Team role for ${member.name}`}
                          value={member.teamRole}
                          disabled={busyMemberId === member.userId}
                          onChange={(event) => void handleChangeMemberRole(member, event.target.value as TeamRole)}
                          className="rounded border border-gray-300 px-2 py-1 text-xs text-gray-900 shadow-sm focus:border-blue-500 focus:outline-none focus:ring-1 focus:ring-blue-500"
                        >
                          <option value="Owner">Owner</option>
                          <option value="Member">Member</option>
                        </select>
                      </td>
                      <td className="px-3 py-2">
                        <div className="flex items-center justify-end gap-1">
                          <IconActionButton
                            label={`Remove ${member.name} from team`}
                            tone="danger"
                            icon={<FaTrash />}
                            disabled={busyMemberId === member.userId}
                            onClick={() => setConfirmAction({ kind: 'remove-member', team: detail, member })}
                          />
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      </div>
    );
  };

  return (
    <section className="space-y-4">
      <div className="rounded border border-gray-200 bg-white p-5 shadow-sm">
        <div className="flex flex-wrap items-center gap-2" role="tablist" aria-label="Teams sections">
          {(
            [
              { key: 'teams', label: 'Teams' },
              { key: 'members', label: 'Team members' },
              { key: 'users', label: 'Users' },
            ] as Array<{ key: SubView; label: string }>
          ).map((item) => (
            <button
              key={item.key}
              type="button"
              role="tab"
              aria-selected={subView === item.key}
              onClick={() => setSubView(item.key)}
              className={`rounded px-3 py-2 text-sm font-medium ${
                subView === item.key ? 'bg-blue-600 text-white' : 'bg-gray-100 text-gray-700 hover:bg-gray-200'
              }`}
            >
              {item.label}
            </button>
          ))}
        </div>
      </div>

      {subView === 'teams' ? renderTeamsList() : null}
      {subView === 'members' ? renderMembers() : null}
      {subView === 'users' ? <UsersSubView /> : null}

      <ConfirmationDialog
        isOpen={confirmAction?.kind === 'delete-team'}
        onClose={() => setConfirmAction(null)}
        onConfirm={() => void confirmPendingAction()}
        title={confirmAction?.team ? `Delete team ${confirmAction.team.name}?` : 'Delete team?'}
        message={
          confirmAction?.team
            ? `This deletes the team "${confirmAction.team.name}" and all of its children and files, including ${confirmAction.team.projectCount} project${confirmAction.team.projectCount === 1 ? '' : 's'}. This cannot be undone.`
            : ''
        }
        confirmText="Delete team"
        confirmButtonClass="bg-red-600 hover:bg-red-700 text-white"
      />

      <ConfirmationDialog
        isOpen={confirmAction?.kind === 'remove-member'}
        onClose={() => setConfirmAction(null)}
        onConfirm={() => void confirmPendingAction()}
        title={confirmAction?.member ? `Remove ${confirmAction.member.name} from team?` : 'Remove member?'}
        message={
          confirmAction?.member
            ? `${confirmAction.member.name} (${confirmAction.member.email}) will lose access to this team and its projects.`
            : ''
        }
        confirmText="Remove member"
        confirmButtonClass="bg-red-600 hover:bg-red-700 text-white"
      />
    </section>
  );
}
