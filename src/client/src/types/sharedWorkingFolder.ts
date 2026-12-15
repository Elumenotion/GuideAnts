export type SharedWorkingFolderStatus = 'Active' | 'Error' | 'Removed';

export type SharedWorkingFolderLinkStatus =
  | 'PendingLink'
  | 'Linked'
  | 'LinkError'
  | 'Unlinked';

export type SharedWorkingFolderDisplayState = 'Linked' | 'LinkError';

export interface SharedWorkingFolderSummaryDto {
  folderId: string;
  name: string;
  status: SharedWorkingFolderStatus;
  createdUtc: string;
  updatedUtc: string;
  errorMessage: string | null;
  /**
   * Link health folded server-side across the project's notebooks (E1/E2):
   * 'Linked' when every non-Unlinked link is Linked, 'LinkError' when any is
   * not, null when the folder has no non-Unlinked links.
   */
  linkHealth?: SharedWorkingFolderLinkStatus | null;
}

export interface SharedWorkingFolderLinkDto {
  notebookId: string;
  linkRelativePath: string;
  status: SharedWorkingFolderLinkStatus;
  lastLinkedUtc: string | null;
  lastCheckedUtc: string | null;
  errorMessage: string | null;
}

export interface SharedWorkingFolderDetailDto extends SharedWorkingFolderSummaryDto {
  links: SharedWorkingFolderLinkDto[];
}

export interface SharedWorkingFolderReconcileNotebookResult {
  notebookId: string;
  status: SharedWorkingFolderLinkStatus;
  errorMessage: string | null;
}

export interface SharedWorkingFolderReconcileResult {
  folderId: string;
  linkedCount: number;
  totalCount: number;
  perNotebook: SharedWorkingFolderReconcileNotebookResult[];
}

export interface SharedWorkingFolderEntry {
  folderId: string;
  name: string;
  displayState: SharedWorkingFolderDisplayState;
  status: SharedWorkingFolderStatus;
  errorMessage: string | null;
  links: SharedWorkingFolderLinkDto[];
}
