import type {
  SharedWorkingFolderDetailDto,
  SharedWorkingFolderDisplayState,
  SharedWorkingFolderEntry,
  SharedWorkingFolderStatus,
  SharedWorkingFolderSummaryDto,
} from '../types/sharedWorkingFolder';

/**
 * Shared working folder badge mapper (plan E2). Deliberately SEPARATE from
 * deriveHostMountDisplayState: that mapper ends in `return 'PendingRestart'`,
 * a state R12 says can never occur for shared folders. This mapper cannot fall
 * through to PendingRestart — unmatched states collapse to LinkError, which is
 * the conservative, visible outcome.
 */
export function deriveSharedDisplayState(
  folderStatus: SharedWorkingFolderStatus,
  linkStatus: 'PendingLink' | 'Linked' | 'LinkError' | 'Unlinked' | null,
): SharedWorkingFolderDisplayState {
  if (folderStatus === 'Error') {
    return 'LinkError';
  }

  if (linkStatus === 'LinkError' || linkStatus === 'PendingLink') {
    return 'LinkError';
  }

  if (folderStatus === 'Active' && linkStatus === 'Linked') {
    return 'Linked';
  }

  return 'LinkError';
}

export function buildSharedFolderEntry(
  summary: SharedWorkingFolderSummaryDto,
  detail: SharedWorkingFolderDetailDto,
): SharedWorkingFolderEntry {
  const anyLinked = detail.links.some((link) => link.status === 'Linked');
  const allLinked = detail.links.length > 0 && detail.links.every((link) => link.status === 'Linked');
  const linkStatus = anyLinked ? (allLinked ? 'Linked' : 'LinkError') : null;

  return {
    folderId: summary.folderId,
    name: summary.name,
    displayState: deriveSharedDisplayState(summary.status, linkStatus),
    status: summary.status,
    errorMessage: summary.errorMessage,
    links: detail.links,
  };
}

export const SHARED_DISPLAY_STATE_LABELS: Record<SharedWorkingFolderDisplayState, string> = {
  Linked: 'Shared',
  LinkError: 'Link error',
};

export const SHARED_DISPLAY_STATE_CLASSES: Record<SharedWorkingFolderDisplayState, string> = {
  Linked: 'bg-green-100 text-green-800 border-green-200',
  LinkError: 'bg-red-100 text-red-800 border-red-200',
};

export function isPathInsideSharedFolder(relativePath: string, sharedFolderLeaf: string): boolean {
  if (!relativePath || !sharedFolderLeaf) {
    return false;
  }
  return relativePath === sharedFolderLeaf || relativePath.startsWith(`${sharedFolderLeaf}/`);
}
