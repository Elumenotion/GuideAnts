import React, { useEffect, useState } from 'react';
import { createPortal } from 'react-dom';
import { sharedWorkingFoldersApi } from '../../../services/sharedWorkingFolders';
import type { SharedWorkingFolderEntry } from '../../../types/sharedWorkingFolder';
import { SHARED_DISPLAY_STATE_CLASSES, SHARED_DISPLAY_STATE_LABELS } from '../../../utils/sharedDisplayState';
import { ConfirmationDialog } from '../../common/ConfirmationDialog';

interface SharedFoldersDialogProps {
  isOpen: boolean;
  onClose: () => void;
  projectId: string;
  folders: SharedWorkingFolderEntry[];
  canEdit: boolean;
  onChanged: () => Promise<void> | void;
  /** Open the rename form for this folder on open (context-menu entry point). */
  initialRenameFolderId?: string | null;
  /** Open the remove confirmation for this folder on open (context-menu entry point). */
  initialRemoveFolderId?: string | null;
  /** Open the dialog directly in the create form (R1: "New shared working folder"
   *  root-menu entry point; works with zero existing shared folders). */
  initialCreateMode?: boolean;
}

type Mode = { kind: 'list' } | { kind: 'create' } | { kind: 'rename'; folder: SharedWorkingFolderEntry };

/**
 * Shared working folders management (plan §9.1): create/rename dialogs,
 * remove with the standard delete confirmation (D6 — no special "others are
 * using" gate, no type-in-name mechanism), reconcile button, and the
 * per-notebook link health list with the shared badge (E2 mapper).
 */
export function SharedFoldersDialog({
  isOpen,
  onClose,
  projectId,
  folders,
  canEdit,
  onChanged,
  initialRenameFolderId,
  initialRemoveFolderId,
  initialCreateMode = false,
}: SharedFoldersDialogProps) {
  const [mode, setMode] = useState<Mode>({ kind: 'list' });
  const [name, setName] = useState('');
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [folderToRemove, setFolderToRemove] = useState<SharedWorkingFolderEntry | null>(null);
  const [isRemoving, setIsRemoving] = useState(false);
  const [reconcilingId, setReconcilingId] = useState<string | null>(null);
  const [reconcileSummary, setReconcileSummary] = useState<string | null>(null);

  // Reset mode exactly once per OPEN, not on every folders refresh: a refresh
  // mid-session (create/rename/remove/reconcile all trigger onChanged) must not
  // wipe the reconcile summary or snap the dialog back to the entry mode
  // (S3-01 and the create/remove mode-reset deviations in the UI test run).
  useEffect(() => {
    if (!isOpen) {
      return;
    }
    const renameTarget = initialRenameFolderId
      ? folders.find((folder) => folder.folderId === initialRenameFolderId)
      : undefined;
    const removeTarget = initialRemoveFolderId
      ? folders.find((folder) => folder.folderId === initialRemoveFolderId)
      : undefined;
    if (renameTarget) {
      setMode({ kind: 'rename', folder: renameTarget });
      setName(renameTarget.name);
    } else if (initialCreateMode) {
      setMode({ kind: 'create' });
      setName('');
    } else {
      setMode({ kind: 'list' });
      setName('');
    }
    setFolderToRemove(removeTarget ?? null);
    setError(null);
    setReconcileSummary(null);
    // Intentionally keyed on open transition + entry-point ids only: `folders`
    // changes must not re-run this effect while the dialog stays open.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isOpen, initialCreateMode, initialRenameFolderId, initialRemoveFolderId]);

  // Late-arriving entry targets: when the dialog opens before the folder list
  // has loaded, the rename/remove target ids stay unresolved. Resolve them once
  // the list arrives — without re-running the open-reset above (which would
  // wipe a reconcile summary on every refresh). The user-interacted flag stops
  // the resolution from fighting a deliberate Back/dismiss navigation.
  const userInteractedRef = React.useRef(false);
  useEffect(() => {
    userInteractedRef.current = false;
  }, [isOpen]);

  useEffect(() => {
    if (!isOpen || userInteractedRef.current) {
      return;
    }
    if (initialRenameFolderId && mode.kind !== 'rename') {
      const renameTarget = folders.find((folder) => folder.folderId === initialRenameFolderId);
      if (renameTarget) {
        setMode({ kind: 'rename', folder: renameTarget });
        setName(renameTarget.name);
      }
    }
    if (initialRemoveFolderId && folderToRemove == null) {
      const removeTarget = folders.find((folder) => folder.folderId === initialRemoveFolderId);
      if (removeTarget) {
        setFolderToRemove(removeTarget);
      }
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isOpen, initialRenameFolderId, initialRemoveFolderId, folders]);

  useEffect(() => {
    if (!isOpen) {
      return;
    }
    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape' && !isSubmitting && !isRemoving && !folderToRemove) {
        onClose();
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [isOpen, isSubmitting, isRemoving, folderToRemove, onClose]);

  const handleSubmit = async (event: React.FormEvent) => {
    event.preventDefault();
    if (!name.trim()) {
      setError('Name is required.');
      return;
    }

    try {
      setIsSubmitting(true);
      setError(null);
      if (mode.kind === 'create') {
        await sharedWorkingFoldersApi.create(projectId, name.trim());
      } else if (mode.kind === 'rename') {
        await sharedWorkingFoldersApi.rename(projectId, mode.folder.folderId, name.trim());
      }
      try { window.dispatchEvent(new Event('refresh-project-shared')); } catch { /* noop */ }
      await onChanged();
      setMode({ kind: 'list' });
      setName('');
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Failed to save shared working folder';
      setError(message);
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleRemoveConfirm = async () => {
    if (!folderToRemove) {
      return;
    }

    try {
      setIsRemoving(true);
      setError(null);
      // D1: remove deletes — no .trash, no purge path.
      await sharedWorkingFoldersApi.remove(projectId, folderToRemove.folderId);
      try { window.dispatchEvent(new Event('refresh-project-shared')); } catch { /* noop */ }
      await onChanged();
      setFolderToRemove(null);
      setMode({ kind: 'list' });
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Failed to remove shared working folder';
      setError(message);
    } finally {
      setIsRemoving(false);
    }
  };

  const handleReconcile = async (folder: SharedWorkingFolderEntry) => {
    try {
      setReconcilingId(folder.folderId);
      setError(null);
      const result = await sharedWorkingFoldersApi.reconcile(projectId, folder.folderId);
      setReconcileSummary(
        `${folder.name}: ${result.linkedCount}/${result.totalCount} notebooks linked.`,
      );
      try { window.dispatchEvent(new Event('refresh-project-shared')); } catch { /* noop */ }
      await onChanged();
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Failed to reconcile shared working folder';
      setError(message);
    } finally {
      setReconcilingId(null);
    }
  };

  if (!isOpen) {
    return null;
  }

  const dialogMarkup = (
    <div className="fixed inset-0 z-[9999] flex items-start justify-center bg-black bg-opacity-50">
      <div className="mx-4 mt-24 w-full max-w-lg rounded-lg bg-white p-6 shadow-xl" data-testid="shared-folders-dialog">
        {mode.kind === 'list' ? (
          <>
            <h2 className="mb-4 text-lg font-bold text-gray-900">Shared working folders</h2>
            {reconcileSummary && (
              <p className="mb-3 text-sm text-gray-600" data-testid="shared-reconcile-summary">{reconcileSummary}</p>
            )}
            {folders.length === 0 ? (
              <p className="mb-4 text-sm text-gray-500" data-testid="shared-folders-empty">
                No shared working folders yet. Create one to give every notebook a common working area.
              </p>
            ) : (
              <ul className="mb-4 space-y-2" data-testid="shared-folders-list">
                {folders.map((folder) => (
                  <li key={folder.folderId} className="rounded border border-gray-200 p-3">
                    <div className="flex items-center justify-between gap-2">
                      <span className="text-sm font-medium text-gray-900">{folder.name}</span>
                      <span
                        className={`rounded border px-2 py-0.5 text-xs ${SHARED_DISPLAY_STATE_CLASSES[folder.displayState]}`}
                        data-testid={`shared-badge-${folder.folderId}`}
                      >
                        {SHARED_DISPLAY_STATE_LABELS[folder.displayState]}
                      </span>
                    </div>
                    {folder.errorMessage && (
                      <p className="mt-1 text-xs text-red-600">{folder.errorMessage}</p>
                    )}
                    {canEdit && (
                      <div className="mt-2 flex gap-2">
                        <button
                          type="button"
                          className="rounded border border-gray-300 px-2 py-1 text-xs hover:bg-gray-50"
                          onClick={() => { userInteractedRef.current = true; setMode({ kind: 'rename', folder }); setName(folder.name); }}
                          data-testid={`shared-rename-${folder.folderId}`}
                        >
                          Rename
                        </button>
                        <button
                          type="button"
                          className="rounded border border-gray-300 px-2 py-1 text-xs hover:bg-gray-50"
                          onClick={() => void handleReconcile(folder)}
                          disabled={reconcilingId === folder.folderId}
                          data-testid={`shared-reconcile-${folder.folderId}`}
                        >
                          {reconcilingId === folder.folderId ? 'Checking…' : 'Check shared folders'}
                        </button>
                        <button
                          type="button"
                          className="rounded border border-red-300 px-2 py-1 text-xs text-red-600 hover:bg-red-50"
                          onClick={() => { userInteractedRef.current = true; setFolderToRemove(folder); }}
                          data-testid={`shared-remove-${folder.folderId}`}
                        >
                          Remove
                        </button>
                      </div>
                    )}
                  </li>
                ))}
              </ul>
            )}
            {error && (
              <p className="mb-3 text-sm text-red-600" data-testid="shared-dialog-error">{error}</p>
            )}
            <div className="flex justify-end gap-2">
              {canEdit && (
                <button
                  type="button"
                  className="rounded bg-blue-600 px-4 py-2 text-sm font-medium text-white hover:bg-blue-700"
                  onClick={() => { userInteractedRef.current = true; setMode({ kind: 'create' }); setName(''); }}
                  data-testid="shared-create-open"
                >
                  New shared working folder
                </button>
              )}
              <button
                type="button"
                className="rounded border border-gray-300 px-4 py-2 text-sm hover:bg-gray-50"
                onClick={onClose}
              >
                Close
              </button>
            </div>
          </>
        ) : (
          <>
            <h2 className="mb-4 text-lg font-bold text-gray-900">
              {mode.kind === 'create' ? 'New shared working folder' : 'Rename shared working folder'}
            </h2>
            <form onSubmit={(event) => void handleSubmit(event)} className="space-y-4">
              <div>
                <label className="mb-1 block text-sm font-medium text-gray-700" htmlFor="shared-folder-name">
                  Name
                </label>
                <input
                  id="shared-folder-name"
                  type="text"
                  value={name}
                  onChange={(event) => setName(event.target.value)}
                  disabled={isSubmitting}
                  className="w-full rounded border px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-blue-500"
                  placeholder="TeamShare"
                  data-testid="shared-folder-name-input"
                />
                <p className="mt-1 text-xs text-gray-500">
                  The folder appears at the root of every notebook in this project. All notebooks share the same live files.
                </p>
              </div>

              {error && (
                <p className="text-sm text-red-600" data-testid="shared-dialog-error">{error}</p>
              )}

              <div className="flex justify-end gap-2 pt-2">
                <button
                  type="button"
                  onClick={() => { userInteractedRef.current = true; setMode({ kind: 'list' }); }}
                  disabled={isSubmitting}
                  className="rounded border border-gray-300 px-4 py-2 text-sm hover:bg-gray-50 disabled:opacity-50"
                >
                  Back
                </button>
                <button
                  type="submit"
                  disabled={isSubmitting}
                  className="rounded bg-blue-600 px-4 py-2 text-sm font-medium text-white hover:bg-blue-700 disabled:opacity-50"
                  data-testid="shared-folder-submit"
                >
                  {isSubmitting ? 'Saving…' : mode.kind === 'create' ? 'Create' : 'Rename'}
                </button>
              </div>
            </form>
          </>
        )}
      </div>

      <ConfirmationDialog
        isOpen={folderToRemove != null}
        onClose={() => { userInteractedRef.current = true; setFolderToRemove(null); }}
        onConfirm={() => void handleRemoveConfirm()}
        title="Remove shared working folder"
        message={
          folderToRemove
            ? `Remove "${folderToRemove.name}"? This deletes the shared folder and everything inside it, in every notebook. This action cannot be undone.`
            : ''
        }
        confirmText="Remove"
        cancelText="Cancel"
        isLoading={isRemoving}
      />
    </div>
  );

  return createPortal(dialogMarkup, document.body);
}
