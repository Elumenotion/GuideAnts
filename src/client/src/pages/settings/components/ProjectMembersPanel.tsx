import { useCallback, useEffect, useState } from 'react';
import { FaRedo, FaSpinner, FaTrash, FaUserPlus } from 'react-icons/fa';
import { api } from '../../../services/api';
import type { ProjectMemberDto, ProjectMemberDetailDto } from '../../../types/project';
import type { ProjectRole } from '../../../types/team';
import { useToast } from '../../../components/common/Toast';
import { ConfirmationDialog } from '../../../components/common/ConfirmationDialog';
import { getErrorMessage } from '../utils';
import { IconActionButton, TextActionButton } from './shared/ActionButtons';

const PROJECT_ROLES: ProjectRole[] = ['Owner', 'Contributor', 'Reader'];

export function ProjectMembersPanel({ projectId, title }: { projectId: string; title: string }) {
  const { showToast } = useToast();
  const [detail, setDetail] = useState<ProjectMemberDetailDto | null>(null);
  const [availableUsers, setAvailableUsers] = useState<ProjectMemberDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [selectedUserId, setSelectedUserId] = useState('');
  const [selectedRole, setSelectedRole] = useState<ProjectRole>('Reader');
  const [adding, setAdding] = useState(false);
  const [busyUserId, setBusyUserId] = useState<string | null>(null);
  const [removeTarget, setRemoveTarget] = useState<ProjectMemberDto | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const [members, available] = await Promise.all([
        api.projectRoles.list(projectId),
        api.projectRoles.availableUsers(projectId),
      ]);
      setDetail({
        projectId,
        title,
        members,
      });
      setAvailableUsers(available);
    } catch (loadError) {
      setError(getErrorMessage(loadError, 'Failed to load project members.'));
    } finally {
      setLoading(false);
    }
  }, [projectId, title]);

  useEffect(() => {
    void load();
  }, [load]);

  const handleAdd = async () => {
    if (!selectedUserId) {
      return;
    }
    setAdding(true);
    setActionError(null);
    try {
      const next = await api.projectRoles.add(projectId, selectedUserId, selectedRole);
      setDetail(next);
      setSelectedUserId('');
      showToast({ type: 'success', title: 'Project member added' });
      await load();
    } catch (addError) {
      setActionError(getErrorMessage(addError, 'Unable to add project member.'));
    } finally {
      setAdding(false);
    }
  };

  const handleChangeRole = async (member: ProjectMemberDto, role: ProjectRole) => {
    if (role === member.projectRole) {
      return;
    }
    setBusyUserId(member.userId);
    setActionError(null);
    try {
      const next = await api.projectRoles.changeRole(projectId, member.userId, role);
      setDetail(next);
      showToast({ type: 'success', title: `Updated project role for ${member.name}` });
    } catch (roleError) {
      setActionError(getErrorMessage(roleError, 'Unable to change project role.'));
    } finally {
      setBusyUserId(null);
    }
  };

  const confirmRemove = async () => {
    if (!removeTarget) {
      return;
    }
    setBusyUserId(removeTarget.userId);
    setActionError(null);
    try {
      const next = await api.projectRoles.remove(projectId, removeTarget.userId);
      setDetail(next);
      showToast({ type: 'success', title: `Removed ${removeTarget.name} from project` });
    } catch (removeError) {
      setActionError(getErrorMessage(removeError, 'Unable to remove project member.'));
    } finally {
      setBusyUserId(null);
      setRemoveTarget(null);
    }
  };

  if (loading) {
    return <div className="text-sm text-gray-600">Loading project members...</div>;
  }

  if (error) {
    return (
      <div className="rounded border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700" role="alert">
        {error}
      </div>
    );
  }

  const members = detail?.members ?? [];

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-end gap-3">
        <label className="block min-w-56">
          <span className="mb-1 block text-sm font-medium text-gray-700">Add team member</span>
          <select
            value={selectedUserId}
            onChange={(event) => setSelectedUserId(event.target.value)}
            className="w-full rounded border border-gray-300 px-3 py-2 text-sm text-gray-900 shadow-sm focus:border-blue-500 focus:outline-none focus:ring-1 focus:ring-blue-500"
          >
            <option value="">Select a team member</option>
            {availableUsers.map((user) => (
              <option key={user.userId} value={user.userId}>
                {user.name} ({user.email}) — {user.globalRole}
              </option>
            ))}
          </select>
        </label>
        <label className="block">
          <span className="mb-1 block text-sm font-medium text-gray-700">Project role</span>
          <select
            value={selectedRole}
            onChange={(event) => setSelectedRole(event.target.value as ProjectRole)}
            className="rounded border border-gray-300 px-3 py-2 text-sm text-gray-900 shadow-sm focus:border-blue-500 focus:outline-none focus:ring-1 focus:ring-blue-500"
          >
            {PROJECT_ROLES.map((role) => (
              <option key={role} value={role}>
                {role}
              </option>
            ))}
          </select>
        </label>
        <TextActionButton
          tone="primary"
          icon={adding ? <FaSpinner className="animate-spin" /> : <FaUserPlus />}
          disabled={adding || !selectedUserId}
          onClick={() => void handleAdd()}
        >
          Add project member
        </TextActionButton>
        <TextActionButton tone="neutral" icon={<FaRedo />} disabled={loading} onClick={() => void load()}>
          Refresh
        </TextActionButton>
      </div>

      {actionError ? (
        <div className="rounded border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700" role="alert">
          {actionError}
        </div>
      ) : null}

      {members.length === 0 ? (
        <div className="text-sm text-gray-600">No project members yet.</div>
      ) : (
        <div className="overflow-x-auto">
          <table className="min-w-full text-sm text-left text-gray-700">
            <thead className="text-xs uppercase text-gray-500 border-b border-gray-200">
              <tr>
                <th className="px-3 py-2 font-semibold">Name</th>
                <th className="px-3 py-2 font-semibold">Email</th>
                <th className="px-3 py-2 font-semibold">Global role</th>
                <th className="px-3 py-2 font-semibold">Project role</th>
                <th className="px-3 py-2 font-semibold text-right">Actions</th>
              </tr>
            </thead>
            <tbody>
              {members.map((member) => (
                <tr key={member.userId} className="border-b border-gray-100">
                  <td className="px-3 py-2">{member.name}</td>
                  <td className="px-3 py-2">{member.email}</td>
                  <td className="px-3 py-2">{member.globalRole}</td>
                  <td className="px-3 py-2">
                    <select
                      aria-label={`Project role for ${member.name}`}
                      value={member.projectRole}
                      disabled={busyUserId === member.userId}
                      onChange={(event) => void handleChangeRole(member, event.target.value as ProjectRole)}
                      className="rounded border border-gray-300 px-2 py-1 text-xs text-gray-900 shadow-sm focus:border-blue-500 focus:outline-none focus:ring-1 focus:ring-blue-500"
                    >
                      {PROJECT_ROLES.map((role) => (
                        <option key={role} value={role}>
                          {role}
                        </option>
                      ))}
                    </select>
                  </td>
                  <td className="px-3 py-2">
                    <div className="flex items-center justify-end gap-1">
                      <IconActionButton
                        label={`Remove ${member.name} from project`}
                        tone="danger"
                        icon={<FaTrash />}
                        disabled={busyUserId === member.userId}
                        onClick={() => setRemoveTarget(member)}
                      />
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <ConfirmationDialog
        isOpen={removeTarget !== null}
        onClose={() => setRemoveTarget(null)}
        onConfirm={() => void confirmRemove()}
        title={removeTarget ? `Remove ${removeTarget.name} from project?` : 'Remove member?'}
        message={
          removeTarget
            ? `${removeTarget.name} (${removeTarget.email}) will lose access to this project.`
            : ''
        }
        confirmText="Remove member"
        confirmButtonClass="bg-red-600 hover:bg-red-700 text-white"
      />
    </div>
  );
}
