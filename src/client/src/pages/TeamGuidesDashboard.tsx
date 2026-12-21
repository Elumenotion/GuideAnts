import { useState, useEffect, useMemo } from 'react';
import { useNavigate, useParams, useSearchParams } from 'react-router';
import { api } from '../services/api';
import type { GuideDto, AssistantDto, PublishedGuideDto, PublishGuideDto } from '../types/guides';
import type { TeamReadDto } from '../types/team';
import { useToast } from '../components/common/Toast';
import LoadingSpinner from '../components/LoadingSpinner';
import { GuideCard } from '../components/guides/GuideCard';
import { AssistantCard } from '../components/guides/AssistantCard';
import { GuidesHeader } from '../components/guides/GuidesHeader';
import { GuidesFilterBar } from '../components/guides/GuidesFilterBar';
import { GuidesTabs, type GuidesTab } from '../components/guides/GuidesTabs';
import { EmptyState } from '../components/guides/EmptyState';
import { ConfirmationDialog } from '../components/common/ConfirmationDialog';
import { PublishGuideDialog } from '../components/guides/PublishGuideDialog';
import { HeaderActionsBar } from '../components/common/HeaderActionsBar';
import { HomeButton } from '../components/common/HomeButton';
import { SettingsButton } from '../components/common/SettingsButton';
import { useRegisterTour } from '../tour/useRegisterTour';

/**
 * Team-scoped Guides & Assistants dashboard (P6).
 *
 * Modelled on GlobalGuides, but every call goes through api.teamGuides under
 * /api/teams/{teamId}/.... The caller is gated by team role from
 * GET /api/teams/me (P3): only team Owners manage guides here. The server
 * enforces the same rule (RequireApprovedUser + the EnsureGuideManageAccess
 * guard, 404 for non-owners), so a Member or non-member who reaches this
 * route sees an access-denied state, never a list.
 *
 * Publishing offers only projects of this team: the publish dialog selects
 * from GET /projects filtered by the project's teamId, and the server
 * rejects foreign-team projects (404).
 */
export default function TeamGuidesDashboard() {
  const { teamId } = useParams<{ teamId: string }>();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const { showToast } = useToast();

  // Only guides/assistants tabs exist on the team surface (no skill store,
  // no project API endpoints tab). Normalize anything else to 'guides'.
  const rawTab = (searchParams.get('tab') || 'guides') as GuidesTab;
  const activeTab: GuidesTab = rawTab === 'guides' || rawTab === 'assistants' ? rawTab : 'guides';

  const [team, setTeam] = useState<TeamReadDto | null>(null);
  const [guides, setGuides] = useState<GuideDto[]>([]);
  const [assistants, setAssistants] = useState<AssistantDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [accessDenied, setAccessDenied] = useState(false);
  const [searchTerm, setSearchTerm] = useState('');
  const [deleteConfirmation, setDeleteConfirmation] = useState<{
    type: 'guide' | 'assistant';
    id: string;
    name: string;
  } | null>(null);

  // Publishing state: team guides publish only into projects of this team.
  const [publishedGuides, setPublishedGuides] = useState<Map<string, PublishedGuideDto>>(new Map());
  const [publishDialogState, setPublishDialogState] = useState<{
    guide: GuideDto;
  } | null>(null);
  const [teamProjects, setTeamProjects] = useState<Array<{ id: string; title: string }>>([]);
  const [publishProjectId, setPublishProjectId] = useState('');

  const isOwner = team?.teamRole === 'Owner';

  const loadData = async () => {
    if (!teamId) return;
    setLoading(true);
    setAccessDenied(false);
    try {
      const myTeams = await api.teams.me();
      const mine = myTeams.find((t) => t.teamId === teamId);
      if (!mine || mine.teamRole !== 'Owner') {
        // Non-members and Members: the server returns 404 for the list calls
        // below; surface the denial instead of attempting them.
        setAccessDenied(true);
        setTeam(mine ?? null);
        return;
      }
      setTeam(mine);
      const [guidesData, assistantsData] = await Promise.all([
        api.teamGuides.guides.list(teamId),
        api.teamGuides.assistants.list(teamId),
      ]);
      setGuides(guidesData);
      setAssistants(assistantsData);
    } catch (error: any) {
      if (error?.status === 404 || error?.status === 403) {
        setAccessDenied(true);
      } else {
        showToast({ type: 'error', title: 'Failed to load data', message: error.message });
      }
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    loadData();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [teamId]);

  // Load publish status for each guide in this team's projects.
  useEffect(() => {
    const loadPublishedGuides = async () => {
      if (!teamId || !isOwner || guides.length === 0 || teamProjects.length === 0) return;
      try {
        const results = await Promise.all(
          guides.flatMap((guide) =>
            teamProjects.map((project) =>
              api.teamGuides.guides
                .getPublishedInProject(teamId, guide.id, project.id)
                .catch(() => null)
            )
          )
        );
        const newMap = new Map<string, PublishedGuideDto>();
        results.forEach((pubGuide) => {
          if (pubGuide) newMap.set(pubGuide.guideId, pubGuide);
        });
        setPublishedGuides(newMap);
      } catch (error) {
        console.error('Failed to load published guides:', error);
      }
    };
    loadPublishedGuides();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [teamId, isOwner, guides, teamProjects]);

  const loadTeamProjects = async () => {
    if (!teamId) return;
    try {
      const projects = await api.projects.getUserProjects();
      setTeamProjects(
        projects
          .filter((p) => p.teamId === teamId)
          .map((p) => ({ id: p.id, title: p.title }))
      );
    } catch (error) {
      console.error('Failed to load team projects:', error);
      setTeamProjects([]);
    }
  };

  const filteredGuides = useMemo(() => {
    if (!searchTerm) return guides;
    const term = searchTerm.toLowerCase();
    return guides.filter(
      (g) =>
        g.name.toLowerCase().includes(term) ||
        g.description.toLowerCase().includes(term) ||
        g.modelName?.toLowerCase().includes(term)
    );
  }, [guides, searchTerm]);

  const filteredAssistants = useMemo(() => {
    if (!searchTerm) return assistants;
    const term = searchTerm.toLowerCase();
    return assistants.filter(
      (a) =>
        a.name.toLowerCase().includes(term) ||
        a.description.toLowerCase().includes(term) ||
        a.modelName?.toLowerCase().includes(term) ||
        a.crewNames?.some((c) => c.toLowerCase().includes(term))
    );
  }, [assistants, searchTerm]);

  const handleCreateGuide = () => navigate(`/teams/${teamId}/guides/guide/new`);
  const handleCreateAssistant = () => navigate(`/teams/${teamId}/guides/assistant/new`);
  const handleEditGuide = (guideId: string) => navigate(`/teams/${teamId}/guides/guide/${guideId}`);
  const handleReportGuide = (guideId: string) => navigate(`/teams/${teamId}/guides/guide/${guideId}/usage`);
  const handleEditAssistant = (assistantId: string) =>
    navigate(`/teams/${teamId}/guides/assistant/${assistantId}`);
  const handleReportAssistant = (assistantId: string) =>
    navigate(`/teams/${teamId}/guides/assistant/${assistantId}/usage`);

  const handleDeleteGuide = (guideId: string) => {
    const guide = guides.find((g) => g.id === guideId);
    if (!guide) return;
    setDeleteConfirmation({ type: 'guide', id: guideId, name: guide.name });
  };

  const handleDeleteAssistant = (assistantId: string) => {
    const assistant = assistants.find((a) => a.id === assistantId);
    if (!assistant) return;
    setDeleteConfirmation({ type: 'assistant', id: assistantId, name: assistant.name });
  };

  const handleConfirmDelete = async () => {
    if (!deleteConfirmation || !teamId) return;
    try {
      if (deleteConfirmation.type === 'guide') {
        await api.teamGuides.guides.delete(teamId, deleteConfirmation.id);
        setGuides(guides.filter((g) => g.id !== deleteConfirmation.id));
        showToast({ type: 'success', title: 'Guide deleted successfully' });
      } else {
        await api.teamGuides.assistants.delete(teamId, deleteConfirmation.id);
        setAssistants(assistants.filter((a) => a.id !== deleteConfirmation.id));
        showToast({ type: 'success', title: 'Assistant deleted successfully' });
      }
      setDeleteConfirmation(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Delete failed', message: error.message });
    }
  };

  const handleExportGuide = async (guideId: string) => {
    if (!teamId) return;
    try {
      const blob = await api.teamGuides.guides.export(teamId, guideId);
      const guide = guides.find((g) => g.id === guideId);
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = `guide-${guide?.name || guideId}-${Date.now()}.zip`;
      a.click();
      URL.revokeObjectURL(url);
      showToast({ type: 'success', title: 'Guide exported successfully' });
    } catch (error: any) {
      showToast({ type: 'error', title: 'Failed to export guide', message: error.message });
    }
  };

  const handleExportAssistant = async (assistantId: string) => {
    if (!teamId) return;
    try {
      const blob = await api.teamGuides.assistants.export(teamId, assistantId);
      const assistant = assistants.find((a) => a.id === assistantId);
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = `assistant-${assistant?.name || assistantId}-${Date.now()}.zip`;
      a.click();
      URL.revokeObjectURL(url);
      showToast({ type: 'success', title: 'Assistant exported successfully' });
    } catch (error: any) {
      showToast({ type: 'error', title: 'Failed to export assistant', message: error.message });
    }
  };

  const handleImportGuide = async (file: File) => {
    if (!teamId) return;
    try {
      const result = await api.teamGuides.guides.import(teamId, file);
      const warnings = Array.isArray(result?.warnings) ? result.warnings : [];
      showToast({
        type: warnings.length > 0 ? 'warning' : 'success',
        title: warnings.length > 0 ? 'Guide imported with warnings' : 'Guide imported successfully',
        message: warnings.length > 0 ? warnings.join('\n') : undefined,
        duration: warnings.length > 0 ? 12000 : undefined,
      });
      const guidesData = await api.teamGuides.guides.list(teamId);
      setGuides(guidesData);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Failed to import guide', message: error.message });
    }
  };

  const handleImportAssistant = async (file: File) => {
    if (!teamId) return;
    try {
      const result = await api.teamGuides.assistants.import(teamId, file);
      const warnings = Array.isArray(result?.warnings) ? result.warnings : [];
      showToast({
        type: warnings.length > 0 ? 'warning' : 'success',
        title: warnings.length > 0 ? 'Assistant imported with warnings' : 'Assistant imported successfully',
        message: warnings.length > 0 ? warnings.join('\n') : undefined,
        duration: warnings.length > 0 ? 12000 : undefined,
      });
      const assistantsData = await api.teamGuides.assistants.list(teamId);
      setAssistants(assistantsData);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Failed to import assistant', message: error.message });
    }
  };

  // Publishing: only projects of this team are offered.
  const handlePublishGuide = async (guideId: string) => {
    const guide = guides.find((g) => g.id === guideId);
    if (!guide || !teamId) return;
    await loadTeamProjects();
    setPublishProjectId('');
    setPublishDialogState({ guide });
  };

  const handlePublishSubmit = async (config: Omit<PublishGuideDto, 'projectId'>) => {
    if (!publishDialogState || !teamId || !publishProjectId) return;
    try {
      const result = await api.teamGuides.guides.publish(teamId, publishDialogState.guide.id, {
        ...config,
        projectId: publishProjectId,
      });
      setPublishedGuides((prev) => new Map(prev).set(publishDialogState.guide.id, result));
      showToast({
        type: 'success',
        title: 'Guide Published',
        message: `${publishDialogState.guide.name} has been published successfully.`,
      });
      setPublishDialogState(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Publish Failed', message: error.message });
    }
  };

  useRegisterTour('guides.team', [
    {
      target: '[data-tour-id="guides.header.title"]',
      content: 'Team guides and assistants, private to this team.',
      placement: 'bottom',
    },
    {
      target: '[data-tour-id="guides.tabs.guides"]',
      content: 'Guides tab: manage this team’s guides.',
      placement: 'bottom',
    },
    {
      target: '[data-tour-id="guides.tabs.assistants"]',
      content: 'Assistants tab: manage this team’s assistants.',
      placement: 'bottom',
    },
  ]);

  if (accessDenied) {
    // The server guard is Owner-only (404 for Members and non-members alike),
    // so a Member and a non-member both land here: no list, no management
    // actions, and the message distinguishes the two cases.
    const isMember = team?.teamRole === 'Member';
    return (
      <div className="h-full overflow-auto bg-gray-50 p-4 md:p-8">
        <div className="max-w-7xl mx-auto">
          <h1 className="text-xl font-semibold mb-2">Team guides</h1>
          <p className="text-sm text-gray-600">
            {isMember
              ? 'You are a team Member. Team guides are managed by team Owners; you can use them through notebooks in this team\'s projects.'
              : 'You do not have access to manage this team\'s guides. Only team Owners can manage team guides.'}
          </p>
        </div>
      </div>
    );
  }

  return (
    <div className="h-full overflow-auto bg-gray-50 p-4 md:p-8">
      <div className="max-w-7xl mx-auto">
        <div className="mb-6 flex items-center justify-between gap-2">
          <div className="flex min-w-0 flex-1 items-center">
            <img src="./guide.png" alt="GuideAnts" className="w-12 h-12 mr-4 shrink-0" />
            <div className="min-w-0">
              <h1 className="text-xl font-semibold">Team Guides &amp; Assistants</h1>
              <p className="text-sm text-gray-600">
                {team ? `${team.name} — private to this team.` : 'Private to this team.'}
              </p>
            </div>
          </div>
          <HeaderActionsBar>
            <HomeButton />
            <SettingsButton />
          </HeaderActionsBar>
        </div>

        {isOwner ? (
          <GuidesHeader
            activeTab={activeTab}
            onCreateGuide={handleCreateGuide}
            onCreateAssistant={handleCreateAssistant}
            onImportGuide={handleImportGuide}
            onImportAssistant={handleImportAssistant}
          />
        ) : (
          <div className="bg-white border-b px-6 py-4">
            <p className="text-sm text-gray-600">
              You are a team Member. Team guides are managed by team Owners; you can use them
              through notebooks in this team&apos;s projects.
            </p>
          </div>
        )}

        <GuidesFilterBar searchTerm={searchTerm} onSearchChange={setSearchTerm} />

        <GuidesTabs
          activeTab={activeTab}
          onTabChange={(tab) => setSearchParams({ tab })}
          guidesCount={guides.length}
          assistantsCount={assistants.length}
          showSkillStore={false}
        />

        <div className="p-6">
          {loading ? (
            <div className="flex items-center justify-center h-40">
              <LoadingSpinner message="Loading..." />
            </div>
          ) : activeTab === 'guides' ? (
            filteredGuides.length === 0 ? (
              searchTerm ? (
                <EmptyState type="search" />
              ) : (
                <EmptyState
                  type="guides"
                  onCreateGuide={isOwner ? handleCreateGuide : undefined}
                />
              )
            ) : (
              <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
                {filteredGuides.map((guide) => (
                  <GuideCard
                    key={guide.id}
                    guide={guide}
                    canManage={isOwner}
                    publishedGuide={publishedGuides.get(guide.id)}
                    onEdit={handleEditGuide}
                    onDelete={handleDeleteGuide}
                    onPublish={isOwner ? handlePublishGuide : undefined}
                    onManagePublish={undefined}
                    onExport={isOwner ? handleExportGuide : undefined}
                    onReport={isOwner ? handleReportGuide : undefined}
                  />
                ))}
              </div>
            )
          ) : filteredAssistants.length === 0 ? (
            searchTerm ? (
              <EmptyState type="search" />
            ) : (
              <EmptyState
                type="assistants"
                onCreateAssistant={isOwner ? handleCreateAssistant : undefined}
              />
            )
          ) : (
            <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
              {filteredAssistants.map((assistant) => (
                <AssistantCard
                  key={assistant.id}
                  assistant={assistant}
                  canManage={isOwner}
                  onEdit={handleEditAssistant}
                  onDelete={handleDeleteAssistant}
                  onExport={isOwner ? handleExportAssistant : undefined}
                  onReport={isOwner ? handleReportAssistant : undefined}
                />
              ))}
            </div>
          )}
        </div>
      </div>

      <ConfirmationDialog
        isOpen={deleteConfirmation !== null}
        title={`Delete ${deleteConfirmation?.type === 'guide' ? 'Guide' : 'Assistant'}`}
        message={`Are you sure you want to delete "${deleteConfirmation?.name ?? ''}"? This action cannot be undone.`}
        confirmText="Delete"
        onConfirm={handleConfirmDelete}
        onClose={() => setDeleteConfirmation(null)}
      />

      {publishDialogState && teamId && (
        <div>
          <label className="block text-sm font-medium text-gray-700 mb-1" htmlFor="team-publish-project">
            Publish into project (this team only)
          </label>
          <select
            id="team-publish-project"
            aria-label="Publish into project (this team only)"
            value={publishProjectId}
            onChange={(e) => setPublishProjectId(e.target.value)}
            className="block w-full rounded-md border border-gray-300 px-3 py-2 text-sm mb-4"
          >
            <option value="">Select a project…</option>
            {teamProjects.map((project) => (
              <option key={project.id} value={project.id}>
                {project.title}
              </option>
            ))}
          </select>
          <PublishGuideDialog
            teamId={teamId}
            guideName={publishDialogState.guide.name}
            guideId={publishDialogState.guide.id}
            onPublish={handlePublishSubmit}
            onCancel={() => setPublishDialogState(null)}
          />
        </div>
      )}
    </div>
  );
}
