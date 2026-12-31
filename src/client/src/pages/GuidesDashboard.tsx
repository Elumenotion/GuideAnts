import { useState, useEffect, useMemo } from 'react';
import { useParams, useNavigate, useSearchParams } from 'react-router';
import { useProject, ProjectProvider } from '../contexts/ProjectContext';
import { api } from '../services/api';
import type { GuideDto, AssistantDto, PublishedGuideDto, PublishGuideDto, UpdatePublishedGuideDto } from '../types/guides';
import type { TeamReadDto } from '../types/team';
import type { ProjectDetailsDto } from '../types/project';
import { useToast } from '../components/common/Toast';
import { useLoadErrorToast } from '../features/notifications/errorToasts';
import { ProjectLayout } from '../components/layouts/ProjectLayout';
import { SidebarContainer } from '../components/layouts/SidebarContainer';
import { ProjectSidebar } from '../components/project/sidebar/ProjectSidebar';
import { SectionType } from '../types/project';
import LoadingSpinner from '../components/LoadingSpinner';
import ErrorScreen from '../components/ErrorScreen';
import { GuidesHeader } from '../components/guides/GuidesHeader';
import { GuidesFilterBar } from '../components/guides/GuidesFilterBar';
import { GuidesTabs, type GuidesTab } from '../components/guides/GuidesTabs';
import { SkillStoreTab } from '../components/guides/skillStore/SkillStoreTab';
import { ProjectApiEndpointsTab } from '../components/guides/apiEndpoints/ProjectApiEndpointsTab';
import { GuideCard } from '../components/guides/GuideCard';
import { AssistantCard } from '../components/guides/AssistantCard';
import { EmptyState } from '../components/guides/EmptyState';
import { ConfirmationDialog } from '../components/common/ConfirmationDialog';
import { PublishGuideDialog } from '../components/guides/PublishGuideDialog';
import { useProjectFilesPolling } from '../hooks/useProjectFilesPolling';
import { useProjectNotebooksPolling } from '../hooks/useProjectNotebooksPolling';
import { useFolderOperations } from '../hooks/useFolderOperations';
import { CreateFolderDto } from '../types/project';
import { useRegisterTour } from '../tour/useRegisterTour';


/** Shared "The Guide Guide" starter used by both the project and team surfaces. */
async function startGuideGuideFromProject(
  projectId: string,
  showToast: (t: { type: 'error' | 'success'; title: string; message?: string }) => void,
  refreshSidebarNotebooks?: () => void,
  navigate?: (path: string, options?: { state?: { conversationId: string } }) => void,
) {
  try {
    // Find the template named "The Guide Guide"
    const templates = await api.projects.notebookTemplates.getAll(projectId);
    const guideGuide = templates.find(t => (t.templateName || '').trim() === 'The Guide Guide');
    if (!guideGuide) {
      showToast({ type: 'error', title: 'Template not found', message: 'The Guide Guide template is unavailable.' });
      return;
    }

    // Create a notebook using that template
    const notebook = await api.projects.createNotebook(projectId, {
      title: 'The Guide Guide',
      guideId: guideGuide.id,
    });

    // Create an initial conversation and navigate to it
    const convo = await api.projects.notebooks.conversations.create(projectId, notebook.id, 'New Conversation');
    refreshSidebarNotebooks?.();
    navigate?.(`/projects/${projectId}/notebooks/${notebook.id}`, { state: { conversationId: convo.id } });
  } catch (error: any) {
    showToast({ type: 'error', title: 'Failed to start The Guide Guide', message: error?.message || 'Please try again.' });
  }
}

export default function GuidesDashboard() {
  const { teamId } = useParams<{ teamId: string }>();
  // R1/R7: one guide surface, two contexts. The team route renders the SAME page
  // component (this file) with team data; the project route keeps HEAD behavior.
  // The project-dependent hooks live in ProjectGuidesSurface; the team branch
  // reuses every visual piece below (header, tabs, filter bar, cards, layout).
  return teamId ? <TeamGuidesSurfaceInner teamId={teamId} /> : <ProjectGuidesSurface />;
}

function ProjectGuidesSurface() {
  const { projectId } = useParams<{ projectId: string }>();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const {
    project,
    error: projectError,
    isLoading: projectLoading,
    selectedItem,
    expandedSections,
    setSelectedItem,
    toggleSection,
    renameFile
  } = useProject();
  const { showToast } = useToast();
  const showLoadError = useLoadErrorToast();

  const activeTab = (searchParams.get('tab') || 'guides') as GuidesTab;
  const [guides, setGuides] = useState<GuideDto[]>([]);
  const [assistants, setAssistants] = useState<AssistantDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [searchTerm, setSearchTerm] = useState('');
  const [deleteConfirmation, setDeleteConfirmation] = useState<{
    type: 'guide' | 'assistant';
    id: string;
    name: string;
  } | null>(null);

  // Publishing state
  const [publishedGuides, setPublishedGuides] = useState<Map<string, PublishedGuideDto>>(new Map());
  const [publishDialogState, setPublishDialogState] = useState<{
    guide: GuideDto;
    publishedGuide?: PublishedGuideDto;
  } | null>(null);

  // Add sidebar polling hooks for folder tree and notebooks
  const {
    folderTree: sidebarFolderTree,
    refresh: refreshSidebarFiles
  } = useProjectFilesPolling({
    projectId: projectId || '',
    enabled: !!(projectId && project),
    pollInterval: 60000
  });

  const {
    notebooks: sidebarNotebooks,
    refresh: refreshSidebarNotebooks
  } = useProjectNotebooksPolling({
    projectId: projectId || '',
    enabled: !!(projectId && project),
    pollInterval: 60000
  });

  // Folder operations hook
  const {
    createFolder,
    updateFolder,
    deleteFolder,
    moveFile,
    uploadFiles: uploadFilesToFolder,
  } = useFolderOperations(projectId || '');

  const teamId = project?.teamId ?? null;

  useEffect(() => {
    if (!projectId) return;
    const loadData = async () => {
      setLoading(true);
      try {
        // FR-11: project guide surface shows global guides plus the guides
        // of the project's team, tagged with ownerTeamId.
        const [guidesData, assistantsData] = await Promise.all([
          api.guides.projectGuides.list(projectId, teamId),
          api.guides.projectGuides.listAssistants(projectId, teamId),
        ]);
        setGuides(guidesData);
        setAssistants(assistantsData);
      } catch (error: any) {
        showToast({ type: 'error', title: 'Failed to load data', message: error.message });
      } finally {
        setLoading(false);
      }
    };

    loadData();
  }, [projectId, teamId]);

  // Load published guides for current project
  useEffect(() => {
    const loadPublishedGuides = async () => {
      if (!projectId || guides.length === 0) return;

      try {
        const results = await Promise.all(
          guides.map(guide =>
            (guide.ownerTeamId
              ? api.teamGuides.guides.getPublishedInProject(guide.ownerTeamId, guide.id, projectId)
              : api.guides.guides.getPublishedInProject(guide.id, projectId))
              .catch(err => {
                console.error('Failed to get publish status for guide', guide.id, err);
                showLoadError('GuidesDashboard:publishStatus', "Couldn't load publish status", err);
                return null;
              })
          )
        );

        const newMap = new Map<string, PublishedGuideDto>();
        results.forEach((pubGuide, index) => {
          if (pubGuide) {
            newMap.set(guides[index].id, pubGuide);
          }
        });

        setPublishedGuides(newMap);
      } catch (error: any) {
        console.error('Failed to load published guides:', error);
        showLoadError('GuidesDashboard:publishedGuides', "Couldn't load published guides", error);
      }
    };

    loadPublishedGuides();
  }, [projectId, guides, showLoadError]);

  // Filter guides and assistants based on search term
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
        a.crewNames.some((c) => c.toLowerCase().includes(term))
    );
  }, [assistants, searchTerm]);

  const handleCreateGuide = () => {
    navigate(`/projects/${projectId}/guides/guide/new`);
  };

  const handleCreateAssistant = () => {
    navigate(`/projects/${projectId}/guides/assistant/new`);
  };

  const handleStartGuideGuide = async () => {
    if (!projectId) return;
    await startGuideGuideFromProject(projectId, showToast, refreshSidebarNotebooks, navigate);
  };

  const ownerTeamIdOf = (id: string, list: Array<{ id: string; ownerTeamId?: string | null }>) =>
    list.find((item) => item.id === id)?.ownerTeamId ?? null;

  const handleEditGuide = (guideId: string) => {
    const ownerTeamId = ownerTeamIdOf(guideId, guides);
    navigate(ownerTeamId
      ? `/teams/${ownerTeamId}/guides/guide/${guideId}`
      : `/projects/${projectId}/guides/guide/${guideId}`);
  };

  const handleReportGuide = (guideId: string) => {
    const ownerTeamId = ownerTeamIdOf(guideId, guides);
    navigate(ownerTeamId
      ? `/teams/${ownerTeamId}/guides/guide/${guideId}/usage`
      : `/projects/${projectId}/guides/guide/${guideId}/usage`);
  };

  const handleEditAssistant = (assistantId: string) => {
    const ownerTeamId = ownerTeamIdOf(assistantId, assistants);
    navigate(ownerTeamId
      ? `/teams/${ownerTeamId}/guides/assistant/${assistantId}`
      : `/projects/${projectId}/guides/assistant/${assistantId}`);
  };

  const handleReportAssistant = (assistantId: string) => {
    const ownerTeamId = ownerTeamIdOf(assistantId, assistants);
    navigate(ownerTeamId
      ? `/teams/${ownerTeamId}/guides/assistant/${assistantId}/usage`
      : `/projects/${projectId}/guides/assistant/${assistantId}/usage`);
  };

  const handleDeleteGuide = async (guideId: string) => {
    const guide = guides.find((g) => g.id === guideId);
    if (!guide) return;
    
    setDeleteConfirmation({
      type: 'guide',
      id: guideId,
      name: guide.name,
    });
  };

  const handleConfirmDelete = async () => {
    if (!deleteConfirmation) return;

    try {
      if (deleteConfirmation.type === 'guide') {
        const guide = guides.find((g) => g.id === deleteConfirmation.id);
        if (guide?.ownerTeamId) {
          await api.teamGuides.guides.delete(guide.ownerTeamId, deleteConfirmation.id);
        } else {
          await api.guides.guides.delete(deleteConfirmation.id);
        }
        setGuides(guides.filter((g) => g.id !== deleteConfirmation.id));
        showToast({ type: 'success', title: 'Guide deleted successfully' });
      } else {
        const assistant = assistants.find((a) => a.id === deleteConfirmation.id);
        if (assistant?.ownerTeamId) {
          await api.teamGuides.assistants.delete(assistant.ownerTeamId, deleteConfirmation.id);
        } else {
          await api.guides.assistants.delete(deleteConfirmation.id);
        }
        setAssistants(assistants.filter((a) => a.id !== deleteConfirmation.id));
        showToast({ type: 'success', title: 'Assistant deleted successfully' });
      }
    } catch (error: any) {
      showToast({ 
        type: 'error', 
        title: `Failed to delete ${deleteConfirmation.type}`, 
        message: error.message 
      });
    } finally {
      setDeleteConfirmation(null);
    }
  };

  const handleDeleteAssistant = async (assistantId: string) => {
    const assistant = assistants.find((a) => a.id === assistantId);
    if (!assistant) return;
    
    setDeleteConfirmation({
      type: 'assistant',
      id: assistantId,
      name: assistant.name,
    });
  };

  // Tour: Guides Dashboard
  useRegisterTour('guides.dashboard', [
    {
      target: '[data-tour-id="guides.header.title"]',
      content: 'Manage your Guides and Assistants here.',
      placement: 'bottom'
    },
    {
      target: '[data-tour-id="guides.header.createGuide"]',
      content: 'Create a new Guide. Start here for primary workflows.',
      placement: 'left'
    },
    {
      target: '[data-tour-id="guides.header.importGuide"]',
      content: 'Import a Guide from a .zip export.',
      placement: 'left'
    },
    {
      target: '[data-tour-id="guides.tabs.container"]',
      content: 'Switch between Guides and Assistants.',
      placement: 'bottom'
    },
    {
      target: '[data-tour-id="guides.filter.search"]',
      content: 'Search by name, description, or model.',
      placement: 'bottom'
    },
    {
      target: '[data-tour-id="guides.card.guide"]',
      content: 'Each card shows model, tools, crew, and actions.',
      placement: 'top'
    }
  ]);

  // Handle publish
  const handlePublishGuide = (guideId: string) => {
    const guide = guides.find(g => g.id === guideId);
    if (guide) {
      setPublishDialogState({ guide });
    }
  };

  // Handle manage publish
  const handleManagePublish = (guideId: string, publishedGuide: PublishedGuideDto) => {
    const guide = guides.find(g => g.id === guideId);
    if (guide) {
      setPublishDialogState({ guide, publishedGuide });
    }
  };

  // Submit publish
  const handlePublishSubmit = async (config: Omit<PublishGuideDto, 'projectId'>) => {
    if (!publishDialogState || !projectId) return;

    try {
      const publishDto: PublishGuideDto = {
        ...config,
        projectId,
      };

      const result = publishDialogState.guide.ownerTeamId
        ? await api.teamGuides.guides.publish(publishDialogState.guide.ownerTeamId, publishDialogState.guide.id, publishDto)
        : await api.guides.guides.publish(publishDialogState.guide.id, publishDto);

      // Update published guides map
      setPublishedGuides(prev => new Map(prev).set(publishDialogState.guide.id, result));
      
      showToast({
        type: 'success',
        title: 'Guide Published',
        message: `${publishDialogState.guide.name} has been published successfully.`
      });

      setPublishDialogState({
        guide: publishDialogState.guide,
        publishedGuide: result,
      });
    } catch (error: any) {
      showToast({
        type: 'error',
        title: 'Publish Failed',
        message: error.message
      });
    }
  };

  const handlePublishedGuideUpdated = (updated: PublishedGuideDto) => {
    if (!publishDialogState) return;
    setPublishedGuides(prev => new Map(prev).set(publishDialogState.guide.id, updated));
    setPublishDialogState({
      guide: publishDialogState.guide,
      publishedGuide: updated,
    });
  };

  const handleUpdatePublish = async (config: UpdatePublishedGuideDto) => {
    if (!publishDialogState?.publishedGuide) return;

    try {
      const result = await api.guides.guides.updatePublished(
        publishDialogState.guide.id,
        publishDialogState.publishedGuide.id,
        config
      );

      setPublishedGuides(prev => new Map(prev).set(publishDialogState.guide.id, result));
      
      showToast({
        type: 'success',
        title: 'Updated',
        message: 'Publishing configuration updated.'
      });

      setPublishDialogState(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Update Failed', message: error.message });
    }
  };

  // Deactivate published guide
  const handleDeactivatePublish = async () => {
    if (!publishDialogState?.publishedGuide) return;

    try {
      await api.guides.guides.deactivatePublished(
        publishDialogState.guide.id,
        publishDialogState.publishedGuide.id
      );

      // Update state to mark as inactive
      const updatedPublishedGuide = { ...publishDialogState.publishedGuide, active: false };
      setPublishedGuides(prev => new Map(prev).set(publishDialogState.guide.id, updatedPublishedGuide));

      showToast({
        type: 'success',
        title: 'Deactivated',
        message: 'Published guide has been deactivated.'
      });

      setPublishDialogState(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Deactivation Failed', message: error.message });
    }
  };

  // Reactivate published guide
  const handleReactivatePublish = async () => {
    if (!publishDialogState?.publishedGuide) return;

    try {
      const result = await api.guides.guides.reactivatePublished(
        publishDialogState.guide.id,
        publishDialogState.publishedGuide.id
      );

      setPublishedGuides(prev => new Map(prev).set(publishDialogState.guide.id, result));

      showToast({
        type: 'success',
        title: 'Reactivated',
        message: 'Published guide has been reactivated and is now accessible to external users.'
      });

      setPublishDialogState(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Reactivation Failed', message: error.message });
    }
  };

  const handleExportGuide = async (guideId: string) => {
    try {
      const guide = guides.find((g) => g.id === guideId);
      const blob = guide?.ownerTeamId
        ? await api.teamGuides.guides.export(guide.ownerTeamId, guideId)
        : await api.guides.guides.export(guideId);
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

  const handleImportGuide = async (file: File) => {
    try {
      const result = await api.guides.guides.import(file);
      const warnings = Array.isArray(result?.warnings) ? result.warnings : [];
      showToast({
        type: warnings.length > 0 ? 'warning' : 'success',
        title: warnings.length > 0 ? 'Guide imported with warnings' : 'Guide imported successfully',
        message: warnings.length > 0 ? warnings.join('\n') : undefined,
        duration: warnings.length > 0 ? 12000 : undefined
      });
      const guidesData = await api.guides.projectGuides.list(projectId!, teamId);
      setGuides(guidesData);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Failed to import guide', message: error.message });
    }
  };

  const handleImportAssistant = async (file: File) => {
    try {
      const result = await api.guides.assistants.import(file);
      const warnings = Array.isArray(result?.warnings) ? result.warnings : [];
      showToast({
        type: warnings.length > 0 ? 'warning' : 'success',
        title: warnings.length > 0 ? 'Assistant imported with warnings' : 'Assistant imported successfully',
        message: warnings.length > 0 ? warnings.join('\n') : undefined,
        duration: warnings.length > 0 ? 12000 : undefined
      });
      const assistantsData = await api.guides.projectGuides.listAssistants(projectId!, teamId);
      setAssistants(assistantsData);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Failed to import assistant', message: error.message });
    }
  };

  const handleExportAssistant = async (assistantId: string) => {
    try {
      const assistant = assistants.find((a) => a.id === assistantId);
      const blob = assistant?.ownerTeamId
        ? await api.teamGuides.assistants.export(assistant.ownerTeamId, assistantId)
        : await api.guides.assistants.export(assistantId);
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

  const handleItemSelect = (type: SectionType, id: string) => {
    if (type === 'notebooks') {
      navigate(`/projects/${projectId}/notebooks/${id}`);
      return;
    }
    
    setSelectedItem({ type, id });
    navigate(`/projects/${projectId}`);
  };

  // Folder/File operation handlers
  const handleCreateFolder = async (parentFolderId: string | undefined, folderData: CreateFolderDto) => {
    try {
      const folderDataWithParent = {
        ...folderData,
        parentFolderId
      };
      await createFolder(folderDataWithParent);
      refreshSidebarFiles();
    } catch (error) {
      console.error('Failed to create folder:', error);
      showToast({
        type: 'error',
        title: 'Failed to create folder',
        message: 'Please try again.'
      });
    }
  };

  const handleRenameFolder = async (folderId: string, newName: string) => {
    try {
      await updateFolder(folderId, { name: newName });
      refreshSidebarFiles();
    } catch (error) {
      console.error('Failed to rename folder:', error);
      showToast({
        type: 'error',
        title: 'Failed to rename folder',
        message: 'Please try again.'
      });
    }
  };

  const handleDeleteFolder = async (folderId: string) => {
    try {
      await deleteFolder(folderId);
      refreshSidebarFiles();
    } catch (error) {
      console.error('Failed to delete folder:', error);
      showToast({
        type: 'error',
        title: 'Failed to delete folder',
        message: 'Please try again.'
      });
    }
  };

  const handleMoveFile = async (fileId: string, destinationFolderId: string | undefined) => {
    try {
      await moveFile(fileId, { destinationFolderId });
      refreshSidebarFiles();
    } catch (error) {
      console.error('Failed to move file:', error);
      showToast({
        type: 'error',
        title: 'Failed to move file',
        message: 'Please try again.'
      });
    }
  };

  const handleUploadFilesToFolder = async (files: File[], folderId?: string) => {
    try {
      await uploadFilesToFolder(files, folderId);
      refreshSidebarFiles();
    } catch (error) {
      console.error('Failed to upload files:', error);
      showToast({
        type: 'error',
        title: 'Failed to upload files',
        message: 'Please try again.'
      });
    }
  };

  const handleDeleteFile = async (fileId: string) => {
    try {
      await api.projects.deleteContentFile(projectId || '', fileId);
      refreshSidebarFiles();
    } catch (error) {
      console.error('Failed to delete file:', error);
      showToast({
        type: 'error',
        title: 'Failed to delete file',
        message: 'Please try again.'
      });
    }
  };

  const handleRenameFile = async (fileId: string, newName: string) => {
    if (!project) return;
    try {
      await renameFile(fileId, newName);
      refreshSidebarFiles();
    } catch (error) {
      console.error('Failed to rename file:', error);
      showToast({
        type: 'error',
        title: 'Failed to rename file',
        message: 'Please try again.'
      });
    }
  };

  const handleDeleteLink = async (linkId: string) => {
    try {
      await api.projects.deleteLink(projectId || '', linkId);
    } catch (error) {
      console.error('Failed to delete link:', error);
      showToast({
        type: 'error',
        title: 'Failed to delete link',
        message: 'Please try again.'
      });
    }
  };

  // Notebook operation handlers
  const handleCreateNotebook = async (title: string, guideId?: string, description?: string) => {
    if (!projectId) return;
    try {
      const notebook = await api.projects.createNotebook(projectId, { title, description, guideId });
      refreshSidebarNotebooks();
      navigate(`/projects/${projectId}/notebooks/${notebook.id}`);
    } catch (error) {
      console.error('Failed to create notebook:', error);
      showToast({
        type: 'error',
        title: 'Failed to create notebook',
        message: 'Please try again.'
      });
    }
  };

  const handleDeleteNotebook = async (notebookId: string) => {
    if (!projectId) return;
    try {
      await api.projects.deleteNotebook(projectId, notebookId);
      refreshSidebarNotebooks();
    } catch (error) {
      console.error('Failed to delete notebook:', error);
      showToast({
        type: 'error',
        title: 'Failed to delete notebook',
        message: 'Please try again.'
      });
    }
  };

  const handleCopyNotebook = async (sourceNotebookId: string) => {
    if (!projectId || !project) return;
    const source = project.notebooks.find(n => n.id === sourceNotebookId);
    const title = source ? `Copy of ${source.title}` : 'Copied Notebook';
    try {
      await api.projects.copyNotebook(projectId, {
        title,
        sourceNotebookId,
      });
      refreshSidebarNotebooks();
    } catch (error) {
      console.error('Failed to copy notebook:', error);
      showToast({
        type: 'error',
        title: 'Failed to copy notebook',
        message: 'Please try again.'
      });
    }
  };

  const handleRenameNotebook = async (notebookId: string, newTitle: string) => {
    if (!projectId) return;
    try {
      await api.projects.updateNotebook(projectId, notebookId, { title: newTitle });
      refreshSidebarNotebooks();
    } catch (error) {
      console.error('Failed to rename notebook:', error);
      showToast({
        type: 'error',
        title: 'Failed to rename notebook',
        message: 'Please try again.'
      });
    }
  };

  const handleCreateNotebookFromFile = async (
    fileId: string, 
    title: string, 
    guideId?: string,
    description?: string
  ) => {
    if (!projectId) return;
    
    try {
      const notebook = await api.projects.createNotebook(projectId, { 
        title, 
        description, 
        guideId 
      });
      
      await api.projects.notebooks.copyFileFromProject(projectId, notebook.id, fileId);
      refreshSidebarNotebooks();
      navigate(`/projects/${projectId}/notebooks/${notebook.id}`);
    } catch (error) {
      console.error('Failed to create notebook from file:', error);
      showToast({
        type: 'error',
        title: 'Failed to create notebook from file',
        message: 'Please try again.'
      });
    }
  };

  const handleSetHomePage = async (fileId: string | null) => {
    if (!projectId) return;
    try {
      if (fileId) {
        await api.projects.setHomePage(projectId, fileId);
      } else {
        await api.projects.clearHomePage(projectId);
      }
    } catch (error) {
      console.error('Failed to set project home page:', error);
      showToast({
        type: 'error',
        title: 'Failed to set project home page',
        message: 'Please try again.'
      });
    }
  };

  if (projectLoading) {
    return <LoadingSpinner message="Loading project..." />;
  }

  if (projectError || !project) {
    return (
      <ErrorScreen
        error={projectError || 'Project not found'}
        title="Failed to Load Project"
        onRetry={() => window.location.reload()}
        onBack={() => navigate(project ? `/projects/${project.id}` : '/')}
      />
    );
  }

  const content = (
    <div className="h-full flex flex-col -m-4" data-tour-id="guides.page.container">
      <GuidesHeader
        activeTab={activeTab}
        onCreateGuide={handleCreateGuide}
        onCreateAssistant={handleCreateAssistant}
        onImportGuide={handleImportGuide}
        onImportAssistant={handleImportAssistant}
      />

      {activeTab !== 'skillstore' && activeTab !== 'apiendpoints' && (
        <GuidesFilterBar
          searchTerm={searchTerm}
          onSearchChange={setSearchTerm}
        />
      )}

      <GuidesTabs
        activeTab={activeTab}
        onTabChange={(tab) => setSearchParams((prev) => { const next = new URLSearchParams(prev); next.set('tab', tab); return next; })}
        guidesCount={guides.length}
        assistantsCount={assistants.length}
        showApiEndpoints
      />

      <div className="flex-1 overflow-auto p-6 bg-gray-50" data-tour-id="guides.list.container">
        {loading ? (
          <div className="flex items-center justify-center h-full">
            <LoadingSpinner message="Loading..." />
          </div>
        ) : activeTab === 'skillstore' ? (
          <SkillStoreTab />
        ) : activeTab === 'apiendpoints' ? (
          <ProjectApiEndpointsTab projectId={projectId!} />
        ) : activeTab === 'guides' ? (
          filteredGuides.length === 0 ? (
            searchTerm ? (
              <EmptyState type="search" />
            ) : (
              <EmptyState type="guides" onCreateGuide={handleCreateGuide} onStartGuideGuide={handleStartGuideGuide} />
            )
          ) : (
            <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4" data-tour-id="guides.list.guides">
              {filteredGuides.map((guide) => (
                <GuideCard
                  key={guide.id}
                  guide={guide}
                  publishedGuide={publishedGuides.get(guide.id)}
                  onEdit={handleEditGuide}
                  onDelete={handleDeleteGuide}
                  onPublish={handlePublishGuide}
                  onManagePublish={handleManagePublish}
                  onExport={handleExportGuide}
                  onReport={handleReportGuide}
                />
              ))}
            </div>
          )
        ) : (
          filteredAssistants.length === 0 ? (
            searchTerm ? (
              <EmptyState type="search" />
            ) : (
              <EmptyState type="assistants" onCreateAssistant={handleCreateAssistant} />
            )
          ) : (
            <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4" data-tour-id="guides.list.assistants">
              {filteredAssistants.map((assistant) => (
                <AssistantCard
                  key={assistant.id}
                  assistant={assistant}
                  onEdit={handleEditAssistant}
                  onDelete={handleDeleteAssistant}
                  onExport={handleExportAssistant}
                  onReport={handleReportAssistant}
                />
              ))}
            </div>
          )
        )}
      </div>
    </div>
  );

  const sidebar = (
    <SidebarContainer>
      <ProjectSidebar
        project={project}
        expandedSections={expandedSections}
        selectedItem={selectedItem}
        onSectionToggle={toggleSection}
        onItemSelect={handleItemSelect}
        disabled={false}
        // Folder tree and notebooks from polling
        folderTree={sidebarFolderTree}
        notebooks={sidebarNotebooks}
        // Folder/file operations
        onCreateFolder={handleCreateFolder}
        onRenameFolder={handleRenameFolder}
        onDeleteFolder={handleDeleteFolder}
        onMoveFile={handleMoveFile}
        onUploadFilesToFolder={handleUploadFilesToFolder}
        onDeleteFile={handleDeleteFile}
        onRenameFile={handleRenameFile}
        onDeleteLink={handleDeleteLink}
        onDeleteNotebook={handleDeleteNotebook}
        onCopyNotebook={handleCopyNotebook}
        onRenameNotebook={handleRenameNotebook}
        onCreateNotebook={handleCreateNotebook}
        onCreateNotebookFromFile={handleCreateNotebookFromFile}
        homePageContentFileId={project.homePageContentFileId}
        onSetHomePage={handleSetHomePage}
      />
    </SidebarContainer>
  );

  return (
    <>
      <ProjectLayout
        project={project}
        sidebar={sidebar}
        content={content}
        onBack={() => navigate(`/projects/${project.id}`)}
        canEdit={false}
        title="Guides & Assistants"
        subtitle="Manage guides and assistants"
        tourScreenId="guides.dashboard"
      />
      
      {/* Delete Confirmation Dialog */}
      <ConfirmationDialog
        isOpen={!!deleteConfirmation}
        onClose={() => setDeleteConfirmation(null)}
        onConfirm={handleConfirmDelete}
        title={`Delete ${deleteConfirmation?.type === 'guide' ? 'Guide' : 'Assistant'}`}
        message={`Are you sure you want to delete "${deleteConfirmation?.name}"? This action cannot be undone.`}
        confirmText="Delete"
        cancelText="Cancel"
        confirmButtonClass="bg-red-600 hover:bg-red-700 text-white"
      />

      {/* Publish/Edit Dialog */}
      {publishDialogState && (
        <PublishGuideDialog
          guideName={publishDialogState.guide.name}
          guideId={publishDialogState.guide.id}
          publishedGuide={publishDialogState.publishedGuide || null}
          onPublish={publishDialogState.publishedGuide ? undefined : handlePublishSubmit}
          onUpdate={publishDialogState.publishedGuide ? handleUpdatePublish : undefined}
          onDeactivate={publishDialogState.publishedGuide ? handleDeactivatePublish : undefined}
          onReactivate={publishDialogState.publishedGuide ? handleReactivatePublish : undefined}
          onCancel={() => setPublishDialogState(null)}
          onPublishedGuideUpdated={handlePublishedGuideUpdated}
        />
      )}
    </>
  );
}


function TeamGuidesSurfaceInner({ teamId }: { teamId: string }) {
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const { showToast } = useToast();
  const showLoadError = useLoadErrorToast();
  const [team, setTeam] = useState<TeamReadDto | null>(null);
  // The CURRENT PROJECT is the one this surface was reached through: every
  // project-dependent action (sidebar carrier, publish target, environment
  // scope, usage scope, skill-store context) uses it, never an arbitrary
  // team project. The ?projectId= comes from the project sidebar/header;
  // it is validated against the team's projects below; a direct entry with no
  // query resolves to the team's first project ONLY when the team has exactly
  // one project (never a silent guess among several).
  const urlProjectId = searchParams.get('projectId') ?? null;
  const [currentProject, setCurrentProject] = useState<{ id: string; title: string } | null>(null);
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
  // The caller's projects in this team - validates the ?projectId= and backs
  // the sidebar back-navigation so Team Guides is NOT a one-way trip.
  const [teamProjects, setTeamProjects] = useState<Array<{ id: string; title: string }>>([]);

  const activeTab = (searchParams.get('tab') || 'guides') as GuidesTab;

  const loadData = async () => {
    setLoading(true);
    setAccessDenied(false);
    try {
      const myTeams = await api.teams.me();
      const mine = myTeams.find((t) => t.teamId === teamId);
      if (!mine || mine.teamRole !== 'Owner') {
        setAccessDenied(true);
        setTeam(mine ?? null);
        return;
      }
      setTeam(mine);
      // R2: merged lists - global UNION team, tagged with ownerTeamId.
      const [guidesData, assistantsData] = await Promise.all([
        api.teamGuides.guides.listMerged(teamId),
        api.teamGuides.assistants.listMerged(teamId),
      ]);
      setGuides(guidesData);
      setAssistants(assistantsData);
      // Back-navigation: load this team's projects so the sidebar offers the
      // same return path as the project builder page. THE CURRENT PROJECT is
      // the ?projectId= this surface was entered with (validated against the
      // team's projects); a direct entry with no query falls back to the
      // team's first project.
      try {
        const allProjects = await api.projects.getUserProjects();
        const mine = allProjects
          .filter((p) => p.teamId === teamId)
          .map((p) => ({ id: p.id, title: p.title }));
        setTeamProjects(mine);
        // User ruling: the builder always has a project, and silently falling back
        // to the team's FIRST project is defective - it strands the user on a
        // project they never chose. Resolve ONLY from the query param; when the
        // team has exactly one project there is no ambiguity to resolve.
        const fromQuery = urlProjectId ? mine.find((p) => p.id === urlProjectId) : undefined;
        const resolved = fromQuery ?? (mine.length === 1 ? mine[0] : null);
        setCurrentProject(resolved);
        // Keep the URL canonical so refresh/back share one project context.
        if (resolved && resolved.id !== urlProjectId) {
          setSearchParams(
            (prev) => {
              const next = new URLSearchParams(prev);
              next.set('projectId', resolved.id);
              return next;
            },
            { replace: true },
          );
        }
      } catch {
        setTeamProjects([]);
        setCurrentProject(null);
      }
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

  // Publish state for the team surface: per-guide publish status in the
  // CURRENT project (the project this surface was reached through). Same
  // shape as the project surface loader.
  const [publishedGuides, setPublishedGuides] = useState<Map<string, PublishedGuideDto>>(new Map());
  const [publishDialogState, setPublishDialogState] = useState<{
    guide: GuideDto;
    publishedGuide?: PublishedGuideDto;
  } | null>(null);
  // Global guides published from the team surface use the global endpoints.
  const [globalPublishDialogState, setGlobalPublishDialogState] = useState<{
    guide: GuideDto;
    publishedGuide?: PublishedGuideDto;
  } | null>(null);

  useEffect(() => {
    const currentProjectId = currentProject?.id;
    if (!currentProjectId || guides.length === 0) return;

    let cancelled = false;
    const loadPublishedGuides = async () => {
      // Per-guide probe: one failure (e.g. a 404 on a deleted notebook link)
      // must not blank out every other guide's badge.
      const results = await Promise.all(
        guides.map(guide =>
          (guide.ownerTeamId
            ? api.teamGuides.guides.getPublishedInProject(guide.ownerTeamId, guide.id, currentProjectId)
            : api.guides.guides.getPublishedInProject(guide.id, currentProjectId))
            .catch(err => {
              console.error('Failed to get publish status for guide', guide.id, err);
              showLoadError('GuidesDashboard:teamPublishStatus', "Couldn't load publish status", err);
              return null;
            })
        )
      );
      if (cancelled) return;
      const newMap = new Map<string, PublishedGuideDto>();
      results.forEach((pubGuide, index) => {
        if (pubGuide) {
          newMap.set(guides[index].id, pubGuide);
        }
      });
      setPublishedGuides(newMap);
    };

    loadPublishedGuides();
    return () => { cancelled = true; };
  }, [teamId, guides, currentProject, showLoadError]);

  const handlePublishGuide = (guideId: string) => {
    const guide = guides.find(g => g.id === guideId);
    if (!guide) return;
    // The team publish endpoint (TeamGuidesPublishingEndpoints) only owns
    // team guides; a GLOBAL guide published from here goes through the global
    // publishing endpoint instead - same shape as the project surface.
    if (!guide.ownerTeamId) {
      setGlobalPublishDialogState({ guide });
      return;
    }
    setPublishDialogState({ guide });
  };

  const handleManagePublish = (guideId: string, publishedGuide: PublishedGuideDto) => {
    const guide = guides.find(g => g.id === guideId);
    if (!guide) return;
    if (!guide.ownerTeamId) {
      setGlobalPublishDialogState({ guide, publishedGuide });
      return;
    }
    setPublishDialogState({ guide, publishedGuide });
  };

  const handlePublishSubmit = async (config: Omit<PublishGuideDto, 'projectId'>) => {
    const currentProjectId = currentProject?.id;
    if (!publishDialogState || !currentProjectId) return;

    try {
      // Team-owned guides publish through the team endpoint (same-team
      // projects only, enforced server-side).
      const result = await api.teamGuides.guides.publish(
        publishDialogState.guide.ownerTeamId ?? teamId,
        publishDialogState.guide.id,
        { ...config, projectId: currentProjectId },
      );
      setPublishedGuides(prev => new Map(prev).set(publishDialogState.guide.id, result));
      showToast({
        type: 'success',
        title: 'Guide Published',
        message: `${publishDialogState.guide.name} has been published successfully.`,
      });
      setPublishDialogState({ guide: publishDialogState.guide, publishedGuide: result });
    } catch (error: any) {
      showToast({ type: 'error', title: 'Publish Failed', message: error.message });
    }
  };

  const handlePublishedGuideUpdated = (updated: PublishedGuideDto) => {
    if (!publishDialogState) return;
    setPublishedGuides(prev => new Map(prev).set(publishDialogState.guide.id, updated));
    setPublishDialogState({ guide: publishDialogState.guide, publishedGuide: updated });
  };

  const handleGlobalPublishSubmit = async (config: Omit<PublishGuideDto, 'projectId'>) => {
    const currentProjectId = currentProject?.id;
    if (!globalPublishDialogState || !currentProjectId) return;
    try {
      const result = await api.guides.guides.publish(
        globalPublishDialogState.guide.id,
        { ...config, projectId: currentProjectId },
      );
      setPublishedGuides(prev => new Map(prev).set(globalPublishDialogState.guide.id, result));
      showToast({
        type: 'success',
        title: 'Guide Published',
        message: `${globalPublishDialogState.guide.name} has been published successfully.`,
      });
      setGlobalPublishDialogState({ guide: globalPublishDialogState.guide, publishedGuide: result });
    } catch (error: any) {
      showToast({ type: 'error', title: 'Publish Failed', message: error.message });
    }
  };

  const handleGlobalPublishedGuideUpdated = (updated: PublishedGuideDto) => {
    if (!globalPublishDialogState) return;
    setPublishedGuides(prev => new Map(prev).set(globalPublishDialogState.guide.id, updated));
    setGlobalPublishDialogState({ guide: globalPublishDialogState.guide, publishedGuide: updated });
  };

  const handleUpdateGlobalPublish = async (config: UpdatePublishedGuideDto) => {
    if (!globalPublishDialogState?.publishedGuide) return;
    try {
      const result = await api.guides.guides.updatePublished(
        globalPublishDialogState.guide.id,
        globalPublishDialogState.publishedGuide.id,
        config
      );
      setPublishedGuides(prev => new Map(prev).set(globalPublishDialogState.guide.id, result));
      showToast({ type: 'success', title: 'Updated', message: 'Publishing configuration updated.' });
      setGlobalPublishDialogState(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Update Failed', message: error.message });
    }
  };

  const handleDeactivateGlobalPublish = async () => {
    if (!globalPublishDialogState?.publishedGuide) return;
    try {
      await api.guides.guides.deactivatePublished(
        globalPublishDialogState.guide.id,
        globalPublishDialogState.publishedGuide.id
      );
      const updatedPublishedGuide = { ...globalPublishDialogState.publishedGuide, active: false };
      setPublishedGuides(prev => new Map(prev).set(globalPublishDialogState.guide.id, updatedPublishedGuide));
      showToast({ type: 'success', title: 'Deactivated', message: 'Published guide has been deactivated.' });
      setGlobalPublishDialogState(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Deactivation Failed', message: error.message });
    }
  };

  const handleReactivateGlobalPublish = async () => {
    if (!globalPublishDialogState?.publishedGuide) return;
    try {
      const result = await api.guides.guides.reactivatePublished(
        globalPublishDialogState.guide.id,
        globalPublishDialogState.publishedGuide.id
      );
      setPublishedGuides(prev => new Map(prev).set(globalPublishDialogState.guide.id, result));
      showToast({ type: 'success', title: 'Reactivated', message: 'Published guide has been reactivated and is now accessible to external users.' });
      setGlobalPublishDialogState(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Reactivation Failed', message: error.message });
    }
  };

  // Edit-mode actions (update/deactivate/reactivate) for guides published in
  // the current project. The team surface is publish-only on the team API
  // (TeamGuidesPublishingEndpoints exposes no edit verbs), so these use the
  // global publishing endpoints - the same surface the project list uses for
  // any published guide, team-owned or not.
  const handleUpdateTeamPublish = async (config: UpdatePublishedGuideDto) => {
    if (!publishDialogState?.publishedGuide) return;
    try {
      const result = await api.guides.guides.updatePublished(
        publishDialogState.guide.id,
        publishDialogState.publishedGuide.id,
        config
      );
      setPublishedGuides(prev => new Map(prev).set(publishDialogState.guide.id, result));
      showToast({ type: 'success', title: 'Updated', message: 'Publishing configuration updated.' });
      setPublishDialogState(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Update Failed', message: error.message });
    }
  };

  const handleDeactivateTeamPublish = async () => {
    if (!publishDialogState?.publishedGuide) return;
    try {
      await api.guides.guides.deactivatePublished(
        publishDialogState.guide.id,
        publishDialogState.publishedGuide.id
      );
      const updatedPublishedGuide = { ...publishDialogState.publishedGuide, active: false };
      setPublishedGuides(prev => new Map(prev).set(publishDialogState.guide.id, updatedPublishedGuide));
      showToast({ type: 'success', title: 'Deactivated', message: 'Published guide has been deactivated.' });
      setPublishDialogState(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Deactivation Failed', message: error.message });
    }
  };

  const handleReactivateTeamPublish = async () => {
    if (!publishDialogState?.publishedGuide) return;
    try {
      const result = await api.guides.guides.reactivatePublished(
        publishDialogState.guide.id,
        publishDialogState.publishedGuide.id
      );
      setPublishedGuides(prev => new Map(prev).set(publishDialogState.guide.id, result));
      showToast({ type: 'success', title: 'Reactivated', message: 'Published guide has been reactivated and is now accessible to external users.' });
      setPublishDialogState(null);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Reactivation Failed', message: error.message });
    }
  };

  // Empty-state start action, project surface behavior bound to the current project.
  const returnProjectId = currentProject?.id;

  const handleStartGuideGuide = async () => {
    const currentProjectId = currentProject?.id;
    if (!currentProjectId) return;
    await startGuideGuideFromProject(currentProjectId, showToast, undefined, navigate);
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

  // R4: editor links carry ?projectId= of the current project so the environment
  // scope control offers Team or THIS project - never the whole team list.
  const projectIdQuery = currentProject ? `?projectId=${encodeURIComponent(currentProject.id)}` : '';
  const handleCreateGuide = () => navigate(`/teams/${teamId}/guides/guide/new${projectIdQuery}`);
  const handleCreateAssistant = () => navigate(`/teams/${teamId}/guides/assistant/new${projectIdQuery}`);

  // Team-scoped zip import: the team endpoints stamp OwnerTeamId = teamId, and
  // the lists below are the merged global U team views, so both are reloaded
  // after an import (the project surface reloads the global list instead).
  const handleImportGuide = async (file: File) => {
    try {
      const result = await api.teamGuides.guides.import(teamId, file);
      const warnings = Array.isArray(result?.warnings) ? result.warnings : [];
      showToast({
        type: warnings.length > 0 ? 'warning' : 'success',
        title: warnings.length > 0 ? 'Guide imported with warnings' : 'Guide imported successfully',
        message: warnings.length > 0 ? warnings.join('\n') : undefined,
        duration: warnings.length > 0 ? 12000 : undefined
      });
      const guidesData = await api.teamGuides.guides.listMerged(teamId);
      setGuides(guidesData);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Failed to import guide', message: error.message });
    }
  };

  const handleImportAssistant = async (file: File) => {
    try {
      const result = await api.teamGuides.assistants.import(teamId, file);
      const warnings = Array.isArray(result?.warnings) ? result.warnings : [];
      showToast({
        type: warnings.length > 0 ? 'warning' : 'success',
        title: warnings.length > 0 ? 'Assistant imported with warnings' : 'Assistant imported successfully',
        message: warnings.length > 0 ? warnings.join('\n') : undefined,
        duration: warnings.length > 0 ? 12000 : undefined
      });
      const assistantsData = await api.teamGuides.assistants.listMerged(teamId);
      setAssistants(assistantsData);
    } catch (error: any) {
      showToast({ type: 'error', title: 'Failed to import assistant', message: error.message });
    }
  };
  const handleEditGuide = (guideId: string) => navigate(`/teams/${teamId}/guides/guide/${guideId}${projectIdQuery}`);
  const handleReportGuide = (guideId: string) =>
    navigate(`/teams/${teamId}/guides/guide/${guideId}/usage${projectIdQuery}`);
  const handleEditAssistant = (assistantId: string) => navigate(`/teams/${teamId}/guides/assistant/${assistantId}${projectIdQuery}`);
  const handleReportAssistant = (assistantId: string) =>
    navigate(`/teams/${teamId}/guides/assistant/${assistantId}/usage${projectIdQuery}`);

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
    if (!deleteConfirmation) return;
    try {
      if (deleteConfirmation.type === 'guide') {
        const guide = guides.find((g) => g.id === deleteConfirmation.id);
        // Global rows cannot be deleted from a team (R3 one-way): the server
        // rejects with 404/403; team rows delete through the team endpoint.
        if (guide?.ownerTeamId === teamId) {
          await api.teamGuides.guides.delete(teamId, deleteConfirmation.id);
        } else {
          showToast({ type: 'error', title: 'Cannot delete a global guide from a team', message: 'Global guides are managed by a global admin.' });
          return;
        }
        setGuides(guides.filter((g) => g.id !== deleteConfirmation.id));
        showToast({ type: 'success', title: 'Guide deleted successfully' });
      } else {
        const assistant = assistants.find((a) => a.id === deleteConfirmation.id);
        if (assistant?.ownerTeamId === teamId) {
          await api.teamGuides.assistants.delete(teamId, deleteConfirmation.id);
        } else {
          showToast({ type: 'error', title: 'Cannot delete a global assistant from a team', message: 'Global assistants are managed by a global admin.' });
          return;
        }
        setAssistants(assistants.filter((a) => a.id !== deleteConfirmation.id));
        showToast({ type: 'success', title: 'Assistant deleted successfully' });
      }
    } catch (error: any) {
      showToast({ type: 'error', title: `Failed to delete ${deleteConfirmation.type}`, message: error.message });
    } finally {
      setDeleteConfirmation(null);
    }
  };

  const handleExportGuide = async (guideId: string) => {
    try {
      const guide = guides.find((g) => g.id === guideId);
      const blob = guide?.ownerTeamId
        ? await api.teamGuides.guides.export(guide.ownerTeamId, guideId)
        : await api.guides.guides.export(guideId);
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
    try {
      const assistant = assistants.find((a) => a.id === assistantId);
      const blob = assistant?.ownerTeamId
        ? await api.teamGuides.assistants.export(assistant.ownerTeamId, assistantId)
        : await api.guides.assistants.export(assistantId);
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

  if (accessDenied) {
    return (
      <div className="h-full overflow-auto bg-gray-50 p-4 md:p-8">
        <div className="max-w-7xl mx-auto">
          <h1 className="text-xl font-semibold mb-2">Team guides</h1>
          <p className="text-sm text-gray-600">
            You do not have access to manage this team's guides. Only team Owners can manage team guides.
          </p>
        </div>
      </div>
    );
  }

  const content = (
    <div className="h-full flex flex-col -m-4" data-tour-id="guides.page.container">
      <GuidesHeader
        activeTab={activeTab}
        onCreateGuide={handleCreateGuide}
        onCreateAssistant={handleCreateAssistant}
        onImportGuide={handleImportGuide}
        onImportAssistant={handleImportAssistant}
      />

      {activeTab !== 'skillstore' && activeTab !== 'apiendpoints' && (
        <GuidesFilterBar
          searchTerm={searchTerm}
          onSearchChange={setSearchTerm}
        />
      )}

      <GuidesTabs
        activeTab={activeTab}
        onTabChange={(tab) => setSearchParams((prev) => { const next = new URLSearchParams(prev); next.set('tab', tab); return next; })}
        guidesCount={guides.length}
        assistantsCount={assistants.length}
        showApiEndpoints
      />

      <div className="flex-1 overflow-auto p-6 bg-gray-50" data-tour-id="guides.list.container">
        {loading ? (
          <div className="flex items-center justify-center h-full">
            <LoadingSpinner message="Loading..." />
          </div>
        ) : activeTab === 'skillstore' ? (
          <SkillStoreTab teamId={teamId} />
        ) : activeTab === 'apiendpoints' ? (
          returnProjectId ? (
            <ProjectApiEndpointsTab projectId={returnProjectId} />
          ) : (
            <div className="text-sm text-gray-600">
              Create a project in this team to use the API Endpoints surface.
            </div>
          )
        ) : activeTab === 'guides' ? (
          filteredGuides.length === 0 ? (
            searchTerm ? (
              <EmptyState type="search" />
            ) : (
              <EmptyState type="guides" onCreateGuide={handleCreateGuide} onStartGuideGuide={returnProjectId ? handleStartGuideGuide : undefined} />
            )
          ) : (
            <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4" data-tour-id="guides.list.guides">
              {filteredGuides.map((guide) => (
                <GuideCard
                  key={guide.id}
                  guide={guide}
                  publishedGuide={publishedGuides.get(guide.id)}
                  canManage
                  onEdit={handleEditGuide}
                  onDelete={handleDeleteGuide}
                  onPublish={handlePublishGuide}
                  onManagePublish={handleManagePublish}
                  onExport={handleExportGuide}
                  onReport={handleReportGuide}
                />
              ))}
            </div>
          )
        ) : filteredAssistants.length === 0 ? (
          searchTerm ? (
            <EmptyState type="search" />
          ) : (
            <EmptyState type="assistants" onCreateAssistant={handleCreateAssistant} />
          )
        ) : (
          <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4" data-tour-id="guides.list.assistants">
            {filteredAssistants.map((assistant) => (
              <AssistantCard
                key={assistant.id}
                assistant={assistant}
                canManage
                onEdit={handleEditAssistant}
                onDelete={handleDeleteAssistant}
                onExport={handleExportAssistant}
                onReport={handleReportAssistant}
              />
            ))}
          </div>
        )}
      </div>

      {/* Publish/Edit dialogs. Team-owned guides publish through the team
          endpoint against the CURRENT project; global guides use the global
          publishing endpoints against the same project. */}
      {publishDialogState && returnProjectId && (
        <PublishGuideDialog
          teamId={teamId}
          guideName={publishDialogState.guide.name}
          guideId={publishDialogState.guide.id}
          publishedGuide={publishDialogState.publishedGuide || null}
          onPublish={publishDialogState.publishedGuide ? undefined : handlePublishSubmit}
          onUpdate={publishDialogState.publishedGuide ? handleUpdateTeamPublish : undefined}
          onDeactivate={publishDialogState.publishedGuide ? handleDeactivateTeamPublish : undefined}
          onReactivate={publishDialogState.publishedGuide ? handleReactivateTeamPublish : undefined}
          onCancel={() => setPublishDialogState(null)}
          onPublishedGuideUpdated={handlePublishedGuideUpdated}
        />
      )}
      {globalPublishDialogState && returnProjectId && (
        <PublishGuideDialog
          guideName={globalPublishDialogState.guide.name}
          guideId={globalPublishDialogState.guide.id}
          publishedGuide={globalPublishDialogState.publishedGuide || null}
          onPublish={globalPublishDialogState.publishedGuide ? undefined : handleGlobalPublishSubmit}
          onUpdate={globalPublishDialogState.publishedGuide ? handleUpdateGlobalPublish : undefined}
          onDeactivate={globalPublishDialogState.publishedGuide ? handleDeactivateGlobalPublish : undefined}
          onReactivate={globalPublishDialogState.publishedGuide ? handleReactivateGlobalPublish : undefined}
          onCancel={() => setGlobalPublishDialogState(null)}
          onPublishedGuideUpdated={handleGlobalPublishedGuideUpdated}
        />
      )}
    </div>
  );

  // The caller's first project in this team, when one exists: the SAME real
  // project that the project builder page renders. Loading it through the
  // provider gives the sidebar its notebooks, files, links, members and
  // Job Schedule exactly as on /projects/:id/guides - and every sidebar item
  // navigates back to that project. Team Guides itself is not a project, so
  // when the team has no projects we fall back to an inert carrier.
  // (returnProjectId itself is hoisted above the tab content below.)
  const currentProjectInfo = currentProject
    ? teamProjects.find((p) => p.id === currentProject.id)
    : null;
  const teamProject: ProjectDetailsDto = {
    id: returnProjectId ?? (undefined as unknown as string),
    title: currentProjectInfo
      ? currentProjectInfo.title
      : team?.name ? `${team.name} - Team Guides` : 'Team Guides',
    description: 'Guides shared across this team\u2019s projects',
    created: new Date().toISOString(),
    notebooks: [],
    contentFiles: [],
    folders: [],
    links: [],
    semiStructuredDatas: [],
    canCreateContent: false,
    teamId,
    teamName: team?.name ?? null,
    userRole: 'Reader',
  };

  if (!returnProjectId) {
    // No projects in this team yet: the builder content still renders, with the
    // header's Home button and the top bar as the return path (as before).
    return (
      <>
        <ProjectLayout
          project={teamProject}
          sidebar={
            <SidebarContainer>
              <ProjectSidebar
                project={teamProject}
                expandedSections={new Set()}
                selectedItem={null}
                onSectionToggle={() => {}}
                onItemSelect={() => {}}
                disabled
              />
            </SidebarContainer>
          }
          content={content}
          onBack={() => navigate(returnProjectId ? `/projects/${returnProjectId}` : '/')}
          canEdit={false}
          title="Guides & Assistants"
          subtitle="Manage guides and assistants"
          tourScreenId="guides.dashboard"
        />

        <ConfirmationDialog
          isOpen={!!deleteConfirmation}
          onClose={() => setDeleteConfirmation(null)}
          onConfirm={handleConfirmDelete}
          title={`Delete ${deleteConfirmation?.type === 'guide' ? 'Guide' : 'Assistant'}`}
          message={`Are you sure you want to delete "${deleteConfirmation?.name}"? This action cannot be undone.`}
          confirmText="Delete"
          cancelText="Cancel"
          confirmButtonClass="bg-red-600 hover:bg-red-700 text-white"
        />

        {/* Publish dialog: with no project there is no publish target, so the
            dialog only renders when the team does have a current project -
            this branch means it does not. */}
      </>
    );
  }

  // Real-project render: the sidebar shows the caller's first team project
  // (loaded by ProjectProvider), so Notebooks/Files/Project Members/Job
  // Schedule navigate exactly as on /projects/:id/guides, and Team Guides
  // remains the single entry. The list above stays team-scoped.
  return (
    <ProjectProvider projectId={returnProjectId}>
      <TeamGuidesSurfaceWithProject
        content={content}
        deleteConfirmation={deleteConfirmation}
        setDeleteConfirmation={setDeleteConfirmation}
        handleConfirmDelete={handleConfirmDelete}
      />
    </ProjectProvider>
  );
}

function TeamGuidesSurfaceWithProject({
  content,
  deleteConfirmation,
  setDeleteConfirmation,
  handleConfirmDelete,
}: {
  content: React.ReactNode;
  deleteConfirmation: { type: 'guide' | 'assistant'; id: string; name: string } | null;
  setDeleteConfirmation: React.Dispatch<React.SetStateAction<{ type: 'guide' | 'assistant'; id: string; name: string } | null>>;
  handleConfirmDelete: () => Promise<void>;
}) {
  const navigate = useNavigate();
  const {
    project,
    error: projectError,
    isLoading: projectLoading,
    selectedItem,
    expandedSections,
    setSelectedItem,
    toggleSection,
    renameFile,
  } = useProject();
  const { showToast } = useToast();

  const {
    folderTree: sidebarFolderTree,
    refresh: refreshSidebarFiles,
  } = useProjectFilesPolling({
    projectId: project?.id || '',
    enabled: !!project,
    pollInterval: 60000,
  });

  const {
    notebooks: sidebarNotebooks,
    refresh: refreshSidebarNotebooks,
  } = useProjectNotebooksPolling({
    projectId: project?.id || '',
    enabled: !!project,
    pollInterval: 60000,
  });

  const {
    createFolder,
    updateFolder,
    deleteFolder,
    moveFile,
    uploadFiles: uploadFilesToFolder,
  } = useFolderOperations(project?.id || '');

  if (projectLoading) {
    return <LoadingSpinner message="Loading project..." />;
  }

  if (projectError || !project) {
    return (
      <ErrorScreen
        error={projectError || 'Project not found'}
        title="Failed to Load Project"
        onRetry={() => window.location.reload()}
        onBack={() => navigate(project ? `/projects/${project.id}` : '/')}
      />
    );
  }

  const handleItemSelect = (type: SectionType, id: string) => {
    if (type === 'notebooks') {
      navigate(`/projects/${project.id}/notebooks/${id}`);
      return;
    }
    setSelectedItem({ type, id });
    navigate(`/projects/${project.id}`);
  };

  const sidebar = (
    <SidebarContainer>
      <ProjectSidebar
        project={project}
        expandedSections={expandedSections}
        selectedItem={selectedItem}
        onSectionToggle={toggleSection}
        onItemSelect={handleItemSelect}
        disabled={false}
        folderTree={sidebarFolderTree}
        notebooks={sidebarNotebooks}
        onCreateFolder={async (parentFolderId, folderData) => {
          try {
            await createFolder({ ...folderData, parentFolderId });
            refreshSidebarFiles();
          } catch (error) {
            console.error('Failed to create folder:', error);
            showToast({ type: 'error', title: 'Failed to create folder', message: 'Please try again.' });
          }
        }}
        onRenameFolder={async (folderId, newName) => {
          try {
            await updateFolder(folderId, { name: newName });
            refreshSidebarFiles();
          } catch (error) {
            console.error('Failed to rename folder:', error);
            showToast({ type: 'error', title: 'Failed to rename folder', message: 'Please try again.' });
          }
        }}
        onDeleteFolder={async (folderId) => {
          try {
            await deleteFolder(folderId);
            refreshSidebarFiles();
          } catch (error) {
            console.error('Failed to delete folder:', error);
            showToast({ type: 'error', title: 'Failed to delete folder', message: 'Please try again.' });
          }
        }}
        onMoveFile={async (fileId, destinationFolderId) => {
          try {
            await moveFile(fileId, { destinationFolderId });
            refreshSidebarFiles();
          } catch (error) {
            console.error('Failed to move file:', error);
            showToast({ type: 'error', title: 'Failed to move file', message: 'Please try again.' });
          }
        }}
        onUploadFilesToFolder={async (files, folderId) => {
          try {
            await uploadFilesToFolder(files, folderId);
            refreshSidebarFiles();
          } catch (error) {
            console.error('Failed to upload files:', error);
            showToast({ type: 'error', title: 'Failed to upload files', message: 'Please try again.' });
          }
        }}
        onDeleteFile={async (fileId) => {
          try {
            await api.projects.deleteContentFile(project.id, fileId);
            refreshSidebarFiles();
          } catch (error) {
            console.error('Failed to delete file:', error);
            showToast({ type: 'error', title: 'Failed to delete file', message: 'Please try again.' });
          }
        }}
        onRenameFile={async (fileId, newName) => {
          try {
            await renameFile(fileId, newName);
            refreshSidebarFiles();
          } catch (error) {
            console.error('Failed to rename file:', error);
            showToast({ type: 'error', title: 'Failed to rename file', message: 'Please try again.' });
          }
        }}
        onDeleteLink={async (linkId) => {
          try {
            await api.projects.deleteLink(project.id, linkId);
          } catch (error) {
            console.error('Failed to delete link:', error);
            showToast({ type: 'error', title: 'Failed to delete link', message: 'Please try again.' });
          }
        }}
        onDeleteNotebook={async (notebookId) => {
          try {
            await api.projects.deleteNotebook(project.id, notebookId);
            refreshSidebarNotebooks();
          } catch (error) {
            console.error('Failed to delete notebook:', error);
            showToast({ type: 'error', title: 'Failed to delete notebook', message: 'Please try again.' });
          }
        }}
        onCopyNotebook={async (sourceNotebookId) => {
          const source = project.notebooks.find((n) => n.id === sourceNotebookId);
          const title = source ? `Copy of ${source.title}` : 'Copied Notebook';
          try {
            await api.projects.copyNotebook(project.id, { title, sourceNotebookId });
            refreshSidebarNotebooks();
          } catch (error) {
            console.error('Failed to copy notebook:', error);
            showToast({ type: 'error', title: 'Failed to copy notebook', message: 'Please try again.' });
          }
        }}
        onRenameNotebook={async (notebookId, newTitle) => {
          try {
            await api.projects.updateNotebook(project.id, notebookId, { title: newTitle });
            refreshSidebarNotebooks();
          } catch (error) {
            console.error('Failed to rename notebook:', error);
            showToast({ type: 'error', title: 'Failed to rename notebook', message: 'Please try again.' });
          }
        }}
        onCreateNotebook={async (title, guideId, description) => {
          try {
            const notebook = await api.projects.createNotebook(project.id, { title, description, guideId });
            refreshSidebarNotebooks();
            navigate(`/projects/${project.id}/notebooks/${notebook.id}`);
          } catch (error) {
            console.error('Failed to create notebook:', error);
            showToast({ type: 'error', title: 'Failed to create notebook', message: 'Please try again.' });
          }
        }}
        onCreateNotebookFromFile={async (fileId, title, guideId, description) => {
          try {
            const notebook = await api.projects.createNotebook(project.id, { title, description, guideId });
            await api.projects.notebooks.copyFileFromProject(project.id, notebook.id, fileId);
            refreshSidebarNotebooks();
            navigate(`/projects/${project.id}/notebooks/${notebook.id}`);
          } catch (error) {
            console.error('Failed to create notebook from file:', error);
            showToast({ type: 'error', title: 'Failed to create notebook from file', message: 'Please try again.' });
          }
        }}
        homePageContentFileId={project.homePageContentFileId}
        onSetHomePage={async (fileId) => {
          try {
            if (fileId) {
              await api.projects.setHomePage(project.id, fileId);
            } else {
              await api.projects.clearHomePage(project.id);
            }
          } catch (error) {
            console.error('Failed to set project home page:', error);
            showToast({ type: 'error', title: 'Failed to set project home page', message: 'Please try again.' });
          }
        }}
      />
    </SidebarContainer>
  );

  return (
    <>
      <ProjectLayout
        project={project}
        sidebar={sidebar}
        content={content}
        onBack={() => navigate(`/projects/${project.id}`)}
        canEdit={false}
        title="Guides & Assistants"
        subtitle="Manage guides and assistants"
        tourScreenId="guides.dashboard"
      />

      <ConfirmationDialog
        isOpen={!!deleteConfirmation}
        onClose={() => setDeleteConfirmation(null)}
        onConfirm={handleConfirmDelete}
        title={`Delete ${deleteConfirmation?.type === 'guide' ? 'Guide' : 'Assistant'}`}
        message={`Are you sure you want to delete "${deleteConfirmation?.name}"? This action cannot be undone.`}
        confirmText="Delete"
        cancelText="Cancel"
        confirmButtonClass="bg-red-600 hover:bg-red-700 text-white"
      />
    </>
  );
}
