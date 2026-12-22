// Mirror backend DTOs for Guides & Assistants

export interface GuideDto {
  id: string;
  name: string;
  description: string;
  avatarUrl?: string;
  modelId?: string;
  modelName?: string;
  toolCount: number;
  crewMemberCount: number;
  created: string;
  updated?: string;
  ownerTeamId?: string | null;
}

export interface GuideDetailsDto {
  guide: GuideDto;
  instructions?: string;
  homePageMarkdown?: string;
  temperature?: number | null;
  topP?: number | null;
  reasoningEffort?: string;
  tools: ToolAssignmentDto[];
  contextOptions: ContextOptionDto[];
  authProviders?: AuthProviderDto[];
  environmentVariables?: EnvironmentVariableDto[];
  defaultEnvironmentVariables?: EnvironmentVariableDto[];
  customTools: CustomToolDto[];
  files: FileDto[];
  conversationStarters: ConversationStarterDto[];
  crews: CrewSummaryDto[];
  skills?: AssistantSkillDto[];
  sandboxWireApiConfig?: SandboxWireApiConfigDto;
  maxToolCallsPerTurn?: number | null;
}

export interface CreateGuideDto {
  projectId?: string;
  name: string;
  description: string;
  instructions?: string;
  homePageMarkdown?: string;
  modelId?: string;
  temperature?: number | null;
  topP?: number | null;
  reasoningEffort?: string;
  samplingParametersJson?: string;
  avatarImageBytes?: string; // base64 encoded, empty string to clear, undefined to leave unchanged
  avatarContentType?: string;
  toolIds?: string[];
  customTools?: CustomToolDto[];
  contextOptions?: ContextOptionDto[];
  authProviders?: AuthProviderDto[];
  environmentVariables?: EnvironmentVariableDto[];
  defaultEnvironmentVariables?: EnvironmentVariableDto[];
  files?: FileUploadDto[];
  skills?: AssistantSkillSaveDto[];
  conversationStarters?: string[];
  crewMemberIds?: string[];
  sandboxWireApiConfig?: SandboxWireApiConfigDto;
  maxToolCallsPerTurn?: number | null;
  crewMemberLimits?: CrewMemberLimitDto[];
}

export interface UpdateGuideDto {
  projectId?: string;
  name: string;
  description: string;
  instructions?: string;
  homePageMarkdown?: string;
  modelId?: string;
  temperature?: number | null;
  topP?: number | null;
  reasoningEffort?: string;
  samplingParametersJson?: string;
  avatarImageBytes?: string; // base64 encoded, empty string to clear, undefined to leave unchanged
  avatarContentType?: string;
  toolIds?: string[];
  customTools?: CustomToolDto[];
  contextOptions?: ContextOptionDto[];
  authProviders?: AuthProviderDto[];
  environmentVariables?: EnvironmentVariableDto[];
  defaultEnvironmentVariables?: EnvironmentVariableDto[];
  fileIdsToKeep?: string[]; // IDs of existing files to keep (omitted files are deleted)
  filesToAdd?: FileUploadDto[]; // New files to upload
  skills?: AssistantSkillSaveDto[];
  conversationStarters?: string[];
  crewMemberIds?: string[];
  sandboxWireApiConfig?: SandboxWireApiConfigDto;
  maxToolCallsPerTurn?: number | null;
  crewMemberLimits?: CrewMemberLimitDto[];
}

export interface AssistantDto {
  id: string;
  name: string;
  description: string;
  avatarUrl?: string;
  modelId?: string;
  modelName?: string;
  toolCount: number;
  crewNames: string[];
  created: string;
  updated?: string;
  ownerTeamId?: string | null;
}

export interface AssistantDetailsDto {
  assistant: AssistantDto;
  instructions?: string;
  temperature?: number | null;
  topP?: number | null;
  reasoningEffort?: string;
  tools: ToolAssignmentDto[];
  contextOptions: ContextOptionDto[];
  environmentVariables?: EnvironmentVariableDto[];
  defaultEnvironmentVariables?: EnvironmentVariableDto[];
  customTools: CustomToolDto[];
  files: FileDto[];
  conversationStarters: ConversationStarterDto[];
  skills?: AssistantSkillDto[];
  maxToolCallsPerTurn?: number | null;
}

export interface CreateAssistantDto {
  projectId?: string;
  name: string;
  description: string;
  instructions?: string;
  modelId?: string;
  temperature?: number | null;
  topP?: number | null;
  reasoningEffort?: string;
  samplingParametersJson?: string;
  avatarImageBytes?: string; // base64 encoded, empty string to clear, undefined to leave unchanged
  avatarContentType?: string;
  toolIds?: string[];
  customTools?: CustomToolDto[];
  contextOptions?: ContextOptionDto[];
  authProviders?: AuthProviderDto[];
  environmentVariables?: EnvironmentVariableDto[];
  defaultEnvironmentVariables?: EnvironmentVariableDto[];
  files?: FileUploadDto[];
  skills?: AssistantSkillSaveDto[];
  conversationStarters?: string[];
  maxToolCallsPerTurn?: number | null;
}

export interface UpdateAssistantDto {
  projectId?: string;
  name: string;
  description: string;
  instructions?: string;
  modelId?: string;
  temperature?: number | null;
  topP?: number | null;
  reasoningEffort?: string;
  samplingParametersJson?: string;
  avatarImageBytes?: string; // base64 encoded, empty string to clear, undefined to leave unchanged
  avatarContentType?: string;
  toolIds?: string[];
  customTools?: CustomToolDto[];
  contextOptions?: ContextOptionDto[];
  authProviders?: AuthProviderDto[];
  environmentVariables?: EnvironmentVariableDto[];
  defaultEnvironmentVariables?: EnvironmentVariableDto[];
  fileIdsToKeep?: string[]; // IDs of existing files to keep (omitted files are deleted)
  filesToAdd?: FileUploadDto[]; // New files to upload
  skills?: AssistantSkillSaveDto[];
  conversationStarters?: string[];
  maxToolCallsPerTurn?: number | null;
}

// Supporting types
export interface ToolAssignmentDto {
  toolId: string;
  toolType: string;
  displayName: string;
  isCustom: boolean;
}

export interface CustomToolDto {
  name: string;
  openApiSpec: string;
  apiHost?: string; // Extracted from OpenAPI spec servers, must be unique
  authConfig?: OpenApiAuthConfig; // Optional 1:1 auth configuration
  operations?: OpenApiOperation[]; // Individual operations parsed from the schema
}

export interface OpenApiOperation {
  id: string;
  operationId: string;
  method: string;
  path: string;
  summary?: string;
  schemaFragment?: string;
  toolDefinition?: string;
}

export interface UpdateOperationDto {
  schemaFragmentJson: string;
}

export interface PreviewToolDefinitionDto {
  schemaFragmentJson: string;
  openApiSpecJson: string;
}

export type ToolSourceValidationSeverity = 'error' | 'warning';

export interface ToolSourceValidationMessage {
  code: string;
  message: string;
  field?: string;
  severity: ToolSourceValidationSeverity;
}

export interface ToolDefinitionPreviewResult {
  sourceKind: string;
  actionType: string;
  toolDefinition: string;
  hiddenParameters: string[];
  responseSchemas?: Record<string, unknown>;
  validationMessages: ToolSourceValidationMessage[];
}

export type {
  McpRuntimeExecution,
  McpDiscoveryTransport,
  McpConnectionPanelState,
  McpToolDiffState,
  McpToolSourceMetadata,
  McpConnectionSettings,
  McpDiscoveredToolRow,
  McpDiscoverDiffSummary,
  McpDiscoverToolsResponse,
  McpTestConnectionResponse,
  McpPackageDescriptor,
  McpEnvironmentVariableRef,
} from '../components/guides/editor/toolSources/mcpToolSourceTypes';

export interface McpToolSourceConnectionDto {
  runtimeExecution: import('../components/guides/editor/toolSources/mcpToolSourceTypes').McpRuntimeExecution;
  discoveryTransport: import('../components/guides/editor/toolSources/mcpToolSourceTypes').McpDiscoveryTransport;
  url?: string;
  bridgeId?: string;
  headers?: Record<string, string>;
  toolNamePrefix?: string;
  package?: import('../components/guides/editor/toolSources/mcpToolSourceTypes').McpPackageDescriptor;
  environmentVariables?: import('../components/guides/editor/toolSources/mcpToolSourceTypes').McpEnvironmentVariableRef[];
}

export interface McpExistingToolStateDto {
  backingToolId: string;
  schemaHash?: string;
  enabled: boolean;
  operationId?: string;
}

export interface McpTestConnectionRequest {
  connection: McpToolSourceConnectionDto;
  projectId?: string;
  guideId?: string;
}

export interface McpDiscoverToolsRequest {
  connection: McpToolSourceConnectionDto;
  existingTools?: McpExistingToolStateDto[];
  bridgeTools?: Array<{
    name: string;
    title?: string;
    description?: string;
    inputSchema?: unknown;
  }>;
  projectId?: string;
  guideId?: string;
}

export interface OpenApiAuthConfig {
  authType: 'oauth' | 'service_http' | 'service_query';
  // OAuth fields
  clientId?: string;
  tenant?: string;
  scopes?: string[];
  valueTemplate?: string;
  // Service HTTP fields (for API keys, use service_http with appropriate header name)
  headerName?: string;
  // User configuration policy
  userConfigPolicy?: 'required' | 'optional' | 'none';
}

export interface ContextOptionDto {
  key: string;
  value?: string;
}

export interface AuthProviderDto {
  id?: string;
  providerId: string;
  authType: string;
  clientId?: string;
  tenant?: string;
  headerName?: string;
  valueTemplate?: string;
  userConfigPolicy?: string;
  scopes?: string[];
}

export interface EnvironmentVariableDto {
  name: string;
  value?: string | null;
  isSecret: boolean;
}

export enum MarkdownExtractionStatus {
  Pending = 'Pending',
  Processing = 'Processing',
  Completed = 'Completed',
  Failed = 'Failed',
  Skipped = 'Skipped'
}

export interface AssistantFileMarkdownShadowDto {
  id: string;
  originalAssistantFileId: string;
  contentHash: string;
  fileSize: number;
  status: MarkdownExtractionStatus;
  errorMessage?: string;
  created: string;
  processedAt?: string;
  isIndexed: boolean;
}

export interface FileDto {
  id: string;
  folderKind: string;
  vectorStoreName?: string;
  relativePath: string;
  contentType?: string;
  created: string;
  markdownShadow?: AssistantFileMarkdownShadowDto;
}

export interface FileUploadDto {
  folderKind: string;
  vectorStoreName?: string;
  relativePath: string;
  contentBytes: string; // Base64-encoded file content
  contentType?: string;
}

export type SkillSourceKind = 'Imported' | 'Authored' | 'Bootstrap';

export interface AssistantSkillDto {
  name: string;
  description: string;
  enabled: boolean;
  displayOrder: number;
  source: SkillSourceKind;
  files: FileDto[];
  requiresToolsets: string[];
  requiresTools: string[];
  fallbackForToolsets: string[];
  fallbackForTools: string[];
  /** Skill catalog entry this skill was installed from; null/undefined when local. */
  catalogSkillId?: string | null;
  /** Catalog version this install is pinned to; cleared once the skill is edited locally. */
  catalogVersion?: number | null;
  /** Newest published catalog version, when the entry is still in the catalog. */
  catalogCurrentVersion?: number | null;
}

export interface SkillCatalogEntryDto {
  id: string;
  name: string;
  description: string;
  currentVersion: number;
  fileCount: number;
  updated: string;
}

export interface SkillCatalogFileDto {
  relativePath: string;
  contentType?: string | null;
  sizeBytes: number;
}

export interface SkillCatalogDetailDto {
  id: string;
  name: string;
  description: string;
  currentVersion: number;
  contentHash: string;
  requiresToolsets: string[];
  requiresTools: string[];
  fallbackForToolsets: string[];
  fallbackForTools: string[];
  platforms: string[];
  files: SkillCatalogFileDto[];
  versions: number[];
  updated: string;
}

export interface SkillCatalogPackageFileDto {
  relativePath: string;
  contentType?: string | null;
  contentBase64: string;
}

export interface SkillCatalogPackageDto {
  name: string;
  version: number;
  files: SkillCatalogPackageFileDto[];
}

export interface SkillPushGuideResultDto {
  assistantId: string;
  guideName: string;
  /** Pin the guide held before the push; null when the copy was local / forked. */
  fromVersion: number | null;
  toVersion: number;
  overwroteLocalEdits: boolean;
  /** Set only when this guide's update failed; other guides are unaffected. */
  error?: string | null;
}

export interface SkillPushToGuidesResultDto {
  name: string;
  version: number;
  updated: SkillPushGuideResultDto[];
  /** Guides that do not have the skill; untouched, nothing installed into them. */
  skippedGuidesWithoutSkill: number;
}

export interface SkillPushNotebookResultDto {
  notebookId: string;
  title: string;
  filesWritten: number;
  filesRemoved: number;
}

export interface NotebookFilesSyncNotebookDto {
  notebookId: string;
  title: string;
  filesWritten: number;
  filesRemoved: number;
}

export interface NotebookFilesSyncResultDto {
  name: string;
  notebooks: NotebookFilesSyncNotebookDto[];
}

export interface SkillPushToNotebooksResultDto {
  name: string;
  notebooks: SkillPushNotebookResultDto[];
}

export interface SkillPushEverywhereResultDto {
  guides: SkillPushToGuidesResultDto;
  notebooks: SkillPushToNotebooksResultDto;
}

export interface SkillPublishResultDto {
  skillId: string;
  name: string;
  version: number;
  createdNewSkill: boolean;
}

export interface AssistantSkillSaveDto {
  name: string;
  description: string;
  enabled: boolean;
  displayOrder: number;
  source: SkillSourceKind;
  fileIdsToKeep?: string[];
  filesToAdd?: FileUploadDto[];
}

export interface SkillPrerequisiteMappingDto {
  requirement: string;
  mappedCapability: string;
  reason: string;
}

export interface ConversationStarterDto {
  id?: string;
  prompt: string;
  orderIndex: number;
}

export interface CrewSummaryDto {
  crewId: string;
  name: string;
  members: CrewMemberDto[];
}

export interface CrewMemberDto {
  assistantId: string;
  name: string;
  avatarUrl?: string;
  displayOrder: number;
  maxToolCallsPerInvocation?: number | null;
  maxToolCallsPerTurn?: number | null;
  excludeCurrentTurnToolContext?: boolean;
}

export interface CrewMemberLimitDto {
  assistantId: string;
  maxToolCallsPerInvocation?: number | null;
  excludeCurrentTurnToolContext?: boolean | null;
}

// Catalog types
export interface LocalRuntimeDescriptorDto {
  routerModelId: string;
  loadParams?: Record<string, unknown>;
}

export interface SamplingParameterPolicyDto {
  key: string;
  label: string;
  description: string;
  min: number;
  max: number;
  step: number;
  recommendedDefault: number;
  displayOrder: number;
}

export interface ModelDto {
  modelId: string;
  displayName: string;
  description?: string;
  reasoningChoicesJson?: string;
  isActive: boolean;
  displayOrder?: number;
  /**
   * Set for models served by the local llama-cpp runtime (router model id).
   * The /catalogs/models endpoint sends this as `runtimeConfig` (server
   * ModelRuntimeConfigDto); null/absent for cloud models. Use this to tell
   * whether a pick needs a local model load.
   */
  runtimeConfig?: { routerModelId?: string | null; stackBaseUrl?: string | null } | null;
  localRuntime?: LocalRuntimeDescriptorDto;
  samplingParameterPolicy?: SamplingParameterPolicyDto[];
  reasoningChoices?: string[];
  defaultReasoningChoice?: string;
}

export interface ToolDto {
  id: string;
  toolType: string;
  displayName: string;
  description?: string;
  category?: string;
  isActive: boolean;
  displayOrder?: number;
}

export interface GlobalAssistantDto {
  id: string;
  name: string;
  description: string;
  defaultInstructions?: string;
  defaultModelId?: string; // Now string (ModelId) instead of Guid
  avatarUrl?: string;
  isActive: boolean;
  displayOrder?: number;
  defaultToolIds: string[];
}

export interface GlobalAssistantDetailsDto {
  assistant: GlobalAssistantDto;
  tools: ToolDto[];
}

// Export/Import types
export interface ImportPreviewDto {
  guideName: string;
  crewCount: number;
  customAssistantCount: number;
  nameConflicts: string[];
}

export interface ImportGuideResultDto {
  success: boolean;
  guideId?: string;
  customAssistantsCreated: number;
  crewsCreated: number;
  globalAssistantsLinked: number;
  itemsSkipped: number;
  warnings: string[];
}

// Published Guide types
export type PublishedGuideAuthMode = 'Anonymous' | 'Webhook' | 'ApiKey' | 'AppIdentity';

export interface PublishedGuideDto {
  id: string;
  guideId: string;
  guideName: string;
  notebookId: string;
  projectId: string;
  created: string;
  active: boolean;
  retentionPeriod?: number;
  maxUserMessageLength?: number;
  maxTurns?: number;
  dailyChargeLimitUsd?: number;
  billingPeriodChargeLimitUsd?: number;
  authValidationWebhookUrl?: string;
  authWebhookTimeoutSeconds?: number;
  friendlyName?: string;
  displayMode?: 'full' | 'last-turn';
  commandMode?: boolean;
  showTurnNavigation?: boolean;
  collapsible?: boolean;
  showConversationStarters?: boolean;
  showAttachments?: boolean;
  /** Whether speech-to-text (voice input) is enabled for the chat and ASR endpoint */
  showSpeechToText?: boolean;
  /** Explicit auth mode for this published guide */
  authMode?: PublishedGuideAuthMode;
  wireApiConfig?: PublishedWireApiConfigDto;
  /** Indicates whether an API key is configured (the key itself is never returned) */
  hasApiKey?: boolean;
  /** Whether MCP (Model Context Protocol) access is enabled */
  mcpEnabled?: boolean;
  /** Client-facing description for MCP discovery */
  mcpDescription?: string | null;
}

/** Response returned when generating or regenerating an API key */
export interface ApiKeyGenerationResultDto {
  /** The plaintext API key - store securely, shown only once */
  apiKey: string;
  /** Warning about the key being shown only once */
  warning: string;
}

export interface PublishGuideDto {
  projectId: string;
  retentionPeriod?: number;
  maxUserMessageLength?: number;
  maxTurns?: number;
  dailyChargeLimitUsd?: number;
  billingPeriodChargeLimitUsd?: number;
  authValidationWebhookUrl?: string;
  authWebhookTimeoutSeconds?: number;
  friendlyName?: string;
  displayMode?: 'full' | 'last-turn';
  commandMode?: boolean;
  showTurnNavigation?: boolean;
  collapsible?: boolean;
  showConversationStarters?: boolean;
  showAttachments?: boolean;
  showSpeechToText?: boolean;
  wireApiConfig?: PublishedWireApiConfigDto;
  mcpEnabled?: boolean;
  mcpDescription?: string;
}

export interface UpdatePublishedGuideDto {
  retentionPeriod?: number;
  maxUserMessageLength?: number;
  maxTurns?: number;
  dailyChargeLimitUsd?: number;
  billingPeriodChargeLimitUsd?: number;
  authValidationWebhookUrl?: string;
  authWebhookTimeoutSeconds?: number;
  friendlyName?: string;
  displayMode?: 'full' | 'last-turn';
  commandMode?: boolean;
  showTurnNavigation?: boolean;
  collapsible?: boolean;
  showConversationStarters?: boolean;
  showAttachments?: boolean;
  showSpeechToText?: boolean;
  wireApiConfig?: PublishedWireApiConfigDto;
  mcpEnabled?: boolean;
  mcpDescription?: string;
}

export type SandboxWireTargetMode = 'assistant' | 'projectApi';

export interface SandboxWireApiConfigDto {
  enabled?: boolean;
  targetAssistantId?: string;
  targetMode?: SandboxWireTargetMode;
  endpointFlags?: PublishedWireApiEndpointFlagsDto;
  aliasMap?: Record<string, string>;
  maxRequestSizes?: PublishedWireApiMaxRequestSizesDto;
  dailyLimitUsd?: number | null;
  monthlyLimitUsd?: number | null;
}

export interface PublishedWireApiConfigDto {
  enabled?: boolean;
  endpointFlags?: PublishedWireApiEndpointFlagsDto;
  aliasMap?: Record<string, string>;
  maxRequestSizes?: PublishedWireApiMaxRequestSizesDto;
}

export interface PublishedWireApiEndpointFlagsDto {
  models?: boolean;
  chatCompletions?: boolean;
  responses?: boolean;
  messages?: boolean;
  embeddings?: boolean;
  imageGenerations?: boolean;
  audioTranscriptions?: boolean;
  audioSpeech?: boolean;
}

export interface PublishedWireApiMaxRequestSizesDto {
  chatCompletionsBytes?: number;
  responsesBytes?: number;
  messagesBytes?: number;
  embeddingsBytes?: number;
  imageGenerationsBytes?: number;
  audioTranscriptionsBytes?: number;
  audioSpeechBytes?: number;
}

// Project-level published API endpoints ("API Endpoints" tab)

export interface ProjectWireApiConfigDto {
  aliasMap?: Record<string, string>;
  maxRequestSizes?: PublishedWireApiMaxRequestSizesDto;
}

export interface ProjectPublishedApiModelDto {
  id: string;
  guideId: string;
  guideName: string;
  /** Model name clients use; null means the guide name is used */
  modelName?: string | null;
  /** Effective model name: modelName when set, otherwise guideName */
  effectiveModelName: string;
  enabled: boolean;
  /** Server-populated on first API invocation; never client-set */
  notebookId?: string | null;
  created: string;
}

export interface ProjectPublishedApiDto {
  projectId: string;
  active: boolean;
  wireApiConfig?: ProjectWireApiConfigDto | null;
  /** Indicates whether an API key is configured (the key itself is never returned) */
  hasApiKey: boolean;
  models: ProjectPublishedApiModelDto[];
}

export interface UpdateProjectPublishedApiDto {
  /** Null fields are left unchanged */
  active?: boolean | null;
  wireApiConfig?: ProjectWireApiConfigDto | null;
}

export interface AddProjectPublishedApiModelDto {
  guideId: string;
  /** Optional model name override; null uses the guide's name */
  modelName?: string | null;
  enabled?: boolean;
}
