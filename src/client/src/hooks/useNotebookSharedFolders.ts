import { useCallback, useEffect, useMemo, useState } from 'react';
import { sharedWorkingFoldersApi } from '../services/sharedWorkingFolders';
import type { SharedWorkingFolderEntry } from '../types/sharedWorkingFolder';
import { deriveSharedDisplayState } from '../utils/sharedDisplayState';

interface UseNotebookSharedFoldersResult {
  folders: SharedWorkingFolderEntry[];
  getSharedFolderForPath: (path: string) => SharedWorkingFolderEntry | undefined;
  getEnclosingSharedFolder: (path: string) => SharedWorkingFolderEntry | undefined;
  isLoading: boolean;
  error: string | null;
  refresh: () => Promise<void>;
}

/**
 * Per-notebook shared-root context (plan §9.1). NOT admin-gated. Data source:
 * the project's active shared folders cross-referenced by leaf name against
 * the notebook tree (the tree carries isShared/sharedFolderId, E1 — this hook
 * supplies the leaf-name side for the tree's predicates).
 */
export function useNotebookSharedFolders(
  projectId: string | undefined,
): UseNotebookSharedFoldersResult {
  const [folders, setFolders] = useState<SharedWorkingFolderEntry[]>([]);
  const [isLoading, setIsLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    if (!projectId) {
      setFolders([]);
      setError(null);
      return;
    }

    setIsLoading(true);
    setError(null);
    try {
      const summaries = await sharedWorkingFoldersApi.list(projectId);
      const entries: SharedWorkingFolderEntry[] = summaries
        .filter((summary) => summary.status !== 'Removed')
        .map((summary) => ({
          folderId: summary.folderId,
          name: summary.name,
          // The summary carries the folded link health (E1/E2): an Active
          // folder with all links Linked must render 'Shared', never the
          // mapper's LinkError fall-through.
          displayState: deriveSharedDisplayState(summary.status, summary.linkHealth ?? null),
          status: summary.status,
          errorMessage: summary.errorMessage,
          links: [],
        }));

      setFolders(entries);
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Failed to load shared working folders';
      setError(message);
      setFolders([]);
    } finally {
      setIsLoading(false);
    }
  }, [projectId]);

  useEffect(() => {
    void refresh();
  }, [refresh]);

  useEffect(() => {
    const handleRefresh = () => {
      void refresh();
    };
    window.addEventListener('refresh-project-shared', handleRefresh);
    window.addEventListener('refresh-notebook-files', handleRefresh);
    return () => {
      window.removeEventListener('refresh-project-shared', handleRefresh);
      window.removeEventListener('refresh-notebook-files', handleRefresh);
    };
  }, [refresh]);

  const getSharedFolderForPath = useCallback(
    (path: string) => folders.find((folder) => folder.name === path),
    [folders],
  );

  const getEnclosingSharedFolder = useCallback(
    (path: string) => folders.find(
      (folder) => path !== folder.name && path.startsWith(`${folder.name}/`),
    ),
    [folders],
  );

  return useMemo(
    () => ({ folders, getSharedFolderForPath, getEnclosingSharedFolder, isLoading, error, refresh }),
    [folders, getSharedFolderForPath, getEnclosingSharedFolder, isLoading, error, refresh],
  );
}
