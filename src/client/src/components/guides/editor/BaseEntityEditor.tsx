import { useState, useEffect, useRef, useCallback, useMemo } from 'react';
import { useNavigate, useSearchParams, useLocation } from 'react-router';
import { useToast } from '../../common/Toast';
import { useLoadErrorToast } from '../../../features/notifications/errorToasts';
import { api } from '../../../services/api';
import { GuideDetailsDto, AssistantDetailsDto, CreateGuideDto, UpdateGuideDto, CreateAssistantDto, UpdateAssistantDto, ContextOptionDto, CustomToolDto, FileUploadDto, FileDto, AuthProviderDto, ModelDto, EnvironmentVariableDto, AssistantSkillDto, AssistantSkillSaveDto, ToolAssignmentDto, SandboxWireApiConfigDto } from '../../../types/guides';
import LoadingSpinner from '../../LoadingSpinner';
import { API_BASE_URL, getApiOrigin } from '../../../config/apiConfig';
import { ConfirmationDialog } from '../../common/ConfirmationDialog';
import type { LexicalEditorRef } from '../../notebook/conversations/LexicalEditor';
import { EditorHeader } from './EditorHeader';
import { EditorTabs } from './EditorTabs';
import { GeneralTab } from './GeneralTab';
import { ConfigurationTab } from './ConfigurationTab';
import { ToolsTab } from './ToolsTab';
import { FilesTab } from './FilesTab';
import { CrewTab } from './CrewTab';
import { AuthConfig } from './AuthConfig';
import { EnvironmentConfig } from './EnvironmentConfig';
import { SkillsTab } from './skills/SkillsTab';
import { toSkillSaveDto } from './skills/skillImportHelpers';
import { reindexSkillDisplayOrders } from './skills/skillOrdering';
import { guideHasSandboxGatingPayload, guideHasSkillScriptsPayload, isNotebookPayloadUpload, withSuggestedFilesContextOption } from './executablePayload';
import { MarkdownPreviewModal } from './MarkdownPreviewModal';
import { useRegisterTour } from '../../../tour/useRegisterTour';
import {
  normalizeReasoningEffortForModel,
  normalizeSamplingValueForModel,
} from '../../chat-model/reasoning';

// Helper function to convert byte array to base64 without stack overflow
// Using spread operator on large arrays causes "Maximum call stack size exceeded"
function bytesToBase64(bytes: number[]): string {
  const uint8Array = new Uint8Array(bytes);
  let binary = '';
  const chunkSize = 0x8000; // Process 32KB at a time to avoid stack overflow
  for (let i = 0; i < uint8Array.length; i += chunkSize) {
    const chunk = uint8Array.subarray(i, i + chunkSize);
    binary += String.fromCharCode.apply(null, chunk as unknown as number[]);
  }
  return btoa(binary);
}

interface FormData {
  name: string;
  description: string;
  instructions: string;
  homePageMarkdown: string; // Only used for guides
  modelId?: string;
  temperature?: number | null;
  topP?: number | null;
  reasoningEffort?: string;
  samplingOverrides: Record<string, number>;
  avatarData?: { bytes: number[]; contentType: string } | null;
  currentAvatarUrl?: string;
  selectedToolIds: string[];
  customTools: CustomToolDto[];
  contextOptions: ContextOptionDto[];
  authProviders: AuthProviderDto[]; // Only used for guides
  environmentVariables: EnvironmentVariableDto[];
  inheritedVariables: EnvironmentVariableDto[]; // guide default env, read-only in project mode
  existingFiles: FileDto[]; // Files already on the server
  newFiles: FileUploadDto[]; // New files to be uploaded
  skills: AssistantSkillDto[];
  pendingSkillUploads: AssistantSkillSaveDto[];
  toolAssignments: ToolAssignmentDto[];
  conversationStarters: string[];
  crewMemberIds: string[]; // Only used for guides
  sandboxWireApiConfig: SandboxWireApiConfigDto;
  maxToolCallsPerTurn?: number;
  crewMemberLimitById: Record<string, number | null | undefined>;
  crewMemberInvocationLimits: Record<string, number | undefined>;
  crewMemberExcludeTurnContext: Record<string, boolean>;
}

const defaultFormData: FormData = {
  name: '',
  description: '',
  instructions: '',
  homePageMarkdown: '',
  temperature: null,
  topP: null,
  reasoningEffort: undefined,
  samplingOverrides: {},
  selectedToolIds: [],
  customTools: [],
  contextOptions: [],
  authProviders: [],
  environmentVariables: [],
  inheritedVariables: [],
  existingFiles: [],
  newFiles: [],
  skills: [],
  pendingSkillUploads: [],
  toolAssignments: [],
  conversationStarters: [],
  crewMemberIds: [],
  sandboxWireApiConfig: {},
  crewMemberLimitById: {},
  crewMemberInvocationLimits: {},
  crewMemberExcludeTurnContext: {},
};

function normalizeFormValue<K extends keyof FormData>(key: K, value: FormData[K]): FormData[K] {
  if (key === 'reasoningEffort' && value === '') {
    return undefined as FormData[K];
  }
  return value;
}

function areFormValuesEqual<T>(left: T, right: T): boolean {
  if (Object.is(left, right)) {
    return true;
  }

  if (
    left !== null &&
    right !== null &&
    typeof left === 'object' &&
    typeof right === 'object'
  ) {
    return JSON.stringify(left) === JSON.stringify(right);
  }

  return false;
}

function buildSkillsSavePayload(
  skills: AssistantSkillDto[],
  pendingSkillUploads: AssistantSkillSaveDto[],
): AssistantSkillSaveDto[] | undefined {
  const saves = skills.map((skill) => {
    const pending = pendingSkillUploads.find((item) => item.name === skill.name);
    if (pending) {
      return {
        ...pending,
        enabled: skill.enabled,
        displayOrder: skill.displayOrder,
      };
    }

    return {
      ...toSkillSaveDto(skill),
      enabled: skill.enabled,
      displayOrder: skill.displayOrder,
    };
  });

  const extraPending = pendingSkillUploads.filter(
    (pending) => !skills.some((skill) => skill.name === pending.name),
  );

  const all = [...saves, ...extraPending];
  return all.length > 0 ? all : undefined;
}

function buildCrewMemberLimitsPayload(
  crewMemberIds: string[],
  limits: Record<string, number | undefined>,
  excludeTurnContext: Record<string, boolean>,
) {
  return crewMemberIds.map((assistantId) => ({
    assistantId,
    maxToolCallsPerInvocation: limits[assistantId] ?? null,
    excludeCurrentTurnToolContext: excludeTurnContext[assistantId] ?? false,
  }));
}

interface BaseEntityEditorProps {
  entityType: 'assistant' | 'guide';
  entityId?: string;
  /**
   * When omitted, the editor is in global (all-projects) mode: the environment
   * tab edits the guide's default environment (inherited by every project),
   * and usage covers all projects.
   */
  projectId?: string;
  /**
   * Team scope (P5/P6). When set, all guide/assistant/operations/markdown
   * calls go through api.teamGuides under /api/teams/{teamId}/..., the DTO
   * projectId field is omitted, and navigation uses the /teams/{teamId}/guides
   * routes. Team guides have no project-default environment inheritance, so
   * the environment tab edits the entity's own variables. Mutually exclusive
   * with projectId.
   */
  teamId?: string;
  /**
   * R4: the CURRENT project for the team-context environment scope control -
   * the choices are Team or this project, never a list of all team projects.
   */
  envProject?: { id: string; title: string } | null;
}

type GuideScope = { teamId?: string; projectId?: string };

function getGuideInScope(scope: GuideScope, entityId: string) {
  return scope.teamId
    ? api.teamGuides.guides.get(scope.teamId, entityId)
    : api.guides.guides.get(entityId, scope.projectId);
}

function getAssistantInScope(scope: GuideScope, entityId: string) {
  return scope.teamId
    ? api.teamGuides.assistants.get(scope.teamId, entityId)
    : api.guides.assistants.get(entityId, scope.projectId);
}

function createGuideInScope(scope: GuideScope, dto: CreateGuideDto) {
  return scope.teamId ? api.teamGuides.guides.create(scope.teamId, dto) : api.guides.guides.create(dto);
}

function createAssistantInScope(scope: GuideScope, dto: CreateAssistantDto) {
  return scope.teamId ? api.teamGuides.assistants.create(scope.teamId, dto) : api.guides.assistants.create(dto);
}

function updateGuideInScope(scope: GuideScope, entityId: string, dto: UpdateGuideDto) {
  return scope.teamId ? api.teamGuides.guides.update(scope.teamId, entityId, dto) : api.guides.guides.update(entityId, dto);
}

function updateAssistantInScope(scope: GuideScope, entityId: string, dto: UpdateAssistantDto) {
  return scope.teamId ? api.teamGuides.assistants.update(scope.teamId, entityId, dto) : api.guides.assistants.update(entityId, dto);
}

// R2: per-instance state (never module-level - a stale global leaked across editor
// sessions and misrouted team-owned rows into copy-to-team). A GLOBAL row edited in
// team context triggers copy-on-edit on save (R3): copy first, then the update lands
// on the copy id - one-way, the global row is never written.
function isGlobalRowInTeamContext(scope: GuideScope, loadedEntityOwnerTeamId: string | null | undefined) {
  return !!scope.teamId && loadedEntityOwnerTeamId === null;
}

function exportGuideInScope(scope: GuideScope, entityId: string) {
  return scope.teamId ? api.teamGuides.guides.export(scope.teamId, entityId) : api.guides.guides.export(entityId);
}

function guideBasePath(scope: GuideScope) {
  if (scope.teamId) return `/teams/${scope.teamId}/guides`;
  if (scope.projectId) return `/projects/${scope.projectId}/guides`;
  return '/guides';
}

// Team-context navigation back to the dashboard MUST carry ?projectId= (user ruling:
// the builder always has a project). Without it the dashboard falls back to the
// team's FIRST project, so back lands on the wrong project.
function guideListPath(scope: GuideScope, projectId?: string, tab?: string) {
  const base = guideBasePath(scope);
  const params = new URLSearchParams();
  if (scope.teamId && projectId) params.set('projectId', projectId);
  if (tab) params.set('tab', tab);
  const qs = params.toString();
  return qs ? `${base}?${qs}` : base;
}

export default function BaseEntityEditor({ entityType, entityId, projectId, teamId, envProject }: BaseEntityEditorProps) {
  // User ruling: the guide builder ALWAYS has a project in team context. The team
  // surface passes ?projectId= as a query param (GuidesDashboard), so when the route
  // carries no projectId the query param IS the project scope - every downstream
  // branch keys off this, never off a bare "no project" state.
  const [searchParamsForScope] = useSearchParams();
  const effectiveProjectId = projectId ?? (teamId ? (searchParamsForScope.get('projectId') ?? undefined) : undefined);
  const scope: GuideScope = { teamId, projectId: effectiveProjectId };
  // R2: owning scope of the LOADED entity (undefined = not loaded yet, null = global,
  // else the owning team). Per-instance state: unmount/remount resets it, and it is
  // refreshed from every details response - it can never go stale across sessions.
  const [loadedEntityOwnerTeamId, setLoadedEntityOwnerTeamId] = useState<string | null | undefined>(undefined);
  const navigate = useNavigate();
  const location = useLocation();
  const [searchParams, setSearchParams] = useSearchParams();
  const { showToast } = useToast();
  const showLoadError = useLoadErrorToast();
  const isEditing = !!entityId;
  const isGuide = entityType === 'guide';

  // R4 environment scope (team context only): undefined = not chosen yet,
  // { projectId: undefined } = the TEAM row, { projectId } = that project's override.
  // The environment editor shows and edits exactly this scope's variables; the
  // split-save in handleSave persists them after the definition save.
  const [envScope, setEnvScope] = useState<{ projectId?: string } | undefined>(undefined);
  // R4: the scope choices are the TEAM or THE CURRENT PROJECT only - never an
  // enumeration of the team's projects. envProject is supplied by the caller
  // (the project whose context the editor was opened from).
  const [envVariables, setEnvVariables] = useState<EnvironmentVariableDto[]>([]);

  // Load the selected scope's environment variables whenever the scope changes.
  useEffect(() => {
    if (!teamId || !isEditing || !entityId || envScope === undefined) return;
    let cancelled = false;
    (async () => {
      try {
        const vars = isGuide
          ? await api.teamGuides.guides.getEnvironment(teamId, entityId, envScope.projectId)
          : await api.teamGuides.assistants.getEnvironment(teamId, entityId, envScope.projectId);
        if (!cancelled) setEnvVariables(vars || []);
      } catch {
        if (!cancelled) setEnvVariables([]);
      }
    })();
    return () => { cancelled = true; };
  }, [teamId, entityId, isEditing, envScope, isGuide]);

  // Default the environment scope to the CURRENT PROJECT (user ruling: the builder
  // always has a project; the team layer is data only, never a "no project" state).
  useEffect(() => {
    if (teamId && isEditing && envScope === undefined) {
      setEnvScope({ projectId: effectiveProjectId });
    }
  }, [teamId, isEditing, envScope, effectiveProjectId]);

  // Persist active tab in URL for navigation stability
  const activeTab = (searchParams.get('tab') || 'general') as 'general' | 'configuration' | 'tools' | 'files' | 'skills' | 'environment' | 'crew' | 'auth';

  useEffect(() => {
    if (!isGuide && activeTab === 'skills') {
      setSearchParams({ tab: 'general' }, { replace: true });
    }
  }, [isGuide, activeTab, setSearchParams]);

  const [formData, setFormData] = useState<FormData>(defaultFormData);
  const [isDirty, setIsDirty] = useState(false);
  const [saving, setSaving] = useState(false);
  const [loading, setLoading] = useState(isEditing);
  const [catalogModels, setCatalogModels] = useState<ModelDto[]>([]);
  const [avatarBlobUrl, setAvatarBlobUrl] = useState<string | null>(null);
  const [showUnsavedDialog, setShowUnsavedDialog] = useState(false);
  const [hasValidationErrors, setHasValidationErrors] = useState(false);
  const [hasToolLimitErrors, setHasToolLimitErrors] = useState(false);
  const [showMarkdownPreview, setShowMarkdownPreview] = useState(false);
  const [previewFileId, setPreviewFileId] = useState<string | null>(null);
  const instructionsEditorRef = useRef<LexicalEditorRef>(null);
  const homePageEditorRef = useRef<LexicalEditorRef>(null);
  const instructionsListenerRegistered = useRef(false);
  const homePageListenerRegistered = useRef(false);
  const pollingIntervalRef = useRef<NodeJS.Timeout | null>(null);

  const payloadParams = useMemo(
    () => ({
      existingFiles: formData.existingFiles,
      newFiles: formData.newFiles,
      skills: formData.skills,
      pendingSkillUploads: formData.pendingSkillUploads,
    }),
    [formData.existingFiles, formData.newFiles, formData.skills, formData.pendingSkillUploads],
  );

  const requiresRunPython = useMemo(
    () => guideHasSkillScriptsPayload(payloadParams),
    [payloadParams],
  );

  const hasSandboxGatingPayload = useMemo(
    () => guideHasSandboxGatingPayload(payloadParams),
    [payloadParams],
  );
  
  // Register tours per active area
  useRegisterTour('guideBuilder.general', [
    {
      target: '[data-tour-id="guide.header.title"]',
      content: 'This is the Guide Builder. Use tabs to configure everything.',
      placement: 'bottom'
    },
    {
      target: '[data-tour-id="guide.tabs.general"]',
      content: 'General tab: name, description, avatar, instructions, homepage, starters, context.',
      placement: 'bottom',
      onHighlight: () => {
        const tab = document.querySelector('[data-tour-id="guide.tabs.general"]') as HTMLElement | null;
        tab?.click();
      }
    },
    {
      target: '[data-tour-id="guide.general.subtab.basic"]',
      content: 'Basic Info: set name, description, and avatar.',
      placement: 'bottom',
      onHighlight: () => {
        const basic = document.querySelector('[data-tour-id="guide.general.subtab.basic"]') as HTMLElement | null;
        basic?.click();
      }
    },
    {
      target: '[data-tour-id="guide.general.name.input"]',
      content: 'Enter a unique, descriptive name for the guide.',
      placement: 'right'
    },
    {
      target: '[data-tour-id="guide.general.description.editor"]',
      content: 'Describe purpose and key capabilities (1–2 sentences).',
      placement: 'right'
    },
    {
      target: '[data-tour-id="guide.general.subtab.instructions"]',
      content: 'Open the Instructions editor to define behavior.',
      placement: 'bottom',
      onHighlight: () => {
        const el = document.querySelector('[data-tour-id="guide.general.subtab.instructions"]') as HTMLElement | null;
        el?.click();
      }
    },
    {
      target: '[data-tour-id="guide.general.container"]',
      content: 'Write clear, structured instructions. Include delegation guidance if using a crew.',
      placement: 'right',
      spotlightPadding: 10,
      popoverOffset: 12,
      onHighlight: () => {
        const toolbar = document.querySelector('[data-tour-id="guide.content.instructions.toolbar"]') as HTMLElement | null;
        if (toolbar) toolbar.style.zIndex = '10001';
      },
      onDeselect: () => {
        const toolbar = document.querySelector('[data-tour-id="guide.content.instructions.toolbar"]') as HTMLElement | null;
        if (toolbar) toolbar.style.zIndex = '';
      }
    },
    {
      target: '[data-tour-id="guide.content.instructions.toolbar"]',
      content: 'Use the toolbar for headings, lists, quotes, code, media, and more.',
      placement: 'bottom',
      onHighlight: () => {
        const toolbar = document.querySelector('[data-tour-id="guide.content.instructions.toolbar"]') as HTMLElement | null;
        if (toolbar) toolbar.style.zIndex = '10001';
      },
      onDeselect: () => {
        const toolbar = document.querySelector('[data-tour-id="guide.content.instructions.toolbar"]') as HTMLElement | null;
        if (toolbar) toolbar.style.zIndex = '';
      }
    },
    {
      target: '[data-tour-id="guide.content.instructions.toolbar.sourceToggle"]',
      content: 'Toggle Markdown source mode to edit raw instructions.',
      placement: 'bottom',
      onHighlight: () => {
        const toggle = document.querySelector('[data-tour-id="guide.content.instructions.toolbar.sourceToggle"]') as HTMLElement | null;
        toggle?.click();
      }
    },
    {
      target: '[data-tour-id="guide.content.instructions.source"]',
      content: 'Source mode: edit plain markdown. Toggle again to return to WYSIWYG.',
      placement: 'right'
    },
    {
      target: '[data-tour-id="guide.content.instructions.toolbar.sourceToggle"]',
      content: 'Return to WYSIWYG mode.',
      placement: 'bottom',
      onHighlight: () => {
        const toggle = document.querySelector('[data-tour-id="guide.content.instructions.toolbar.sourceToggle"]') as HTMLElement | null;
        toggle?.click();
      }
    },
    {
      target: '[data-tour-id="guide.general.subtab.homepage"]',
      content: 'Open the Home Page editor to craft the guide\'s landing page.',
      placement: 'bottom',
      onHighlight: () => {
        const el = document.querySelector('[data-tour-id="guide.general.subtab.homepage"]') as HTMLElement | null;
        el?.click();
      }
    },
    {
      target: '[data-tour-id="guide.general.container"]',
      content: 'Use the Home Page to introduce capabilities and provide tips.',
      placement: 'right',
      spotlightPadding: 10,
      popoverOffset: 12
    },
    {
      target: '[data-tour-id="guide.general.container"]',
      content: 'Add concise, actionable Conversation Starters (3–5).',
      placement: 'right',
      spotlightPadding: 10,
      popoverOffset: 12,
      onHighlight: () => {
        const startersTab = document.querySelector('[data-tour-id="guide.general.subtab.starters"]') as HTMLElement | null;
        startersTab?.click();
      }
    },
    {
      target: '[data-tour-id="guide.general.container"]',
      content: 'Context Options: add key/value pairs; blanks enable “Set Context Options.”',
      placement: 'right',
      spotlightPadding: 10,
      popoverOffset: 12,
      onHighlight: () => {
        const tab = document.querySelector('[data-tour-id="guide.general.subtab.context"]') as HTMLElement | null;
        tab?.click();
      }
    }
  ]);

  useRegisterTour('guideBuilder.configuration', [
    {
      target: '[data-tour-id="guide.tabs.configuration"]',
      content: 'Configuration: select model and tune parameters.',
      placement: 'bottom'
    },
    {
      target: '[data-tour-id="guide.config.model.select"]',
      content: 'Pick the AI model. Choose based on cost/quality and task.',
      placement: 'right'
    },
    {
      target: '[data-tour-id="guide.config.temperature.input"]',
      content: 'Temperature controls creativity (lower = focused, higher = creative).',
      placement: 'bottom'
    },
    {
      target: '[data-tour-id="guide.config.topP.input"]',
      content: 'Top P controls diversity. Usually keep near 1.0.',
      placement: 'bottom'
    },
    {
      target: '[data-tour-id="guide.config.reasoningEffort.select"]',
      content: 'Set the model-supported reasoning choice.',
      placement: 'right'
    }
  ]);

  useRegisterTour('guideBuilder.tools', [
    {
      target: '[data-tour-id="guide.tabs.tools"]',
      content: 'Tools: enable globals or add custom tool sources.',
      placement: 'bottom'
    },
    {
      target: '[data-tour-id="guide.tools.subtab.global"]',
      content: 'Global tools: enable only what this guide needs.',
      placement: 'bottom',
      onHighlight: () => {
        const el = document.querySelector('[data-tour-id=\'guide.tools.subtab.global\']') as HTMLElement | null;
        el?.click();
      }
    },
    {
      target: '[data-tour-id="guide.tools.global.section"]',
      content: 'Some tools are auto-required when context options are blank.',
      placement: 'right'
    },
    {
      target: '[data-tour-id="guide.tools.subtab.connectors"]',
      content: 'Tool Sources: configure web APIs, client actions, sandbox modules, and operations.',
      placement: 'bottom',
      onHighlight: () => {
        const el = document.querySelector('[data-tour-id=\'guide.tools.subtab.connectors\']') as HTMLElement | null;
        el?.click();
      }
    },
    {
      target: '[data-tour-id="guide.tools.openapi.addSchema"]',
      content: 'Add an OpenAPI schema to create a connector.',
      placement: 'left'
    },
    {
      target: '[data-tour-id="guide.tools.openapi.addOperation"]',
      content: 'Add operations. New ones save to schema until you save the guide.',
      placement: 'left'
    },
    {
      target: '[data-tour-id="guide.tools.openapi.operationEditor.header"]',
      content: 'Edit or create an operation. Validate JSON, preview tool, then save.',
      placement: 'bottom',
      onHighlight: () => {
        const header = document.querySelector('[data-tour-id="guide.tools.openapi.operationEditor.header"]');
        if (!header) {
          const addBtn = document.querySelector('[data-tour-id="guide.tools.openapi.addOperation"]') as HTMLElement | null;
          addBtn?.click();
        }
      },
      onDeselect: () => {
        const close = document.querySelector('[data-tour-id="guide.tools.openapi.operationEditor.close"]') as HTMLElement | null;
        close?.click();
      }
    }
  ]);

  useRegisterTour('guideBuilder.files', [
    {
      target: '[data-tour-id="guide.tabs.files"]',
      content: 'Files: attach knowledge and notebook assets.',
      placement: 'bottom'
    },
    {
      target: '[data-tour-id="guide.files.vectorStores.upload"]',
      content: 'Upload reference files (indexed for semantic search).',
      placement: 'right'
    },
    {
      target: '[data-tour-id="guide.files.codeInterpreter.upload"]',
      content: 'Upload notebook files used during execution.',
      placement: 'right'
    }
  ]);

  useRegisterTour('guideBuilder.crew', [
    {
      target: '[data-tour-id="guide.tabs.crew"]',
      content: 'Crew: add assistants and order them for delegation.',
      placement: 'bottom'
    },
    {
      target: '[data-tour-id="guide.crew.available.list"]',
      content: 'Pick assistants to add. Use search to filter.',
      placement: 'right'
    },
    {
      target: '[data-tour-id="guide.crew.add"]',
      content: 'Add selected assistant to the crew.',
      placement: 'left'
    },
    {
      target: '[data-tour-id="guide.crew.selected.list"]',
      content: 'Selected members. Drag or use arrows to reorder.',
      placement: 'left'
    },
    {
      target: '[data-tour-id="guide.crew.reorder.up"]',
      content: 'Adjust order to match workflow sequence.',
      placement: 'right'
    },
    {
      target: '[data-tour-id="guide.crew.remove"]',
      content: 'Remove a member if not needed.',
      placement: 'left'
    }
  ]);

  const setActiveTab = useCallback((tab: 'general' | 'configuration' | 'tools' | 'files' | 'skills' | 'environment' | 'crew' | 'auth') => {
    setSearchParams((prev) => {
      const newParams = new URLSearchParams(prev);
      newParams.set('tab', tab);
      return newParams;
    });
  }, [setSearchParams]);

  // Load entity if editing
  useEffect(() => {
    if (entityId) {
      loadEntity(entityId);
    }
  }, [entityId]);

  useEffect(() => {
    const loadModelCatalog = async () => {
      try {
        const models = await api.guides.catalogs.models();
        setCatalogModels(models);
      } catch (error) {
        console.error('Failed to load model catalog:', error);
        showLoadError('BaseEntityEditor:modelCatalog', "Couldn't load model catalog", error);
      }
    };

    loadModelCatalog();
  }, []);

  // Poll for file markdown extraction status updates
  // Only polls when on the Files tab - checks for processing files inside the interval
  useEffect(() => {
    if (!entityId || !isEditing || activeTab !== 'files') {
      if (pollingIntervalRef.current) {
        clearInterval(pollingIntervalRef.current);
        pollingIntervalRef.current = null;
      }
      return;
    }

    const intervalId = setInterval(async () => {
      try {
        const data = isGuide
          ? await getGuideInScope(scope, entityId)
          : await getAssistantInScope(scope, entityId);

        // Check if any files are being processed
        const hasProcessingFiles = (data.files || []).some(
          (file: any) =>
            file.folderKind === 'VectorStore' &&
            file.markdownShadow &&
            (file.markdownShadow.status === 'Pending' || file.markdownShadow.status === 'Processing')
        );

        // Only update if there are processing files AND files actually changed
        if (hasProcessingFiles) {
          setFormData((prev) => {
            const oldFiles = JSON.stringify(prev.existingFiles);
            const newFiles = JSON.stringify(data.files || []);
            if (oldFiles !== newFiles) {
              return { ...prev, existingFiles: data.files || [] };
            }
            return prev;
          });
        }
      } catch (error) {
        console.error('Failed to poll file status:', error);
      }
    }, 5000); // 5 seconds to reduce API spam

    pollingIntervalRef.current = intervalId;

    // Cleanup on unmount or when tab/entity changes
    return () => {
      if (intervalId) {
        clearInterval(intervalId);
      }
    };
  }, [entityId, isEditing, isGuide, activeTab]);

  // Unsaved changes warning
  useEffect(() => {
    const handler = (e: BeforeUnloadEvent) => {
      if (isDirty) {
        e.preventDefault();
        e.returnValue = '';
      }
    };
    window.addEventListener('beforeunload', handler);
    return () => window.removeEventListener('beforeunload', handler);
  }, [isDirty]);

  useEffect(() => {
    if (isEditing) {
      return;
    }

    const state = location.state as {
      fromSkills?: {
        name: string;
        description: string;
        instructions: string;
        toolIds: string[];
        skills: AssistantSkillSaveDto[];
        files: FileUploadDto[];
      };
    } | null;

    if (!state?.fromSkills) {
      return;
    }

    const fromSkills = state.fromSkills;
    setFormData((prev) => ({
      ...prev,
      name: fromSkills.name,
      description: fromSkills.description,
      instructions: fromSkills.instructions,
      selectedToolIds: fromSkills.toolIds,
      pendingSkillUploads: fromSkills.skills,
      newFiles: fromSkills.files,
      skills: fromSkills.skills.map((skill) => ({
        name: skill.name,
        description: skill.description,
        enabled: skill.enabled,
        displayOrder: skill.displayOrder,
        source: skill.source,
        requiresToolsets: [],
        requiresTools: [],
        fallbackForToolsets: [],
        fallbackForTools: [],
        files: (skill.filesToAdd ?? []).map((file, index) => ({
          id: `pending-${skill.name}-${index}`,
          folderKind: file.folderKind,
          relativePath: file.relativePath,
          created: new Date().toISOString(),
        })),
      })),
    }));
    setIsDirty(true);
  }, [isEditing, location.state]);

  /**
   * A store install writes its files server-side and returns the resulting skill with real file
   * ids. Merging that DTO into formData.skills is what makes the next Save keep it: the guide save
   * builds each skill's keep set from skill.files (toSkillSaveDto -> fileIdsToKeep), so the
   * server-written rows are named and survive pruning. formData.existingFiles is deliberately NOT
   * touched — the guide detail endpoint fills it with non-skill files only (GuidesService
   * nonSkillFiles), so adding skill rows there would put them in the non-skill keep set instead.
   */
  const handleSkillInstalled = (installed: AssistantSkillDto) => {
    setFormData((prev) => ({
      ...prev,
      skills: [
        ...prev.skills.filter((skill) => skill.name !== installed.name),
        installed,
      ],
      // Any draft staging for the same name is now superseded by the server-written package.
      pendingSkillUploads: prev.pendingSkillUploads.filter(
        (upload) => upload.name !== installed.name,
      ),
    }));
  };

  const loadEntity = async (id: string) => {
    try {
      if (isGuide) {
        const data: GuideDetailsDto = await getGuideInScope(scope, id);
        setLoadedEntityOwnerTeamId(data.guide.ownerTeamId ?? null);
        
        setFormData({
          name: data.guide.name,
          description: data.guide.description,
          instructions: data.instructions || '',
          homePageMarkdown: data.homePageMarkdown || '',
          modelId: data.guide.modelId,
          temperature: data.temperature ?? null,
          topP: data.topP ?? null,
          reasoningEffort: data.reasoningEffort,
          currentAvatarUrl: data.guide.avatarUrl,
          selectedToolIds: data.tools.filter((t) => !t.isCustom).map((t) => t.toolId),
          customTools: data.customTools,
          contextOptions: data.contextOptions,
          authProviders: data.authProviders || [],
          // Global mode: the form edits the guide default environment (inherited by
          // every project). Project mode: the form edits the project override and the
          // default is shown read-only via inheritedVariables.
          environmentVariables: teamId
            ? data.environmentVariables || []
            : projectId
              ? data.environmentVariables || []
              : data.defaultEnvironmentVariables || [],
          inheritedVariables: teamId || !projectId
            ? []
            : data.defaultEnvironmentVariables || [],
          existingFiles: data.files || [],
          newFiles: [],
          skills: reindexSkillDisplayOrders(data.skills || []),
          pendingSkillUploads: [],
          toolAssignments: data.tools,
          conversationStarters: data.conversationStarters.map((cs) => cs.prompt),
          crewMemberIds: data.crews.flatMap((crew) => crew.members.map((m) => m.assistantId)),
          samplingOverrides: {},
          sandboxWireApiConfig: data.sandboxWireApiConfig ?? {},
          maxToolCallsPerTurn: data.maxToolCallsPerTurn ?? undefined,
          crewMemberLimitById: Object.fromEntries(
            data.crews
              .flatMap((crew) => crew.members)
              .map((member) => [member.assistantId, member.maxToolCallsPerTurn ?? null]),
          ),
          crewMemberInvocationLimits: Object.fromEntries(
            data.crews
              .flatMap((crew) => crew.members)
              .map((member) => [member.assistantId, member.maxToolCallsPerInvocation ?? undefined]),
          ),
          crewMemberExcludeTurnContext: Object.fromEntries(
            data.crews
              .flatMap((crew) => crew.members)
              .map((member) => [member.assistantId, member.excludeCurrentTurnToolContext ?? false]),
          ),
        });

        if (data.guide.avatarUrl) {
          loadAvatar(data.guide.avatarUrl);
        }
      } else {
        const data: AssistantDetailsDto = await getAssistantInScope(scope, id);
        setLoadedEntityOwnerTeamId(data.assistant.ownerTeamId ?? null);
        
        setFormData({
          name: data.assistant.name,
          description: data.assistant.description,
          instructions: data.instructions || '',
          homePageMarkdown: '',
          modelId: data.assistant.modelId,
          temperature: data.temperature ?? null,
          topP: data.topP ?? null,
          reasoningEffort: data.reasoningEffort,
          samplingOverrides: {},
          currentAvatarUrl: data.assistant.avatarUrl,
          selectedToolIds: data.tools.filter((t) => !t.isCustom).map((t) => t.toolId),
          customTools: data.customTools,
          contextOptions: data.contextOptions,
          authProviders: [],
          environmentVariables: teamId
            ? data.environmentVariables || []
            : projectId
              ? data.environmentVariables || []
              : data.defaultEnvironmentVariables || [],
          inheritedVariables: teamId || !projectId
            ? []
            : data.defaultEnvironmentVariables || [],
          existingFiles: data.files || [],
          newFiles: [],
          skills: reindexSkillDisplayOrders(data.skills || []),
          pendingSkillUploads: [],
          toolAssignments: data.tools,
          conversationStarters: data.conversationStarters.map((cs) => cs.prompt),
          crewMemberIds: [],
          sandboxWireApiConfig: {},
          maxToolCallsPerTurn: data.maxToolCallsPerTurn ?? undefined,
          crewMemberLimitById: {},
          crewMemberInvocationLimits: {},
          crewMemberExcludeTurnContext: {},
        });

        if (data.assistant.avatarUrl) {
          loadAvatar(data.assistant.avatarUrl);
        }
      }
    } catch (error: any) {
      showToast({ type: 'error', title: `Failed to load ${entityType}`, message: error.message });
      navigate(guideListPath(scope, effectiveProjectId));
    } finally {
      setLoading(false);
    }
  };

  const loadAvatar = async (avatarUrl: string) => {
    try {
      if (avatarUrl.startsWith('http://') || avatarUrl.startsWith('https://')) {
        setAvatarBlobUrl(avatarUrl);
        return;
      }

      const apiOrigin = getApiOrigin();
      const fullUrl = `${apiOrigin}${avatarUrl}`;
      const result = await api.utils.getAuthenticatedUrl(fullUrl);
      setAvatarBlobUrl(result.objectUrl);
    } catch (error) {
      console.warn(`Failed to load ${entityType} avatar:`, error);
    }
  };

  // Cleanup blob URL on unmount
  useEffect(() => {
    return () => {
      if (avatarBlobUrl && avatarBlobUrl.startsWith('blob:')) {
        URL.revokeObjectURL(avatarBlobUrl);
      }
    };
  }, [avatarBlobUrl]);

  const handleSave = async () => {

    // Validation
    if (!formData.name.trim()) {
      showToast({ type: 'error', title: 'Validation Error', message: `${isGuide ? 'Guide' : 'Assistant'} name is required` });
      return;
    }
    if (!formData.description.trim()) {
      showToast({ type: 'error', title: 'Validation Error', message: `${isGuide ? 'Guide' : 'Assistant'} description is required` });
      return;
    }
    if (hasValidationErrors) {
      showToast({ type: 'error', title: 'Validation Error', message: 'Please fix all OpenAPI schema validation errors before saving' });
      return;
    }
    if (hasToolLimitErrors) {
      showToast({ type: 'error', title: 'Validation Error', message: 'Please fix tool execution limit values before saving' });
      return;
    }

    // Normalize and filter context options (trim stray whitespace from paste/autocomplete)
    const contextOptionsToSave = formData.contextOptions
      .map((opt) => ({
        key: opt.key.trim(),
        value: (opt.value ?? '').trim(),
      }))
      .filter((opt) => opt.key !== '' || opt.value !== '');
    const hasInvalidContextOptions = contextOptionsToSave.some(opt => opt.key === '');
    if (hasInvalidContextOptions) {
      showToast({ type: 'error', title: 'Validation Error', message: 'All context options must have a key' });
      return;
    }

    // Get latest markdown from Lexical editors
    const instructions = instructionsEditorRef.current?.getValue() || formData.instructions;
    const homePageMarkdown = isGuide ? (homePageEditorRef.current?.getValue() || formData.homePageMarkdown) : undefined;
    const selectedModel = catalogModels.find((model) => model.modelId === formData.modelId);
    const reasoningEffortToSave = normalizeReasoningEffortForModel(selectedModel, formData.reasoningEffort);
    const temperatureToSave = normalizeSamplingValueForModel(selectedModel, 'temperature', formData.temperature);
    const topPToSave = normalizeSamplingValueForModel(selectedModel, 'top_p', formData.topP);

    // Validate runtime compatibility before saving
    try {
      const members = [
        {
          role: isGuide ? 'guide' : 'assistant',
          entityId: entityId,
          displayName: formData.name,
          modelId: formData.modelId || undefined
        }
      ];

      if (isGuide && formData.crewMemberIds.length > 0) {
        // We don't have full assistant details here, so we just send the IDs
        // The backend will fetch the models for these assistants
        members.push(...formData.crewMemberIds.map(id => ({
          role: 'assistant',
          entityId: id,
          displayName: 'Crew Member',
          modelId: undefined // Let backend resolve
        })));
      }

      const validation = await api.guides.guides.validateRuntime({ members });
      if (!validation.isValid) {
        showToast({ 
          type: 'error', 
          title: 'Runtime Compatibility Error', 
          message: validation.conflicts.join(' ') 
        });
        return;
      }
    } catch (error: any) {
      console.error('Failed to validate runtime compatibility:', error);
      showLoadError('BaseEntityEditor:runtimeCompatibility', "Couldn't load runtime compatibility", error);
      // Continue with save if validation call fails, backend will re-validate anyway
    }

    // Determine what to send for files using new incremental API:
    // - fileIdsToKeep: IDs of existing files to keep
    // - filesToAdd: New files to upload with contentBytes
    // - Files not in fileIdsToKeep will be deleted
    const fileIdsToKeep = formData.existingFiles.map(f => f.id);
    const filesToAdd = formData.newFiles.length > 0 ? formData.newFiles : undefined;
    const normalizedSkills = reindexSkillDisplayOrders(formData.skills);
    const skillsToSave = buildSkillsSavePayload(normalizedSkills, formData.pendingSkillUploads);

    const samplingParametersJson =
      Object.keys(formData.samplingOverrides).length > 0
        ? JSON.stringify(formData.samplingOverrides)
        : undefined;

    setSaving(true);
    try {
      if (isEditing && entityId) {
        // R3 copy-on-edit: a GLOBAL row saved from team context is copied into the
        // team first (same name, one-way); the update then lands on the copy. A 409
        // means a team copy already exists - navigate the user to it.
        let effectiveId = entityId;
        if (isGlobalRowInTeamContext(scope, loadedEntityOwnerTeamId)) {
          try {
            const copy = isGuide
              ? await api.teamGuides.guides.copyToTeam(scope.teamId!, entityId)
              : await api.teamGuides.assistants.copyToTeam(scope.teamId!, entityId);
            effectiveId = copy.id;
            setLoadedEntityOwnerTeamId(copy.ownerTeamId ?? scope.teamId);
            showToast({ type: 'success', title: 'Saved to team', message: 'A team copy of this global ' + entityType + ' was created; the global is unchanged.' });
          } catch (copyError: any) {
            if (copyError?.status === 409) {
              // The server redirects onto the existing team copy now (no dead-end);
              // a 409 here means a same-named row exists that is NOT this guide's
              // copy (e.g. an unrelated assistant). Surface it and stop - the save
              // must not silently land on a foreign row.
              showToast({ type: 'error', title: 'Team copy already exists', message: copyError.message || 'A guide or assistant with this name already exists in the team.' });
              navigate(guideListPath(scope, effectiveProjectId));
              return;
            }
            showToast({ type: 'error', title: `Failed to save ${entityType}`, message: copyError.message });
            return;
          }
        }

        // Update existing entity
        if (isGuide) {
          const updateDto: UpdateGuideDto = {
            ...(projectId ? { projectId } : {}),
            name: formData.name,
            description: formData.description,
            instructions,
            homePageMarkdown,
            modelId: formData.modelId || undefined,
            temperature: temperatureToSave,
            topP: topPToSave,
            reasoningEffort: reasoningEffortToSave,
            samplingParametersJson,
            avatarImageBytes:
              formData.avatarData?.bytes && Array.isArray(formData.avatarData.bytes) && formData.avatarData.bytes.length > 0
                ? bytesToBase64(formData.avatarData.bytes)
                : formData.avatarData === null
                ? ''
                : undefined,
            avatarContentType: formData.avatarData?.contentType,
            toolIds: formData.selectedToolIds,
            customTools: formData.customTools,
            contextOptions: contextOptionsToSave,
            authProviders: formData.authProviders,
            // C1: team-context definition saves omit environment entirely; the env
            // is saved separately at the chosen scope (Team or Project) after save.
            // Keys on the env split (team context + a chosen env scope), never on
            // "no project" - the builder always has a project (user ruling).
            environmentVariables: scope.teamId && envScope !== undefined ? undefined : formData.environmentVariables,
            fileIdsToKeep,
            filesToAdd,
            skills: skillsToSave ?? [],
            conversationStarters: formData.conversationStarters,
            crewMemberIds: formData.crewMemberIds,
            sandboxWireApiConfig: formData.sandboxWireApiConfig,
            maxToolCallsPerTurn: formData.maxToolCallsPerTurn ?? null,
            crewMemberLimits: buildCrewMemberLimitsPayload(
              formData.crewMemberIds,
              formData.crewMemberInvocationLimits,
              formData.crewMemberExcludeTurnContext,
            ),
          };

          await updateGuideInScope(scope, effectiveId, updateDto);
          showToast({ type: 'success', title: 'Guide updated successfully' });
          updateForm({ skills: normalizedSkills, pendingSkillUploads: [] });
        } else {
          const updateDto: UpdateAssistantDto = {
            ...(projectId ? { projectId } : {}),
            name: formData.name,
            description: formData.description,
            instructions,
            modelId: formData.modelId || undefined,
            temperature: temperatureToSave,
            topP: topPToSave,
            reasoningEffort: reasoningEffortToSave,
            samplingParametersJson,
            avatarImageBytes:
              formData.avatarData?.bytes && Array.isArray(formData.avatarData.bytes) && formData.avatarData.bytes.length > 0
                ? bytesToBase64(formData.avatarData.bytes)
                : formData.avatarData === null
                ? ''
                : undefined,
            avatarContentType: formData.avatarData?.contentType,
            toolIds: formData.selectedToolIds,
            customTools: formData.customTools,
            contextOptions: contextOptionsToSave,
            fileIdsToKeep,
            filesToAdd,
            skills: isGuide ? skillsToSave : undefined,
            conversationStarters: formData.conversationStarters,
            maxToolCallsPerTurn: formData.maxToolCallsPerTurn ?? null,
          };

          await updateAssistantInScope(scope, effectiveId, updateDto);
          showToast({ type: 'success', title: 'Assistant updated successfully' });
        }

        // C1 split-save: in team context the definition save above carries NO
        // environment (the DTO env fields are omitted) - the environment is saved
        // separately at the chosen scope AFTER the definition, so a failed env
        // save leaves the env untouched and surfaces the error.
        if (scope.teamId && envScope !== undefined) {
          try {
            if (isGuide) {
              await api.teamGuides.guides.saveEnvironment(scope.teamId, effectiveId, envScope.projectId, envVariables);
            } else {
              await api.teamGuides.assistants.saveEnvironment(scope.teamId, effectiveId, envScope.projectId, envVariables);
            }
          } catch (envError: any) {
            showToast({ type: 'error', title: 'Environment save failed', message: envError.message || 'The definition was saved; the environment was left untouched.' });
          }
        }

        // Reload the entity to get updated data and cache-busted avatar
        await loadEntity(effectiveId);
      } else {
        // Create new entity
        if (isGuide) {
          const createDto: CreateGuideDto = {
            ...(projectId ? { projectId } : {}),
            name: formData.name,
            description: formData.description,
            instructions,
            homePageMarkdown,
            modelId: formData.modelId || undefined,
            temperature: temperatureToSave,
            topP: topPToSave,
            reasoningEffort: reasoningEffortToSave,
            samplingParametersJson,
            avatarImageBytes:
              formData.avatarData?.bytes && Array.isArray(formData.avatarData.bytes) && formData.avatarData.bytes.length > 0
                ? bytesToBase64(formData.avatarData.bytes)
                : formData.avatarData === null
                ? ''
                : undefined,
            avatarContentType: formData.avatarData?.contentType,
            toolIds: formData.selectedToolIds,
            customTools: formData.customTools,
            contextOptions: contextOptionsToSave,
            authProviders: formData.authProviders,
            environmentVariables: formData.environmentVariables,
            files: formData.newFiles.length > 0 ? formData.newFiles : undefined,
            skills: skillsToSave,
            conversationStarters: formData.conversationStarters,
            crewMemberIds: formData.crewMemberIds,
            sandboxWireApiConfig: formData.sandboxWireApiConfig,
            maxToolCallsPerTurn: formData.maxToolCallsPerTurn ?? null,
            crewMemberLimits: buildCrewMemberLimitsPayload(
              formData.crewMemberIds,
              formData.crewMemberInvocationLimits,
              formData.crewMemberExcludeTurnContext,
            ),
          };

          const newGuide = await createGuideInScope(scope, createDto);
          showToast({ type: 'success', title: 'Guide created successfully' });
          navigate(`${guideBasePath(scope)}/guide/${newGuide.id}`);
          return;
        } else {
          const createDto: CreateAssistantDto = {
            ...(projectId ? { projectId } : {}),
            name: formData.name,
            description: formData.description,
            instructions,
            modelId: formData.modelId || undefined,
            temperature: temperatureToSave,
            topP: topPToSave,
            reasoningEffort: reasoningEffortToSave,
            samplingParametersJson,
            avatarImageBytes:
              formData.avatarData?.bytes && Array.isArray(formData.avatarData.bytes) && formData.avatarData.bytes.length > 0
                ? bytesToBase64(formData.avatarData.bytes)
                : formData.avatarData === null
                ? ''
                : undefined,
            avatarContentType: formData.avatarData?.contentType,
            toolIds: formData.selectedToolIds,
            customTools: formData.customTools,
            contextOptions: contextOptionsToSave,
            files: formData.newFiles.length > 0 ? formData.newFiles : undefined,
            conversationStarters: formData.conversationStarters,
            maxToolCallsPerTurn: formData.maxToolCallsPerTurn ?? null,
          };

          const newAssistant = await createAssistantInScope(scope, createDto);
          showToast({ type: 'success', title: 'Assistant created successfully' });
          navigate(`${guideBasePath(scope)}/assistant/${newAssistant.id}`);
          return;
        }
      }

      setIsDirty(false);
    } catch (error: any) {
      showToast({ type: 'error', title: `Failed to save ${entityType}`, message: error.message });
    } finally {
      setSaving(false);
    }
  };

  const handleCancel = () => {
    if (isDirty) {
      setShowUnsavedDialog(true);
    } else {
      // Navigate to the appropriate tab based on entity type
      const tab = isGuide ? 'guides' : 'assistants';
      navigate(guideListPath(scope, effectiveProjectId, tab));
    }
  };

  const handleConfirmLeave = () => {
    setShowUnsavedDialog(false);
    setIsDirty(false);
    // Navigate to the appropriate tab based on entity type
    const tab = isGuide ? 'guides' : 'assistants';
    navigate(guideListPath(scope, effectiveProjectId, tab));
  };

  const handleExport = async () => {
    if (!isGuide || !entityId) return;

    try {
      const blob = await exportGuideInScope(scope, entityId);
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = `guide-${formData.name.replace(/\s+/g, '-')}-${Date.now()}.zip`;
      a.click();
      URL.revokeObjectURL(url);
      showToast({ type: 'success', title: 'Guide exported successfully' });
    } catch (error: any) {
      showToast({ type: 'error', title: 'Failed to export guide', message: error.message });
    }
  };

  const updateForm = useCallback((updates: Partial<FormData>) => {
    const updateKeys = Object.keys(updates) as (keyof FormData)[];
    let hasChanges = false;

    for (const key of updateKeys) {
      const currentValue = formData[key];
      const nextValue = normalizeFormValue(
        key,
        updates[key] as FormData[typeof key]
      ) as FormData[typeof key];
      if (!areFormValuesEqual(currentValue, nextValue)) {
        hasChanges = true;
        break;
      }
    }

    if (!hasChanges) {
      return;
    }

    setFormData((prev) => {
      const next = { ...prev };
      for (const key of updateKeys) {
        (next as any)[key] = normalizeFormValue(
          key,
          updates[key] as FormData[typeof key]
        );
      }
      return next;
    });
    setIsDirty(true);
  }, [formData]);

  const handleCrewMemberInvocationLimitChange = useCallback(
    (assistantId: string, maxToolCallsPerInvocation: number | undefined) => {
      setFormData((prev) => {
        const crewMemberInvocationLimits = {
          ...prev.crewMemberInvocationLimits,
          [assistantId]: maxToolCallsPerInvocation,
        };
        if (areFormValuesEqual(prev.crewMemberInvocationLimits, crewMemberInvocationLimits)) {
          return prev;
        }
        return {
          ...prev,
          crewMemberInvocationLimits,
        };
      });
      setIsDirty(true);
    },
    [],
  );

  const handleCrewMemberExcludeTurnContextChange = useCallback(
    (assistantId: string, excludeCurrentTurnToolContext: boolean) => {
      setFormData((prev) => {
        const crewMemberExcludeTurnContext = {
          ...prev.crewMemberExcludeTurnContext,
          [assistantId]: excludeCurrentTurnToolContext,
        };
        if (areFormValuesEqual(prev.crewMemberExcludeTurnContext, crewMemberExcludeTurnContext)) {
          return prev;
        }
        return {
          ...prev,
          crewMemberExcludeTurnContext,
        };
      });
      setIsDirty(true);
    },
    [],
  );

  const handlePreviewMarkdown = useCallback((fileId: string) => {
    setPreviewFileId(fileId);
    setShowMarkdownPreview(true);
  }, []);

  const handleDownloadFile = useCallback(async (fileId: string, fileName: string) => {
    if (!entityId) return;
    
    try {
      const url = teamId
        ? `${API_BASE_URL}/teams/${encodeURIComponent(teamId)}/assistants/${entityId}/files/${fileId}/download`
        : `${API_BASE_URL}/assistants/${entityId}/files/${fileId}/download`;
      const response = await fetch(url);

      if (!response.ok) {
        throw new Error('Failed to download file');
      }

      const blob = await response.blob();
      const blobUrl = window.URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = blobUrl;
      link.download = fileName;
      document.body.appendChild(link);
      link.click();
      document.body.removeChild(link);
      window.URL.revokeObjectURL(blobUrl);
      
      showToast({ type: 'success', title: 'File downloaded successfully' });
    } catch (error) {
      console.error('Failed to download file:', error);
      showToast({ type: 'error', title: 'Failed to download file' });
    }
  }, [entityId, teamId, showToast]);

  useEffect(() => {
    if (!formData.modelId || catalogModels.length === 0) {
      return;
    }

    const model = catalogModels.find((catalogModel) => catalogModel.modelId === formData.modelId);
    const normalizedReasoningEffort = normalizeReasoningEffortForModel(model, formData.reasoningEffort);

    if (normalizedReasoningEffort !== formData.reasoningEffort) {
      setFormData((prev) => ({ ...prev, reasoningEffort: normalizedReasoningEffort }));
    }
  }, [catalogModels, formData.modelId, formData.reasoningEffort]);

  const handleModelChange = useCallback((newModelId?: string, selectedModel?: ModelDto) => {
    const normalizedModelId = newModelId;
    const model = selectedModel
      ?? catalogModels.find((catalogModel) => catalogModel.modelId === normalizedModelId);
    const normalizedReasoningEffort = normalizeReasoningEffortForModel(model, formData.reasoningEffort);
    updateForm({
      modelId: normalizedModelId,
      reasoningEffort: normalizedReasoningEffort
    });
  }, [catalogModels, formData.reasoningEffort, updateForm]);

  if (loading) {
    return (
      <div className="h-screen flex items-center justify-center bg-gray-50">
        <LoadingSpinner />
      </div>
    );
  }

  return (
    <div className="h-screen flex flex-col bg-gray-50">
      <EditorHeader
        isEditing={isEditing}
        saving={saving}
        showExport={isGuide}
        entityType={entityType}
        entityName={formData.name}
        hasValidationErrors={hasValidationErrors}
        onCancel={handleCancel}
        onSave={handleSave}
        onExport={handleExport}
        tourScreenId={`guideBuilder.${activeTab}`}
      />

      <EditorTabs
        activeTab={activeTab}
        showCrew={isGuide}
        showAuth={isGuide}
        showSkills={isGuide}
        onTabChange={setActiveTab}
      />

      <div className="flex-1 overflow-auto bg-gray-50 px-8">
        <div className="max-w-7xl mx-auto py-6 space-y-6">
          {activeTab === 'general' && (
            <GeneralTab
              name={formData.name}
              description={formData.description}
              instructions={formData.instructions}
              homePageMarkdown={formData.homePageMarkdown}
              contextOptions={formData.contextOptions}
              conversationStarters={formData.conversationStarters}
              avatarData={formData.avatarData}
              currentAvatarUrl={avatarBlobUrl || undefined}
              showHomePage={isGuide}
              onNameChange={(name) => updateForm({ name })}
              onDescriptionChange={(description) => updateForm({ description })}
              onInstructionsChange={(instructions) => updateForm({ instructions })}
              onHomePageMarkdownChange={(homePageMarkdown) => updateForm({ homePageMarkdown })}
              onContextOptionsChange={(contextOptions) => updateForm({ contextOptions })}
              onConversationStartersChange={(conversationStarters) => updateForm({ conversationStarters })}
              onAvatarChange={(avatarData) => {
                updateForm({ avatarData });
                if (avatarBlobUrl && avatarBlobUrl.startsWith('blob:')) {
                  URL.revokeObjectURL(avatarBlobUrl);
                }
                setAvatarBlobUrl(null);
              }}
              instructionsEditorRef={instructionsEditorRef}
              homePageEditorRef={homePageEditorRef}
              instructionsListenerRegistered={instructionsListenerRegistered}
              homePageListenerRegistered={homePageListenerRegistered}
            />
          )}

          {activeTab === 'configuration' && (
            <ConfigurationTab
              modelId={formData.modelId}
              temperature={formData.temperature}
              topP={formData.topP}
              reasoningEffort={formData.reasoningEffort}
              samplingOverrides={formData.samplingOverrides}
              onModelIdChange={handleModelChange}
              onTemperatureChange={(temperature) => updateForm({ temperature })}
              onTopPChange={(topP) => updateForm({ topP })}
              onReasoningEffortChange={(reasoningEffort) => updateForm({ reasoningEffort })}
              onSamplingOverridesChange={(samplingOverrides) => updateForm({ samplingOverrides })}
            />
          )}

          {activeTab === 'tools' && (
            <ToolsTab
              teamId={teamId}
              selectedToolIds={formData.selectedToolIds}
              customTools={formData.customTools}
              contextOptions={formData.contextOptions}
              environmentVariables={formData.environmentVariables}
              requiresRunPython={requiresRunPython}
              projectId={projectId}
              guideId={isGuide && isEditing ? entityId : undefined}
              crewMemberIds={formData.crewMemberIds}
              sandboxWireApiConfig={formData.sandboxWireApiConfig}
              maxToolCallsPerTurn={formData.maxToolCallsPerTurn}
              onSelectedToolIdsChange={(selectedToolIds) => updateForm({ selectedToolIds })}
              onCustomToolsChange={(customTools) => updateForm({ customTools })}
              onEnvironmentVariablesChange={(environmentVariables) => updateForm({ environmentVariables })}
              onSandboxWireApiConfigChange={(sandboxWireApiConfig) => updateForm({ sandboxWireApiConfig })}
              onMaxToolCallsPerTurnChange={(maxToolCallsPerTurn) => updateForm({ maxToolCallsPerTurn })}
              onOpenApiValidationChange={setHasValidationErrors}
              onToolLimitValidationChange={setHasToolLimitErrors}
              onDirtyChange={() => setIsDirty(true)}
            />
          )}

          {activeTab === 'files' && (
            <FilesTab
              existingFiles={formData.existingFiles}
              newFiles={formData.newFiles}
              onExistingFilesChange={(existingFiles) => updateForm({ existingFiles })}
              onNewFilesChange={(newFiles) => {
                const addedPayloadUpload = newFiles.some((file) =>
                  isNotebookPayloadUpload(file)
                  && !formData.newFiles.some((existing) =>
                    existing.relativePath === file.relativePath
                    && existing.folderKind === file.folderKind,
                  ),
                );
                updateForm({
                  newFiles,
                  contextOptions: addedPayloadUpload
                    ? withSuggestedFilesContextOption(formData.contextOptions, newFiles)
                    : formData.contextOptions,
                });
              }}
              onPreviewMarkdown={handlePreviewMarkdown}
              onDownloadFile={handleDownloadFile}
              guideId={isEditing ? entityId : undefined}
            />
          )}

          {activeTab === 'skills' && (
            <SkillsTab
              projectId={projectId}
              assistantId={isEditing ? entityId : undefined}
              skills={formData.skills}
              pendingSkillUploads={formData.pendingSkillUploads}
              selectedToolTypes={formData.toolAssignments
                .filter((tool) => formData.selectedToolIds.includes(tool.toolId))
                .map((tool) => tool.toolType)}
              hasCodeInterpreterFiles={hasSandboxGatingPayload}
              toolAssignments={formData.toolAssignments}
              onSkillsChange={(skills) => updateForm({ skills })}
              onPendingSkillUploadsChange={(pendingSkillUploads) => updateForm({ pendingSkillUploads })}
              onSkillInstalled={handleSkillInstalled}
              onDownloadFile={isEditing ? handleDownloadFile : undefined}
            />
          )}

          {activeTab === 'environment' && (
            <EnvironmentConfig
              entityLabel={isGuide ? 'guide' : 'assistant'}
              variables={teamId ? envVariables : formData.environmentVariables}
              onChange={teamId ? setEnvVariables : (environmentVariables) => updateForm({ environmentVariables })}
              mode={teamId || !projectId ? 'default' : 'project'}
              inheritedVariables={teamId || !projectId ? [] : formData.inheritedVariables}
              // R4: in team context the SAME tab gains one scope control -
              // the CURRENT PROJECT (the builder's default layer) or the TEAM layer
              // (shared data; selectable, never a "no project" state).
              scope={teamId
                ? {
                    value: envScope?.projectId ?? effectiveProjectId ?? '__team__',
                    projects: envProject ? [envProject] : [],
                    onChange: (value: string) => {
                      setEnvVariables([]);
                      setEnvScope({ projectId: value === '__team__' ? undefined : value });
                    },
                  }
                : undefined}
            />
          )}

          {activeTab === 'auth' && isGuide && (
            <div className="bg-white rounded-lg border border-gray-200 p-6">
              <AuthConfig
                providers={formData.authProviders}
                onChange={(authProviders) => updateForm({ authProviders })}
              />
            </div>
          )}

          {activeTab === 'crew' && isGuide && (
            <CrewTab
              teamId={teamId}
              projectId={projectId}
              selectedAssistantIds={formData.crewMemberIds}
              crewMemberLimitById={formData.crewMemberLimitById}
              crewMemberInvocationLimits={formData.crewMemberInvocationLimits}
              crewMemberExcludeTurnContext={formData.crewMemberExcludeTurnContext}
              onChange={(crewMemberIds) => updateForm({ crewMemberIds })}
              onInvocationLimitChange={handleCrewMemberInvocationLimitChange}
              onExcludeTurnContextChange={handleCrewMemberExcludeTurnContextChange}
              onDirtyChange={() => setIsDirty(true)}
            />
          )}
        </div>
      </div>

      {/* Unsaved Changes Dialog */}
      <ConfirmationDialog
        isOpen={showUnsavedDialog}
        onClose={() => setShowUnsavedDialog(false)}
        onConfirm={handleConfirmLeave}
        title="Unsaved Changes"
        message="You have unsaved changes that will be lost if you leave. Are you sure you want to continue?"
        confirmText="Leave"
        cancelText="Stay"
        confirmButtonClass="bg-amber-600 hover:bg-amber-700 text-white"
      />

      {/* Markdown Preview Modal */}
      {previewFileId && (
        <MarkdownPreviewModal
          isOpen={showMarkdownPreview}
          onClose={() => {
            setShowMarkdownPreview(false);
            setPreviewFileId(null);
          }}
          fileId={previewFileId}
          teamId={teamId}
          assistantId={!isGuide ? entityId : undefined}
          guideId={isGuide ? entityId : undefined}
        />
      )}
    </div>
  );
}
