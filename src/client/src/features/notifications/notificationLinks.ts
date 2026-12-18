import type { NotificationLink } from './types';

export function linkToPath(link: NotificationLink | null | undefined): string | null {
  if (!link) return null;
  const { projectId, notebookId, fileId, assistantId, scheduledJobId, relativePath, settingsTab } = link;
  switch (link.kind) {
    case 'contentFile':
      return projectId && fileId ? `/projects/${projectId}?section=contentFiles&item=${fileId}` : null;
    case 'notebookFile':
      return projectId && notebookId && relativePath
        ? `/projects/${projectId}/notebooks/${notebookId}/files/preview?path=${encodeURIComponent(relativePath)}`
        : null;
    case 'assistantFile':
      return assistantId ? `/guides/assistant/${assistantId}?tab=files` : null;
    case 'guideFile':
      return assistantId ? `/guides/guide/${assistantId}?tab=files` : null;
    case 'notebook':
      return projectId && notebookId ? `/projects/${projectId}/notebooks/${notebookId}` : null;
    case 'scheduledJob':
      return projectId && scheduledJobId ? `/projects/${projectId}?section=jobSchedule&item=${scheduledJobId}` : null;
    case 'settings':
      return settingsTab ? `/settings?tab=${settingsTab}` : null;
    default:
      return null;
  }
}
