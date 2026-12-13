import { useCallback, useEffect, useState } from 'react';
import { sharedWorkingFoldersApi } from '../services/sharedWorkingFolders';
import type { SharedWorkingFolderEntry } from '../types/sharedWorkingFolder';
import { deriveSharedDisplayState } from '../utils/sharedDisplayState';

interface UseSharedWorkingFoldersResult {
  folders: SharedWorkingFolderEntry[];
  isLoading: boolean;
  error: string | null;
  refresh: () => Promise<void>;
}

/**
 * Project-level shared working folders (plan §9.1). NOT admin-gated — any
 * approved user sees them (R13/AD6); contributor gating happens on the
 * mutations, not on visibility.
 */
export function useSharedWorkingFolders(
  projectId: string | undefined,
): UseSharedWorkingFoldersResult {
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
          displayState: deriveSharedDisplayState(summary.status, null),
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
    return () => window.removeEventListener('refresh-project-shared', handleRefresh);
  }, [refresh]);

  return { folders, isLoading, error, refresh };
}
