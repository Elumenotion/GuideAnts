import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router';
import { api } from '../../../services/api';
import type { TeamReadDto, TeamSharingDto } from '../../../types/team';
import { getErrorMessage } from '../utils';

export function TeamSharingView() {
  const [teams, setTeams] = useState<TeamReadDto[]>([]);
  const [selectedTeamId, setSelectedTeamId] = useState<string | null>(null);
  const [detail, setDetail] = useState<TeamSharingDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [detailLoading, setDetailLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [detailError, setDetailError] = useState<string | null>(null);

  const loadTeams = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const loaded = await api.teams.me();
      setTeams(loaded);
      setSelectedTeamId((current) => current ?? (loaded[0]?.teamId ?? null));
    } catch (loadError) {
      setError(getErrorMessage(loadError, 'Failed to load your teams.'));
    } finally {
      setLoading(false);
    }
  }, []);

  const loadDetail = useCallback(async (teamId: string) => {
    setDetailLoading(true);
    setDetailError(null);
    try {
      setDetail(await api.teams.get(teamId));
    } catch (loadError) {
      setDetail(null);
      setDetailError(getErrorMessage(loadError, 'Failed to load team details.'));
    } finally {
      setDetailLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadTeams();
  }, [loadTeams]);

  useEffect(() => {
    if (selectedTeamId) {
      void loadDetail(selectedTeamId);
    } else {
      setDetail(null);
    }
  }, [selectedTeamId, loadDetail]);

  if (loading) {
    return <p className="text-sm text-gray-500">Loading your teams…</p>;
  }

  if (error) {
    return (
      <div className="rounded border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700" role="alert">
        {error}
      </div>
    );
  }

  if (teams.length === 0) {
    return (
      <div className="rounded border border-gray-200 bg-white px-4 py-6 text-sm text-gray-700">
        You are not a member of any team yet. Ask a global administrator to approve your account and assign you to a team.
      </div>
    );
  }

  const selected = teams.find((team) => team.teamId === selectedTeamId) ?? null;

  return (
    <div className="space-y-6">
      <h2 className="text-lg font-semibold text-gray-900">Teams</h2>
      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        {teams.map((team) => (
          <button
            key={team.teamId}
            type="button"
            onClick={() => setSelectedTeamId(team.teamId)}
            aria-pressed={selectedTeamId === team.teamId}
            className={`rounded border px-4 py-3 text-left ${selectedTeamId === team.teamId ? 'border-blue-500 bg-blue-50' : 'border-gray-200 bg-white hover:border-gray-300'}`}
          >
            <span className="block font-medium text-gray-900">{team.name}</span>
            <span className="mt-1 block text-sm text-gray-600">Your role: {team.teamRole ?? '—'}</span>
            <span className="block text-sm text-gray-600">{team.memberCount} members · {team.projectCount} projects</span>
            {team.teamRole === 'Owner' && (
              <span className="mt-2 block text-sm font-medium text-blue-600">Team Guides</span>
            )}
          </button>
        ))}
      </div>

      {selected && (
        <div className="rounded border border-gray-200 bg-white px-4 py-4">
          <div className="flex items-center justify-between">
            <h3 className="text-base font-semibold text-gray-900">{selected.name}</h3>
            {selected.teamRole === 'Owner' && (
              <Link to={`/teams/${selected.teamId}/guides`} className="text-sm font-medium text-blue-600 hover:underline">
                Team Guides
              </Link>
            )}
          </div>
          {detailLoading && <p className="mt-3 text-sm text-gray-500">Loading team details…</p>}
          {detailError && (
            <div className="mt-3 rounded border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700" role="alert">
              {detailError}
            </div>
          )}
          {detail && !detailLoading && (
            <div className="mt-4 space-y-6">
              <div>
                <h4 className="text-sm font-medium text-gray-700">Members</h4>
                <table className="mt-2 w-full text-left text-sm">
                  <thead>
                    <tr className="border-b border-gray-200 text-gray-500">
                      <th className="py-2 pr-4 font-medium">Name</th>
                      <th className="py-2 pr-4 font-medium">Email</th>
                      <th className="py-2 pr-4 font-medium">Global role</th>
                      <th className="py-2 font-medium">Team role</th>
                    </tr>
                  </thead>
                  <tbody>
                    {detail.members.map((member) => (
                      <tr key={member.userId} className="border-b border-gray-100">
                        <td className="py-2 pr-4">{member.name}</td>
                        <td className="py-2 pr-4">{member.email}</td>
                        <td className="py-2 pr-4">{member.globalRole}</td>
                        <td className="py-2">{member.teamRole}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div>
                <h4 className="text-sm font-medium text-gray-700">Projects</h4>
                {detail.projects.length === 0 ? (
                  <p className="mt-2 text-sm text-gray-500">No projects in this team yet.</p>
                ) : (
                  <ul className="mt-2 space-y-1 text-sm">
                    {detail.projects.map((project) => (
                      <li key={project.projectId}>
                        <Link to={`/projects/${project.projectId}`} className="text-blue-600 hover:underline">
                          {project.title}
                        </Link>
                      </li>
                    ))}
                  </ul>
                )}
              </div>
            </div>
          )}
        </div>
      )}
    </div>
  );
}
