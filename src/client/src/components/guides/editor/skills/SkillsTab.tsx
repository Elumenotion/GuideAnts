import { useMemo, useState } from 'react';
import { useNavigate } from 'react-router';
import { FaPlus, FaRobot } from 'react-icons/fa';
import type {
  AssistantSkillDto,
  AssistantSkillSaveDto,
  FileDto,
  SkillCatalogEntryDto,
  SkillPublishResultDto,
  ToolAssignmentDto,
} from '../../../../types/guides';
import { api } from '../../../../services/api';
import { useToast } from '../../../common/Toast';
import { SkillList } from './SkillList';
import { ImportSkillDialog } from './ImportSkillDialog';
import { AuthorSkillEditor } from './AuthorSkillEditor';
import { CreateFromSkillDialog } from './CreateFromSkillDialog';
import { SkillFilePreviewModal } from './SkillFilePreviewModal';
import { PublishSkillDialog } from './PublishSkillDialog';
import { parseSkillFrontmatter } from './skillFrontmatter';
import {
  buildCreateAssistantFromSkillPayload,
  type CreateFromSkillSelection,
} from './createFromSkillHelpers';
import {
  moveSkill,
  nextSkillDisplayOrder,
  reindexSkillDisplayOrders,
} from './skillOrdering';
import { decodePendingFileContent } from './skillFileTreeModel';

interface SkillsTabProps {
  projectId?: string;
  assistantId?: string;
  skills: AssistantSkillDto[];
  pendingSkillUploads: AssistantSkillSaveDto[];
  selectedToolTypes: string[];
  hasCodeInterpreterFiles: boolean;
  toolAssignments: ToolAssignmentDto[];
  onSkillsChange: (skills: AssistantSkillDto[]) => void;
  onPendingSkillUploadsChange: (uploads: AssistantSkillSaveDto[]) => void;
  /** Merge a server-side install into the editor state so a later Save keeps its rows. */
  onSkillInstalled?: (dto: AssistantSkillDto) => void;
  onDownloadFile?: (fileId: string, fileName: string) => void;
}

interface PreviewState {
  skillName: string;
  file: FileDto;
  initialContent?: string;
}

function mergeImportedSkill(
  skill: AssistantSkillSaveDto,
  uploads: AssistantSkillSaveDto[],
): AssistantSkillSaveDto[] {
  const withoutDuplicate = uploads.filter((item) => item.name !== skill.name);
  return [...withoutDuplicate, skill];
}

function syncPendingUploadOrders(
  uploads: AssistantSkillSaveDto[],
  skills: AssistantSkillDto[],
): AssistantSkillSaveDto[] {
  return uploads.map((upload) => {
    const match = skills.find((skill) => skill.name === upload.name);
    return match ? { ...upload, displayOrder: match.displayOrder } : upload;
  });
}

export function SkillsTab({
  projectId,
  assistantId,
  skills,
  pendingSkillUploads,
  selectedToolTypes,
  hasCodeInterpreterFiles,
  toolAssignments,
  onSkillsChange,
  onPendingSkillUploadsChange,
  onSkillInstalled,
  onDownloadFile,
}: SkillsTabProps) {
  const navigate = useNavigate();
  const { showToast } = useToast();
  const [showImport, setShowImport] = useState(false);
  const [showAuthor, setShowAuthor] = useState(false);
  const [showCreateFromSkill, setShowCreateFromSkill] = useState(false);
  const [createFromSkillInitial, setCreateFromSkillInitial] = useState<string | undefined>();
  const [isCreatingFromSkill, setIsCreatingFromSkill] = useState(false);
  const [createFromSkillError, setCreateFromSkillError] = useState<string | null>(null);
  const [preview, setPreview] = useState<PreviewState | null>(null);
  const [publishTarget, setPublishTarget] = useState<AssistantSkillDto | null>(null);

  const availableToolTypes = useMemo(
    () => new Set([...selectedToolTypes, ...toolAssignments.map((tool) => tool.toolType)]),
    [selectedToolTypes, toolAssignments],
  );

  const updateSkills = (nextSkills: AssistantSkillDto[]) => {
    const reindexed = reindexSkillDisplayOrders(nextSkills);
    onSkillsChange(reindexed);
    onPendingSkillUploadsChange(syncPendingUploadOrders(pendingSkillUploads, reindexed));
  };

  const openCreateFromSkill = (primarySkillName?: string) => {
    setCreateFromSkillError(null);
    setCreateFromSkillInitial(primarySkillName);
    setShowCreateFromSkill(true);
  };

  const handleCreateFromSkill = async (selection: CreateFromSkillSelection) => {
    setIsCreatingFromSkill(true);
    setCreateFromSkillError(null);

    try {
      const payload = await buildCreateAssistantFromSkillPayload(
        projectId ?? '',
        skills,
        pendingSkillUploads,
        assistantId,
        selection,
      );
      const created = await api.guides.assistants.create(payload);
      showToast({
        type: 'success',
        title: 'Assistant created from skill',
        message: `"${created.name}" is ready to use.`,
      });
      setShowCreateFromSkill(false);
      navigate(projectId ? `/projects/${projectId}/guides/assistant/${created.id}?tab=general` : `/guides/assistant/${created.id}?tab=general`);
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Failed to create assistant from skill.';
      setCreateFromSkillError(message);
      showToast({ type: 'error', title: 'Create assistant failed', message });
    } finally {
      setIsCreatingFromSkill(false);
    }
  };

  const handleImported = ({ skill, descriptionWarnings }: import('./skillImportHelpers').SkillImportResult) => {
    if (descriptionWarnings.length > 0) {
      showToast({
        type: 'warning',
        title: `Imported "${skill.name}" with description adjustments`,
        message: descriptionWarnings.join(' '),
      });
    }

    const displayOrder = nextSkillDisplayOrder(skills);
    const skillWithOrder = { ...skill, displayOrder };
    onPendingSkillUploadsChange(mergeImportedSkill(skillWithOrder, pendingSkillUploads));

    const manifest = skill.filesToAdd?.find((file) => file.relativePath.endsWith('/SKILL.md'));
    let requiresToolsets: string[] = [];
    let requiresTools: string[] = [];
    let fallbackForToolsets: string[] = [];
    let fallbackForTools: string[] = [];
    if (manifest?.contentBytes) {
      try {
        const markdown = decodePendingFileContent(manifest.contentBytes);
        const parsed = parseSkillFrontmatter(markdown);
        requiresToolsets = parsed.frontmatter.requiresToolsets;
        requiresTools = parsed.frontmatter.requiresTools;
        fallbackForToolsets = parsed.frontmatter.fallbackForToolsets;
        fallbackForTools = parsed.frontmatter.fallbackForTools;
      } catch {
        // display without gating metadata if parse fails
      }
    }

    const displaySkill: AssistantSkillDto = {
      name: skill.name,
      description: skill.description,
      enabled: skill.enabled,
      displayOrder,
      source: skill.source,
      requiresToolsets,
      requiresTools,
      fallbackForToolsets,
      fallbackForTools,
      files: (skill.filesToAdd ?? []).map((file, index) => ({
        id: `pending-${skill.name}-${index}`,
        folderKind: file.folderKind,
        relativePath: file.relativePath,
        created: new Date().toISOString(),
      })),
    };

    updateSkills([...skills.filter((item) => item.name !== skill.name), displaySkill]);
  };

  /**
   * The guide is saved, so a store install goes straight to the server: the endpoint writes the
   * files and the catalog pin in one operation, which is what makes the Installed / update-available
   * badge correct from the first install. Draft staging is gone (the save gate makes it unnecessary).
   */
  const handleInstallFromStore = async (entry: SkillCatalogEntryDto, overwrite: boolean) => {
    if (!assistantId) {
      throw new Error('Save the guide before adding skills.');
    }

    try {
      const installed = await api.guides.assistants.installSkill(
        assistantId,
        entry.name,
        undefined,
        overwrite,
      );
      updateSkills([...skills.filter((item) => item.name !== installed.name), installed]);
      onSkillInstalled?.(installed);
      showToast({
        type: 'success',
        title: overwrite ? `Replaced "${entry.name}" from the skill store` : `Installed "${entry.name}"`,
        message: `v${installed.catalogVersion} is saved with this guide.`,
      });
    } catch (installError) {
      const message = installError instanceof Error ? installError.message : 'Install failed.';
      throw new Error(
        `A skill named "${entry.name}" is already in this guide. Overwrite replaces it, or rename your copy. (${message})`,
      );
    }
  };

  const handlePublished = (result: SkillPublishResultDto) => {
    showToast({
      type: 'success',
      title: result.createdNewSkill
        ? `Published \"${result.name}\" to the skill store`
        : `Published \"${result.name}\" v${result.version}`,
      message: result.createdNewSkill
        ? 'Other guides can now install it from the skill store.'
        : 'Installed guides update on request; nothing changed for them yet.',
    });
  };

  const handleUpdateFromStore = async (skillName: string) => {
    if (!assistantId) {
      showToast({
        type: 'error',
        title: 'Cannot update yet',
        message: 'Save the assistant before updating a skill from the store.',
      });
      return;
    }

    try {
      const updated = await api.guides.assistants.updateSkillFromStore(assistantId, skillName);
      updateSkills(skills.map((item) => (item.name === skillName ? updated : item)));
      onPendingSkillUploadsChange(
        pendingSkillUploads.filter((item) => item.name !== skillName),
      );
      showToast({
        type: 'success',
        title: `Updated \"${skillName}\" to store v${updated.catalogVersion}`,
        message: 'The saved package now matches the catalog snapshot.',
      });
    } catch (error) {
      showToast({
        type: 'error',
        title: 'Update failed',
        message: error instanceof Error ? error.message : 'Could not update from the store.',
      });
    }
  };

  const handlePushToNotebooks = async (skillName: string) => {
    if (!assistantId) {
      showToast({
        type: 'error',
        title: 'Cannot push yet',
        message: 'Save the guide before pushing skills to notebooks.',
      });
      return;
    }

    try {
      const result = await api.guides.assistants.pushSkillToNotebooks(assistantId, skillName);
      showToast({
        type: 'success',
        title: result.notebooks.length === 0
          ? 'No notebooks use this guide yet'
          : `Updated ${result.notebooks.length} notebook(s) that use this guide`,
        message: result.notebooks.length === 0
          ? `Nothing was changed — "${skillName}" is only used once a notebook is created from this guide.`
          : `Scripts and assets re-copied from this guide's saved package.`,
      });
    } catch (pushError) {
      showToast({
        type: 'error',
        title: 'Push to notebooks failed',
        message: pushError instanceof Error ? pushError.message : 'Could not update the notebooks.',
      });
    }
  };

  const handlePreviewFile = (skillName: string, file: FileDto) => {
    if (file.id.startsWith('pending-')) {
      const upload = pendingSkillUploads.find((item) => item.name === skillName);
      const pendingFile = upload?.filesToAdd?.find((item) => item.relativePath === file.relativePath);
      if (pendingFile?.contentBytes) {
        setPreview({
          skillName,
          file,
          initialContent: decodePendingFileContent(pendingFile.contentBytes),
        });
        return;
      }
    }

    setPreview({ skillName, file });
  };

  return (
    <div className="space-y-6" data-tour-id="guide.skills.section">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h2 className="text-lg font-semibold text-gray-900">Skills</h2>
          <p className="text-sm text-gray-600">
            Import or author SKILL.md packages. Skills are offered to the model when prerequisites are met.
          </p>
          {skills.length > 1 && (
            <p className="mt-1 text-xs text-gray-500">
              Discovery order controls how skills are listed in the model prompt when multiple skills are available.
            </p>
          )}
        </div>
        {assistantId && (
        <div className="flex flex-wrap gap-2">
          <button
            type="button"
            onClick={() => setShowImport(true)}
            className="inline-flex items-center gap-2 rounded-md bg-blue-600 px-3 py-2 text-sm font-medium text-white hover:bg-blue-700"
          >
            <FaPlus className="h-3 w-3" />
            Import SKILL.md
          </button>
          <button
            type="button"
            onClick={() => setShowAuthor(true)}
            className="inline-flex items-center gap-2 rounded-md border border-gray-300 px-3 py-2 text-sm font-medium text-gray-700 hover:bg-gray-50"
          >
            Author skill
          </button>
          {skills.length > 0 && (
            <button
              type="button"
              onClick={() => openCreateFromSkill()}
              className="inline-flex items-center gap-2 rounded-md border border-gray-300 px-3 py-2 text-sm font-medium text-gray-700 hover:bg-gray-50"
            >
              <FaRobot className="h-3 w-3" />
              Create assistant from skill(s)
            </button>
          )}
        </div>
        )}
      </div>

      {createFromSkillError && (
        <div className="rounded-md border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-700" role="alert">
          {createFromSkillError}
        </div>
      )}

      {!assistantId ? (
        <div className="rounded-lg border border-dashed border-blue-200 bg-white p-8 text-center">
          <p className="text-sm text-gray-600">
            Save the guide to add skills. Import, authoring and skill-store installs all need a saved guide.
          </p>
        </div>
      ) : skills.length === 0 ? (
        <div className="rounded-lg border border-dashed border-blue-200 bg-white p-8 text-center">
          <p className="text-sm text-gray-600">
            No skills yet. Import a SKILL.md package or author a new skill to get started.
          </p>
        </div>
      ) : (
        <SkillList
          skills={skills}
          availableToolTypes={availableToolTypes}
          hasCodeInterpreterFiles={hasCodeInterpreterFiles}
          onSkillChange={(skillName, skill) => {
            updateSkills(skills.map((item) => (item.name === skillName ? skill : item)));
          }}
          onSkillRemove={(skillName) => {
            updateSkills(skills.filter((skill) => skill.name !== skillName));
            onPendingSkillUploadsChange(
              pendingSkillUploads.filter((item) => item.name !== skillName),
            );
          }}
          onMoveSkill={(skillName, direction) => {
            updateSkills(moveSkill(skills, skillName, direction));
          }}
          onPreviewFile={handlePreviewFile}
          onDownloadFile={onDownloadFile}
          onCreateAssistantFromSkill={openCreateFromSkill}
          onPublishSkill={assistantId ? (skillName) => setPublishTarget(skills.find((item) => item.name === skillName) ?? null) : undefined}
          onUpdateSkillFromStore={(skillName) => void handleUpdateFromStore(skillName)}
          onPushSkillToNotebooks={assistantId
            ? (skillName) => void handlePushToNotebooks(skillName)
            : undefined}
        />
      )}

      {preview && (
        <SkillFilePreviewModal
          isOpen
          onClose={() => setPreview(null)}
          fileName={preview.file.relativePath.split('/').pop() ?? preview.file.relativePath}
          relativePath={preview.file.relativePath}
          initialContent={preview.initialContent}
          assistantId={assistantId}
          fileId={preview.file.id}
        />
      )}

      {publishTarget && assistantId && (
        <PublishSkillDialog
          isOpen
          assistantId={assistantId}
          skill={publishTarget}
          onClose={() => setPublishTarget(null)}
          onPublished={handlePublished}
        />
      )}

      <ImportSkillDialog
        isOpen={showImport}
        onClose={() => setShowImport(false)}
        onImported={handleImported}
        existingSkills={skills}
        onInstallFromStore={handleInstallFromStore}
      />
      <AuthorSkillEditor
        isOpen={showAuthor}
        nextDisplayOrder={nextSkillDisplayOrder(skills)}
        onClose={() => setShowAuthor(false)}
        onAuthored={handleImported}
      />
      <CreateFromSkillDialog
        isOpen={showCreateFromSkill}
        initialPrimarySkillName={createFromSkillInitial}
        skills={skills.map((skill) => ({
          name: skill.name,
          description: skill.description,
          requiresToolsets: skill.requiresToolsets,
          requiresTools: skill.requiresTools,
        }))}
        isConfirming={isCreatingFromSkill}
        onConfirm={(selection) => {
          void handleCreateFromSkill(selection);
        }}
        onCancel={() => {
          if (!isCreatingFromSkill) {
            setShowCreateFromSkill(false);
          }
        }}
      />
    </div>
  );
}
