export type NotificationCategory = 'systemFailure' | 'fileFailure' | 'completion';
export type NotificationWorkKind = 'extraction' | 'transcription' | 'indexing' | 'notebookSync' | 'embeddingRebuild'
  | 'localModelOperation' | 'scheduledJob' | 'retentionCleanup' | 'startupCheck';
export type NotificationLinkKind = 'contentFile' | 'notebookFile' | 'assistantFile' | 'guideFile' | 'notebook'
  | 'scheduledJob' | 'settings' | 'conversation';

export interface NotificationLink {
  kind: NotificationLinkKind;
  projectId?: string | null;
  notebookId?: string | null;
  fileId?: string | null;
  assistantId?: string | null;
  scheduledJobId?: string | null;
  relativePath?: string | null;
  settingsTab?: string | null;
  conversationId?: string | null;
}

export interface NotificationItem {
  id: string;
  displayName: string;
  failedUtc: string;
  fixedUtc?: string | null;
  link?: NotificationLink | null;
}

export interface ServerNotification {
  id: string;
  category: NotificationCategory;
  workKind: NotificationWorkKind;
  title: string;
  errorText?: string | null;
  createdUtc: string;
  lastActivityUtc: string;
  itemCount: number;
  fixedCount: number;
  fixedUtc?: string | null;
  isMine: boolean;
  foundAtUpgrade: boolean;
  canRetry: boolean;
  link?: NotificationLink | null;
  items: NotificationItem[];
}

export interface NotificationListResponse {
  serverTimeUtc: string;
  lastOpenedUtc?: string | null;
  unreadCount: number;
  notifications: ServerNotification[];
}

export interface InAppError {
  id: string;
  type: 'error' | 'warning';
  title: string;
  message?: string;
  occurredAt: string;
  path: string;
}

export type BellEntry =
  | { source: 'server'; key: string; sortTime: string; notification: ServerNotification }
  | { source: 'browser'; key: string; sortTime: string; error: InAppError };
