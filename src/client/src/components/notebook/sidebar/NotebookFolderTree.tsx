import React, { useState, useCallback, useEffect, useRef, useLayoutEffect, createContext, useContext, useMemo } from 'react';
import { createPortal } from 'react-dom';
import { FileIcon } from '../../common/FileIcon';
import { useParams } from 'react-router';
import { notebookFilesApi } from '../../../services/notebookFiles';
import { api } from '../../../services/api';
import FullScreenEditor from '../../notebook/conversations/FullScreenEditor';
import { useMultiSelect, UseMultiSelectReturn } from '../../../hooks/useMultiSelect';
import { useListKeyboardNavigation } from '../../../hooks/useListKeyboardNavigation';
import { useSidebarKeyboardShortcuts } from '../../../hooks/useSidebarKeyboardShortcuts';
import { useLongPress } from '../../../hooks/useLongPress';
import { useCopyPath } from '../../../hooks/useCopyPath';
import { useFileClipboard } from '../../../hooks/useFileClipboard';
import { isDocumentServerLive } from '../../../services/documentServer';
import {
  BLANK_OFFICE_DOCUMENTS,
  createBlankOfficeFile,
  type BlankOfficeDocumentDefinition,
} from '../../../services/blankOfficeDocuments';

import { getContentTypeFromFileName, formatFileSize } from '../../../utils/fileUtils';
import { notebookPathMatches } from '../../../utils/notebookPath';
import { 
  NotebookFolderTreeDto, 
  NotebookFileDto, 
  CreateNotebookFolderDto,
  NotebookSidebarSelectedItem 
} from '../../../types/notebook';
import { ConfirmationDialog } from '../../common/ConfirmationDialog';
import { useToast } from '../../common/Toast';
import { errorMessage } from '../../../features/notifications/errorToasts';
import { useNotebookHostMounts } from '../../../hooks/useNotebookHostMounts';
import { hostFolderMountsApi } from '../../../services/hostFolderMounts';
import type { NotebookHostMountEntry } from '../../../types/hostFolderMount';
import { HostMountStateBadge } from '../hostMounts/HostMountStateBadge';
import { HostMountCommandDialog } from '../hostMounts/HostMountCommandDialog';
import { MapHostFolderDialog } from '../hostMounts/MapHostFolderDialog';
import { isPathInsideHostMount } from '../../../utils/hostMountDisplayState';
import { useNotebookSharedFolders } from '../../../hooks/useNotebookSharedFolders';
import { sharedWorkingFoldersApi } from '../../../services/sharedWorkingFolders';
import { SHARED_DISPLAY_STATE_CLASSES, SHARED_DISPLAY_STATE_LABELS } from '../../../utils/sharedDisplayState';
import {
  graftLazyMountBranches,
  mergeHostMountListingIntoTree,
} from '../../../utils/hostMountTreeMerge';

// Context for sharing state down the tree
type TreeItem = 
    | { type: 'file'; data: NotebookFileDto; id: string }
    | { type: 'folder'; data: NotebookFolderTreeDto; id: string };

interface NotebookFolderTreeContextType {
    expandedIds: Set<string>;
    toggleExpansion: (id: string) => void;
    multiSelect: UseMultiSelectReturn<TreeItem>;
    focusedId: string | null;
    setFocusedId: (id: string | null) => void;
    handleKeyDown: (event: React.KeyboardEvent) => void;
    searchTerm?: string;
    renamingId?: string | null;
    setRenamingId: (id: string | null) => void;
    isActive: boolean;
    /** Ref that indicates focus should be programmatically applied. Check and reset to false after applying. */
    focusIntentRef: React.MutableRefObject<boolean>;
    /** Mobile detection for touch-friendly single-tap behavior */
    isMobile: boolean;
    /** Track locally-created empty folders that aren't yet in the server tree */
    localEmptyFolders: Set<string>;
    /** Add a locally-created empty folder path */
    addLocalEmptyFolder: (path: string) => void;
    /** Remove a locally-created empty folder (when deleted) */
    removeLocalEmptyFolder: (path: string) => void;
    hostMounts: NotebookHostMountEntry[];
    isAdmin: boolean;
    getMountForPath: (path: string) => NotebookHostMountEntry | undefined;
    getEnclosingMount: (path: string) => NotebookHostMountEntry | undefined;
    /** Shared working folder roots for this project (plan §9.1; not admin-gated). */
    sharedFolders: import('../../../types/sharedWorkingFolder').SharedWorkingFolderEntry[];
    /** Shared root entry whose leaf matches `path` exactly. */
    getSharedRootForPath: (path: string) => import('../../../types/sharedWorkingFolder').SharedWorkingFolderEntry | undefined;
    /** Shared root entry enclosing `path` (child inside a shared folder), if any. */
    getEnclosingSharedFolder: (path: string) => import('../../../types/sharedWorkingFolder').SharedWorkingFolderEntry | undefined;
    /** True when `path` is exactly a shared working folder root. */
    isSharedRoot: (path: string) => boolean;
    /** True when `path` is a child inside a shared working folder. */
    isInsideSharedFolder: (path: string) => boolean;
    loadHostMountListing: (relativePath: string) => Promise<void>;
    listingCompletePaths: Set<string>;
    onOpenMapHostFolderDialog: () => void;
    onCheckMappedFolders: () => void;
    onRemoveMappedFolder: (mountId: string) => void;
    onShowApplyCommand: (mountId: string) => void;
    onShowRemoveCommand: (mountId: string) => void;
    refreshNotebookFiles: () => void;
    /** In-app file clipboard (cut/copy/paste). Files only; folders are never cut/copied. */
    fileClipboard: import('../../../hooks/useFileClipboard').FileClipboardPayload | null;
    /** Queue the selected files for cut/copy (notebook tree, path-keyed). */
    onClipboardCutCopy: (files: { relativePath: string }[], mode: 'cut' | 'copy') => void;
    /** Paste the clipboard into the given destination folder path (undefined = notebook root). */
    onClipboardPasteInto: (destinationFolderPath: string | undefined) => Promise<void>;
}

const NotebookFolderTreeContext = createContext<NotebookFolderTreeContextType | undefined>(undefined);

// Props for the NotebookFileItem component (extracted for useLongPress hook)
interface NotebookFileItemProps {
  file: NotebookFileDto;
  paddingLeft: number;
  canEdit: boolean;
  editingFileId: string | null;
  editingFileName: string;
  isIndexing?: boolean;
  onFileClick: (file: NotebookFileDto) => void;
  onFileContextMenu: (e: React.MouseEvent, file: NotebookFileDto) => void;
  onFileDragStart: (e: React.DragEvent, file: NotebookFileDto) => void;
  onFileDragEnd: (e: React.DragEvent) => void;
  onFileRenameKeyDown: (e: React.KeyboardEvent, fileId: string) => void;
  onSaveFileRename: (fileId: string) => void;
  onEditingFileNameChange: (value: string) => void;
}

/**
 * Individual file item component.
 * Extracted to properly use the useLongPress hook (hooks can't be called in loops).
 */
function NotebookFileItem({
  file,
  paddingLeft,
  canEdit,
  editingFileId,
  editingFileName,
  isIndexing = false,
  onFileClick,
  onFileContextMenu,
  onFileDragStart,
  onFileDragEnd,
  onFileRenameKeyDown,
  onSaveFileRename,
  onEditingFileNameChange,
}: NotebookFileItemProps) {
  const context = useContext(NotebookFolderTreeContext);
  const isSelected = context?.multiSelect.isSelected(file.id);
  const isFocused = context?.focusedId === file.id;
  const isMobile = context?.isMobile ?? false;

  // Long press handler for mobile context menu
  const longPressHandlers = useLongPress({
    onLongPress: (e) => {
      if (!isIndexing && isMobile) {
        // Select the file if not already selected
        if (context && !isSelected) {
          context.multiSelect.setSelection([file.id]);
        }
        // Create a synthetic mouse event for the context menu handler
        onFileContextMenu({ 
          clientX: e.clientX, 
          clientY: e.clientY,
          preventDefault: () => {},
          stopPropagation: () => {},
        } as React.MouseEvent, file);
      }
    },
    disabled: isIndexing || !isMobile,
    threshold: 500,
  });

  return (
    <div
      key={file.relativePath || file.id}
      draggable={canEdit && !isIndexing && editingFileId !== file.id}
      tabIndex={isFocused ? 0 : -1}
      ref={el => {
        // Only apply focus if explicitly requested via keyboard navigation
        // This prevents focus-stealing when polling refreshes the tree
        if (el && isFocused && context?.focusIntentRef.current && context?.isActive) {
          el.focus();
          context.focusIntentRef.current = false;
        }
      }}
      onDragStart={(e) => { if (editingFileId === file.id) { e.preventDefault(); return; } onFileDragStart(e, file); }}
      onDragEnd={onFileDragEnd}
      className={`group flex items-center py-1 px-2 text-sm cursor-pointer outline-none
        ${isSelected ? 'bg-blue-100' : 'hover:bg-gray-100'}
        ${isFocused ? 'ring-2 ring-blue-500 ring-inset' : ''}
        ${isIndexing ? 'opacity-50 cursor-not-allowed' : ''}
      `}
      style={{ paddingLeft: `${paddingLeft + 20}px` }}
      onClick={(e) => {
        if (!isIndexing) {
          // On mobile: single tap opens immediately
          // On desktop: single click selects, double-click opens
          if (isMobile) {
            onFileClick(file);
          } else {
            context?.multiSelect.handleClick(file.id, e);
            context?.setFocusedId(file.id);
          }
        }
      }}
      onDoubleClick={() => {
        if (!isIndexing && !isMobile && editingFileId !== file.id) onFileClick(file);
      }}
      onKeyDown={(e) => context?.handleKeyDown(e)}
      onContextMenu={(e) => !isIndexing && onFileContextMenu(e, file)}
      {...longPressHandlers}
      data-selected={isSelected ? 'true' : 'false'}
      aria-selected={isSelected ? true : undefined}
      data-tour-id="notebook.sidebar.file.item"
      data-file-id={file.id}
      title={isMobile ? "Tap to open, hold for options" : "Double-click or ENTER to open"}
    >
      <FileIcon contentType={getContentTypeFromFileName(file.fileName)} fileName={file.fileName} className="w-4 h-4 mr-2 flex-shrink-0" />
      {editingFileId === file.id ? (
        <input 
          type="text" 
          value={editingFileName} 
          onChange={(e) => onEditingFileNameChange(e.target.value)} 
          onBlur={() => onSaveFileRename(file.id)} 
          onKeyDown={(e) => onFileRenameKeyDown(e, file.id)} 
          className="flex-1 px-1 py-0 text-sm border border-blue-300 rounded focus:outline-none focus:ring-1 focus:ring-blue-500" 
          autoFocus 
        />
      ) : (
        <span className="truncate flex-grow" title={file.fileName}>{file.fileName}</span>
      )}
      <span className="text-xs text-gray-500 ml-2 flex-shrink-0">{formatFileSize(file.fileSize)}</span>
    </div>
  );
}

interface NotebookFolderTreeProps {
  tree: NotebookFolderTreeDto | null;
  notebookName?: string;
  selectedItem: NotebookSidebarSelectedItem | null;
  onItemSelect: (type: 'notebookFiles', id: string) => void;
  onCreateFolder?: (parentFolderPath: string | undefined, folderData: CreateNotebookFolderDto) => Promise<void>;
  onRenameFolder?: (folderPath: string, newName: string) => Promise<void>;
  onDeleteFolder?: (folderPath: string) => Promise<void>;
  onMoveFile?: (fileId: string, destinationFolderPath: string | undefined) => Promise<void>;
  onDeleteFile?: (fileId: string) => Promise<void>;
  onRenameFile?: (fileId: string, newName: string) => Promise<void>;
  onUploadToFolder?: (folderPath?: string) => void;
  onPublishToProject?: (files: NotebookFileDto[]) => void;
  onPreviewFile?: (file: NotebookFileDto) => void;
  canEdit: boolean;
  searchTerm?: string;
  // Home page functionality
  homePageFileId?: string;
  onSetHomePage?: (fileId: string | null) => void;
  
  // Coordination props
  activeSection?: string;
  onSectionActivate?: (section: string) => void;
  isAdmin?: boolean;
  onRefreshFiles?: () => void;
}

/**
 * "Upload Files" menu item for shared working folder nodes (plan §9.5): a hidden
 * file input that uploads through the shared upload endpoint — never the
 * DB-row notebook upload path.
 */
function SharedUploadMenuItem({ projectId, targetPath, onUploaded }: { projectId?: string; targetPath: string; onUploaded: () => void }) {
  const inputRef = useRef<HTMLInputElement | null>(null);

  const handleChange = async (event: React.ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(event.target.files ?? []);
    if (!projectId || files.length === 0) {
      return;
    }
    try {
      for (const file of files) {
                await sharedWorkingFoldersApi.upload(projectId, `${targetPath ? targetPath + '/' : ''}${file.name}`, file);
      }
      onUploaded();
    } catch {
      // surfaced by the next tree refresh; menu already closed
    }
  };

  return (
    <>
      <button
        className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100"
        data-testid="shared-menu-upload"
        onClick={() => inputRef.current?.click()}
      >
        Upload Files
      </button>
      <input ref={inputRef} type="file" multiple style={{ display: 'none' }} onChange={handleChange} data-testid="shared-upload-input" />
    </>
  );
}

interface NotebookFolderNodeProps {
  folder: NotebookFolderTreeDto;
  level: number;
  notebookName?: string;
  selectedItem: NotebookSidebarSelectedItem | null;
  onItemSelect: (type: 'notebookFiles', id: string) => void;
  onCreateFolder?: (parentFolderPath: string | undefined, folderData: CreateNotebookFolderDto) => Promise<void>;
  onRenameFolder?: (folderPath: string, newName: string) => Promise<void>;
  onDeleteFolder?: (folderPath: string) => Promise<void>;
  onMoveFile?: (fileId: string, destinationFolderPath: string | undefined) => Promise<void>;
  onDeleteFile?: (fileId: string) => Promise<void>;
  onRenameFile?: (fileId: string, newName: string) => Promise<void>;
  onUploadToFolder?: (folderPath?: string) => void;
  onPublishToProject?: (files: NotebookFileDto[]) => void;
  onPreviewFile?: (file: NotebookFileDto) => void;
  // Home page functionality
  homePageFileId?: string;
  onSetHomePage?: (fileId: string | null) => void;
  canEdit: boolean;
  registerOpenMenu: (closer: () => void) => void;
  searchTerm?: string;
}

const NotebookFolderNodeComponent: React.FC<NotebookFolderNodeProps> = ({
  folder,
  level,
  notebookName,
  selectedItem,
  onItemSelect,
  onCreateFolder,
  onRenameFolder,
  onDeleteFolder,
  onMoveFile,
  onDeleteFile,
  onRenameFile,
  onUploadToFolder,
  onPublishToProject,
  onPreviewFile,
  canEdit,
  registerOpenMenu,
  searchTerm,
  homePageFileId,
  onSetHomePage
}) => {
  const { showToast } = useToast();
  const context = useContext(NotebookFolderTreeContext);

  // Helper function to check if a folder has matching descendants
  const hasMatchingDescendants = (folderNode: NotebookFolderTreeDto, term: string): boolean => {
    const hasMatchingFiles = folderNode.files.some(file => 
      file.fileName.toLowerCase().includes(term)
    );
    if (hasMatchingFiles) return true;
    return folderNode.subFolders.some(subFolder => 
      subFolder.name.toLowerCase().includes(term) || 
      hasMatchingDescendants(subFolder, term)
    );
  };

  // Filter function for search
  const filterBySearch = (searchTerm: string) => {
    if (!searchTerm?.trim()) {
      return {
        filteredSubFolders: folder.subFolders,
        filteredFiles: folder.files,
        shouldShow: true
      };
    }
    const term = searchTerm.toLowerCase().trim();
    const filteredSubFolders = folder.subFolders.filter(subFolder => {
      const nameMatches = subFolder.name.toLowerCase().includes(term);
      const hasMatchingChildren = hasMatchingDescendants(subFolder, term);
      return nameMatches || hasMatchingChildren;
    });
    const filteredFiles = folder.files.filter(file => 
      file.fileName.toLowerCase().includes(term)
    );
    const shouldShow = filteredSubFolders.length > 0 || filteredFiles.length > 0 || folder.name.toLowerCase().includes(term);
    return { filteredSubFolders, filteredFiles, shouldShow };
  };

  const { filteredSubFolders, filteredFiles, shouldShow } = filterBySearch(searchTerm || '');
  
  if (searchTerm && !shouldShow) {
    return null;
  }

  const [isEditing, setIsEditing] = useState(false);
  const [editName, setEditName] = useState(folder.name);
  const [showContextMenu, setShowContextMenu] = useState(false);
  const [showFileContextMenu, setShowFileContextMenu] = useState(false);
  const [contextMenuPosition, setContextMenuPosition] = useState({ x: 0, y: 0 });
  const [selectedContextFile, setSelectedContextFile] = useState<NotebookFileDto | null>(null);
  const [isCreatingSubfolder, setIsCreatingSubfolder] = useState(false);
  const [newSubfolderName, setNewSubfolderName] = useState('');
  const [dragOverFolder, setDragOverFolder] = useState<string | null>(null);
  const [editingFileId, setEditingFileId] = useState<string | null>(null);
  const [editingFileName, setEditingFileName] = useState('');
  const [isMdEditorOpen, setIsMdEditorOpen] = useState(false);
  const [mdEditorContent, setMdEditorContent] = useState('');
  const [mdEditorLoading, setMdEditorLoading] = useState(false);
  const [mdEditorError, setMdEditorError] = useState<string | undefined>(undefined);
  const [isCreatingMd, setIsCreatingMd] = useState(false);
  const [creatingMdFolderPath, setCreatingMdFolderPath] = useState<string>('');
  const [creatingMdFileName, setCreatingMdFileName] = useState<string>('');
  // N2-01: relative path of a markdown file created through the shared upload
  // endpoint in this editor session; its Save routes back to that endpoint.
  const [sharedCreatedMdPath, setSharedCreatedMdPath] = useState<string | null>(null);
  const [officeDocsAvailable, setOfficeDocsAvailable] = useState(false);
  const officeDocsCheckRef = useRef(0);

  const { projectId, notebookId } = useParams<{ projectId: string; notebookId: string }>();

  const menuRef = useRef<HTMLDivElement | null>(null);

  // Clamp an open context menu into the viewport. Rounds to whole pixels so the
  // clamped position is a layout fixed point: fractional rects (browser zoom,
  // fractional DPR) previously made measure -> clamp -> re-measure oscillate and
  // tripped React #185 (max update depth) from inside this layout effect. The
  // effect also no longer re-runs on its own position output; it clamps when a
  // menu opens, when its content changes height/width, and on resize/zoom.
  const clampMenuIntoViewport = useCallback(() => {
        if (!menuRef.current) return;
        const rect = menuRef.current.getBoundingClientRect();
        const margin = 8;
        let newX = contextMenuPosition.x;
        let newY = contextMenuPosition.y;
        if (rect.right + margin > window.innerWidth) {
            newX = Math.max(margin, Math.round(newX - (rect.right + margin - window.innerWidth)));
        }
        if (rect.bottom + margin > window.innerHeight) {
            newY = Math.max(margin, Math.round(newY - (rect.bottom + margin - window.innerHeight)));
        }
        if (newX !== contextMenuPosition.x || newY !== contextMenuPosition.y) {
            setContextMenuPosition({ x: newX, y: newY });
        }
  }, [contextMenuPosition.x, contextMenuPosition.y]);

  useLayoutEffect(() => {
        if (showContextMenu || showFileContextMenu) {
            clampMenuIntoViewport();
        }
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [showContextMenu, showFileContextMenu, officeDocsAvailable]);

  useEffect(() => {
        if (!showContextMenu && !showFileContextMenu) return;
        const handleReclamp = () => clampMenuIntoViewport();
        window.addEventListener('resize', handleReclamp);
        return () => window.removeEventListener('resize', handleReclamp);
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [showContextMenu, showFileContextMenu, clampMenuIntoViewport]);

  const [showDeleteFolderConfirm, setShowDeleteFolderConfirm] = useState(false);
  const [showDeleteFileConfirm, setShowDeleteFileConfirm] = useState(false);
  const [folderToDelete, setFolderToDelete] = useState<string | null>(null);
  const [fileToDelete, setFileToDelete] = useState<NotebookFileDto | null>(null);

  const mountEntry = context?.getMountForPath(folder.relativePath || '') ?? null;
  const isMountRoot = mountEntry != null;
  const enclosingMount = context?.getEnclosingMount(folder.relativePath || '') ?? null;
  const isInsideMount = enclosingMount != null;
  const isLinkedFolder = isMountRoot || isInsideMount;
  // Shared working folder context (plan §9.2, R-B/R-C): the shared ROOT is
  // protected (rename/move/delete hidden); CHILDREN inside it are fully
  // mutable and route to the shared endpoints.
  const sharedRootEntry = folder.isShared || folder.relativePath
    ? (context?.getSharedRootForPath(folder.relativePath || '') ?? null)
    : null;
  const isSharedRootNode = folder.isShared === true || sharedRootEntry != null;
  const enclosingShared = context?.getEnclosingSharedFolder(folder.relativePath || '') ?? null;
  const insideShared = !isSharedRootNode && enclosingShared != null;
  const canExpandEmptyLinkedMount = mountEntry?.displayState === 'Linked';
  const displaySubFolders = filteredSubFolders;
  const displayFiles = filteredFiles;
  const hasRenderableChildren = displaySubFolders.length > 0 || displayFiles.length > 0;
  const needsLazyListing = Boolean(
    isLinkedFolder
    && folder.relativePath
    && context
    && !context.listingCompletePaths.has(folder.relativePath),
  );
  const hasChildren = hasRenderableChildren || canExpandEmptyLinkedMount || needsLazyListing;
  const hasActiveSearch = Boolean(searchTerm?.trim());
  const expansionId = folder.relativePath || 'ROOT';
  const isExpanded = hasActiveSearch || (context?.expandedIds.has(expansionId) ?? true);
  const requestLinkedFolderListing = useCallback(() => {
    if (!folder.relativePath || !context) return;
    if (!isLinkedFolder) return;
    if (context.listingCompletePaths.has(folder.relativePath)) return;
    void context.loadHostMountListing(folder.relativePath);
  }, [context, folder.relativePath, isLinkedFolder]);
  const toggleExpand = useCallback(() => {
    context?.toggleExpansion(expansionId);
    requestLinkedFolderListing();
  }, [context, expansionId, requestLinkedFolderListing]);
  const paddingLeft = level === 0 ? 0 : level * 20 + 8;
  const openCreateSubfolderInput = useCallback(() => {
    if (!isExpanded) {
      toggleExpand();
    }
    setIsCreatingSubfolder(true);
    setShowContextMenu(false);
  }, [isExpanded, toggleExpand]);

  const handleToggleExpand = useCallback((e: React.MouseEvent) => {
    e.stopPropagation();
    toggleExpand();
  }, [toggleExpand]);

  const handleFileClick = useCallback((file: NotebookFileDto) => {
    onPreviewFile?.(file);
  }, [onPreviewFile]);

  const handleContextMenu = useCallback((e: React.MouseEvent) => {
    window.dispatchEvent(new Event('close-context-menus'));
    registerOpenMenu(() => {
      setShowContextMenu(false);
      setShowFileContextMenu(false);
    });
    e.preventDefault();
    e.stopPropagation();
    // Preserve an existing multi-selection when right-clicking one of its
    // members (so bulk actions can target the whole selection); otherwise
    // collapse to just this folder, matching file right-click behavior.
    if (context && folder.relativePath && !context.multiSelect.isSelected(folder.relativePath)) {
      context.multiSelect.setSelection([folder.relativePath]);
    }
    setContextMenuPosition({ x: e.clientX, y: e.clientY });
    setShowContextMenu(true);
    if (canEdit && !isLinkedFolder) {
      // Only the latest open's answer counts, so an older, slower check can't
      // switch the items on after a newer one found DocumentServer down.
      const check = ++officeDocsCheckRef.current;
      setOfficeDocsAvailable(false);
      void isDocumentServerLive().then((live) => {
        if (officeDocsCheckRef.current === check) setOfficeDocsAvailable(live);
      });
    }
  }, [registerOpenMenu, context, folder.relativePath, canEdit, isLinkedFolder]);

  const handleStartRename = useCallback(() => {
    setIsEditing(true);
    setEditName(folder.name);
    setShowContextMenu(false);
  }, [folder.name]);

  const handleSaveRename = useCallback(async () => {
    if (editName.trim() && editName !== folder.name && folder.relativePath) {
      try {
        if (insideShared && canEdit) {
          // Shared child (R-B): byte-move under the shared root via the shared
          // rename endpoint. Every notebook sees it.
          await sharedWorkingFoldersApi.renameEntry(projectId!, folder.relativePath, editName.trim());
          try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
        } else {
          await onRenameFolder?.(folder.relativePath, editName.trim());
          try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
        }
        setIsEditing(false);
      } catch (error) {
        console.error('Failed to rename folder:', error);
        showToast({ type: 'error', title: 'Failed to rename folder', message: 'Please try again.' });
      }
    } else {
      setIsEditing(false);
      setEditName(folder.name);
    }
  }, [editName, folder.name, folder.relativePath, onRenameFolder, insideShared, canEdit, projectId]);

  const handleCancelRename = useCallback(() => {
    setIsEditing(false);
    setEditName(folder.name);
  }, [folder.name]);

  // Handle renaming trigger from keyboard shortcut
  useEffect(() => {
      if (context?.renamingId) {
          // Check if this folder needs renaming
          if (context.renamingId === folder.relativePath) {
              handleStartRename();
              context.setRenamingId(null);
              return;
          }
          // Check if a file in this folder needs renaming
          const fileToRename = folder.files.find(f => f.id === context.renamingId);
          if (fileToRename) {
              setEditingFileId(context.renamingId);
              setEditingFileName(fileToRename.fileName);
              setShowFileContextMenu(false); // Ensure menu is closed
              context.setRenamingId(null);
          }
      }
  }, [context?.renamingId, folder.relativePath, folder.files, handleStartRename, context]);

  const handleKeyDown = useCallback((e: React.KeyboardEvent) => {
    // Stop propagation for all keys to prevent tree navigation while renaming
    e.stopPropagation();
    
    if (e.key === 'Enter') handleSaveRename();
    else if (e.key === 'Escape') handleCancelRename();
  }, [handleSaveRename, handleCancelRename]);

  const handleDeleteFolder = useCallback(async () => {
    if (!folder.relativePath || !onDeleteFolder) return;
    setFolderToDelete(folder.relativePath);
    setShowDeleteFolderConfirm(true);
    setShowContextMenu(false);
  }, [folder.relativePath, folder.name, onDeleteFolder]);

  const handleDeleteFolderConfirm = async () => {
    if (folderToDelete && onDeleteFolder) {
      try {
        await onDeleteFolder(folderToDelete);
        // Remove from local empty folders if it was tracked there
        context?.removeLocalEmptyFolder(folderToDelete);
        try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
      } catch (error) {
        console.error('Failed to delete folder:', error);
        showToast({ type: 'error', title: 'Failed to delete folder', message: 'Please try again.' });
      }
    }
    setShowDeleteFolderConfirm(false);
    setFolderToDelete(null);
  };

  const handleDeleteFolderCancel = () => {
    setShowDeleteFolderConfirm(false);
    setFolderToDelete(null);
  };

  const handleCreateSubfolder = useCallback(async () => {
    if (!newSubfolderName.trim()) return;
    if (!insideShared && !isSharedRootNode && !onCreateFolder) return;
    try {
      const folderName = newSubfolderName.trim();
      if ((insideShared || isSharedRootNode) && projectId) {
        // Shared folder (R-B, §9.5): mkdir through the shared endpoint — the shared
        // ROOT receives child folders too (plan §9.5: Create Subfolder ✔ at the root).
        await sharedWorkingFoldersApi.createFolder(projectId, `${folder.relativePath || ''}/${folderName}`.replace(/^\//, ''));
        try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
        setIsCreatingSubfolder(false);
        setNewSubfolderName('');
        return;
      }
      await onCreateFolder!(folder.relativePath || undefined, { name: folderName });
      
      // Add to local empty folders so it appears immediately
      // The server created the physical directory, but won't return it in tree until it has files
      const newFolderPath = folder.relativePath ? `${folder.relativePath}/${folderName}` : folderName;
      
      if (context?.addLocalEmptyFolder) {
        context.addLocalEmptyFolder(newFolderPath);
      }
      
      setIsCreatingSubfolder(false);
      setNewSubfolderName('');
      // Don't refresh - the empty folder won't be in server response, rely on local state
    } catch (error) {
      console.error('Failed to create subfolder:', error);
      showToast({ type: 'error', title: 'Failed to create subfolder', message: 'Please try again.' });
    }
  }, [newSubfolderName, folder.relativePath, onCreateFolder, context, insideShared, isSharedRootNode, projectId]);

  const getUniqueMarkdownFileName = useCallback((proposedName: string) => {
    const ensureMdExt = (name: string) => name.toLowerCase().endsWith('.md') ? name : `${name}.md`;
    const sanitized = ensureMdExt(proposedName.trim() || 'Untitled.md');
    const existing = new Set(folder.files.map(f => f.fileName.toLowerCase()));
    if (!existing.has(sanitized.toLowerCase())) return sanitized;
    const dot = sanitized.lastIndexOf('.');
    const base = dot > 0 ? sanitized.substring(0, dot) : sanitized;
    const ext = dot > 0 ? sanitized.substring(dot) : '';
    let i = 2;
    let candidate = `${base} (${i})${ext}`;
    while (existing.has(candidate.toLowerCase())) {
      i += 1;
      candidate = `${base} (${i})${ext}`;
    }
    return candidate;
  }, [folder.files]);

  const handleNewMarkdownFile = useCallback(async () => {
    if (!canEdit || !projectId || !notebookId) return;
    setShowContextMenu(false);
    setMdEditorError(undefined);
    setMdEditorLoading(true);
    try {
      const finalName = getUniqueMarkdownFileName('New Markdown.md');
      const targetFolderPath = folder.relativePath || '';
      const title = finalName.replace(/\.md$/i, '');
      const initialContent = `# ${title}\n\n`;
      const file = new File([initialContent], finalName, { type: 'text/markdown' });
      if (insideShared || isSharedRootNode) {
        // Shared folder (R-B, §9.5): the file lands under the shared root via
        // the shared upload endpoint — never through the DB-row upload path.
        const targetPath = `${targetFolderPath ? targetFolderPath + '/' : ''}${finalName}`;
        await sharedWorkingFoldersApi.upload(projectId, targetPath, file);
        try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
        // N2-01: the editor portal requires a target record. A shared child has
        // no NotebookFile row, so record the created virtual file by path: the
        // editor opens, and saveMarkdownEditor routes the save back through the
        // shared upload endpoint (no DB row is ever created, R3/R-E).
        setSelectedContextFile({
          id: `shared-created:${targetPath}`,
          fileName: finalName,
          relativePath: targetPath,
          fileSize: file.size,
          lastModifiedUtc: new Date().toISOString(),
          fileHash: '',
          index: false,
          isIndexed: false,
          isLinked: true,
          isShared: true,
        });
        setSharedCreatedMdPath(targetPath);
        setMdEditorContent(initialContent);
        setIsMdEditorOpen(true);
        return;
      }
      const result = await notebookFilesApi.uploadFiles(projectId, notebookId, [file], targetFolderPath, false);
      const created = result?.find?.(f => f.fileName === finalName) || null;
      if (created) setSelectedContextFile(created);
      try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
      setMdEditorContent(initialContent);
      setIsMdEditorOpen(true);
      setIsCreatingMd(false);
      setCreatingMdFolderPath('');
      setCreatingMdFileName('');
    } catch (err) {
      setMdEditorError('Failed to create markdown file.');
    } finally {
      setMdEditorLoading(false);
    }
  }, [canEdit, projectId, notebookId, folder.relativePath, getUniqueMarkdownFileName, insideShared, isSharedRootNode]);

  const handleNewOfficeDocument = useCallback(async (definition: BlankOfficeDocumentDefinition) => {
    if (!canEdit || !projectId || !notebookId) return;
    setShowContextMenu(false);
    try {
      const file = await createBlankOfficeFile(definition.kind, folder.files.map(f => f.fileName));
      if (insideShared || isSharedRootNode) {
        // Shared folder (R-B, §9.5): office creation is the same shared upload call.
        await sharedWorkingFoldersApi.upload(projectId, `${folder.relativePath ? folder.relativePath + '/' : ''}${file.name}`, file);
        try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
        return;
      }
      const result = await notebookFilesApi.uploadFiles(projectId, notebookId, [file], folder.relativePath || '', false);
      // The server may store it under another name; open whatever it actually stored.
      const created = result?.find?.(f => f.fileName === file.name) ?? result?.[0] ?? null;
      try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
      if (created) onPreviewFile?.(created);
    } catch (err) {
      console.error(`Failed to create ${definition.displayName}:`, err);
      showToast({ type: 'error', title: `Couldn't create ${definition.displayName}`, message: 'Please try again.' });
    }
  }, [canEdit, projectId, notebookId, folder.files, folder.relativePath, onPreviewFile, showToast, insideShared, isSharedRootNode]);

  const handleFileContextMenu = useCallback((e: React.MouseEvent, file: NotebookFileDto) => {
    window.dispatchEvent(new Event('close-context-menus'));
    registerOpenMenu(() => {
      setShowContextMenu(false);
      setShowFileContextMenu(false);
    });
    e.preventDefault();
    e.stopPropagation();
    
    // Auto-select
    if (context) {
        if (!context.multiSelect.isSelected(file.id)) {
            context.multiSelect.setSelection([file.id]);
        }
    }
    
    setSelectedContextFile(file);
    setContextMenuPosition({ x: e.clientX, y: e.clientY });
    setShowFileContextMenu(true);
  }, [registerOpenMenu, context]);

  const isMarkdownFile = (file?: NotebookFileDto | null) => {
    if (!file) return false;
    const ct = getContentTypeFromFileName(file.fileName);
    return file.fileName.toLowerCase().endsWith('.md') || ct === 'text/markdown' || ct === 'text/x-markdown';
  };

  const openMarkdownEditor = useCallback(async () => {
    if (!selectedContextFile || !projectId || !notebookId) return;
    if (!isMarkdownFile(selectedContextFile)) return;
    setShowFileContextMenu(false);
    setMdEditorError(undefined);
    setMdEditorLoading(true);
    try {
      if (selectedContextFile.isShared) {
        // Shared child (R-B): there is no NotebookFile row, so the markdown
        // shadow endpoint cannot serve it — read the bytes by path through the
        // notebook content endpoint, whose linked fallback resolves shared roots.
        const blob = await notebookFilesApi.getNotebookFileContent(projectId, notebookId, selectedContextFile.relativePath, selectedContextFile.fileHash, true);
        const text = await blob.text();
        setMdEditorContent(text);
        setSharedCreatedMdPath(null);
        setIsMdEditorOpen(true);
        return;
      }
      const { blob } = await notebookFilesApi.getNotebookFileMarkdownContent(projectId, notebookId, selectedContextFile.id);
      const text = await blob.text();
      setMdEditorContent(text);
      setIsMdEditorOpen(true);
    } catch (err) {
      try {
        const blob = await notebookFilesApi.getNotebookFileContent(projectId, notebookId, selectedContextFile.relativePath, selectedContextFile.fileHash);
        const text = await blob.text();
        setMdEditorContent(text);
        setIsMdEditorOpen(true);
      } catch (e) {
        setMdEditorError('Failed to load markdown content.');
      }
    } finally {
      setMdEditorLoading(false);
    }
  }, [selectedContextFile, projectId, notebookId]);

  const closeMarkdownEditor = useCallback((_current?: string) => {
    setIsMdEditorOpen(false);
    setMdEditorError(undefined);
    setIsCreatingMd(false);
    setCreatingMdFolderPath('');
    setCreatingMdFileName('');
    setSharedCreatedMdPath(null);
  }, []);

  const saveMarkdownEditor = useCallback(async (newContent: string) => {
    if (!projectId || !notebookId) return;
    setMdEditorLoading(true);
    setMdEditorError(undefined);
    try {
      let folderPath = '';
      let fileName = '';
      if (isCreatingMd) {
        folderPath = creatingMdFolderPath;
        fileName = creatingMdFileName;
      } else if (selectedContextFile) {
        const relPath = selectedContextFile.relativePath || selectedContextFile.fileName;
        folderPath = relPath.includes('/') ? relPath.substring(0, relPath.lastIndexOf('/')) : '';
        fileName = selectedContextFile.fileName;
      } else {
        throw new Error('No target file specified');
      }
      const markdownFile = new File([newContent], fileName, { type: 'text/markdown' });
      const sharedSavePath = sharedCreatedMdPath
        || (selectedContextFile?.isShared ? (selectedContextFile.relativePath || selectedContextFile.fileName) : null);
      if (sharedSavePath) {
        // Shared child (R-B): the save writes bytes under the shared root via
        // the shared upload endpoint — no NotebookFile row is ever created (R3/R-E).
        await sharedWorkingFoldersApi.upload(projectId, sharedSavePath, markdownFile);
      } else {
        await notebookFilesApi.uploadFiles(projectId, notebookId, [markdownFile], folderPath, false);
      }
      try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
      setIsMdEditorOpen(false);
      setIsCreatingMd(false);
      setCreatingMdFolderPath('');
      setCreatingMdFileName('');
      setSharedCreatedMdPath(null);
      setSelectedContextFile(null);
    } catch (err) {
      setMdEditorError('Failed to save markdown file.');
    } finally {
      setMdEditorLoading(false);
    }
  }, [selectedContextFile, isCreatingMd, creatingMdFolderPath, creatingMdFileName, projectId, notebookId, sharedCreatedMdPath]);

  const handleDeleteFile = useCallback(async () => {
    if (!selectedContextFile || !onDeleteFile) {
      setShowFileContextMenu(false);
      return;
    }
    setFileToDelete(selectedContextFile);
    setShowDeleteFileConfirm(true);
    setShowFileContextMenu(false);
  }, [selectedContextFile, onDeleteFile]);

  const handleDeleteFileConfirm = async () => {
    if (fileToDelete) {
      try {
        if (fileToDelete.isShared && projectId) {
          // Shared child (R-B): delete removes bytes under the shared root via
          // the shared delete endpoint — never a DB-row delete.
          await sharedWorkingFoldersApi.deleteEntry(projectId, fileToDelete.relativePath);
        } else if (onDeleteFile) {
          await onDeleteFile(fileToDelete.id);
        }
        try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
      } catch (error) {
        console.error('Failed to delete file:', error);
        showToast({ type: 'error', title: 'Failed to delete file', message: 'Please try again.' });
      }
    }
    setShowDeleteFileConfirm(false);
    setFileToDelete(null);
  };

  const handleDeleteFileCancel = () => {
    setShowDeleteFileConfirm(false);
    setFileToDelete(null);
  };

  const handleToggleHomePage = useCallback(() => {
    if (!onSetHomePage || !selectedContextFile) return;
    const isHome = homePageFileId === selectedContextFile.id;
    onSetHomePage(isHome ? null : selectedContextFile.id);
    setShowFileContextMenu(false);
  }, [onSetHomePage, selectedContextFile, homePageFileId]);

  const { copyPaths } = useCopyPath();
  const handleCopyPaths = useCallback((paths: string[]) => {
    setShowContextMenu(false);
    setShowFileContextMenu(false);
    // CWD-relative paths (from Output/) so pasted/copied paths work in chat tools.
    void copyPaths(paths);
  }, [copyPaths]);

  const handleDownloadFile = useCallback(async () => {
    if (!selectedContextFile || !projectId || !notebookId) {
      setShowFileContextMenu(false);
      return;
    }
    try {
      const blob = await notebookFilesApi.getNotebookFileContent(projectId, notebookId, selectedContextFile.relativePath, selectedContextFile.fileHash);
      const url = window.URL.createObjectURL(blob);
      const anchor = document.createElement('a');
      anchor.href = url;
      anchor.download = selectedContextFile.fileName;
      anchor.style.display = 'none';
      document.body.appendChild(anchor);
      anchor.click();
      document.body.removeChild(anchor);
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (err) {
      console.error('Failed to download file:', err);
      showToast({ type: 'error', title: 'Failed to download file', message: 'Please try again.' });
    } finally {
      setShowFileContextMenu(false);
    }
  }, [selectedContextFile, projectId, notebookId]);

  const handleDownloadFiles = useCallback(async (files: NotebookFileDto[]) => {
    if (!projectId || !notebookId || files.length === 0) {
      setShowFileContextMenu(false);
      return;
    }
    
    let successCount = 0;
    let errorCount = 0;
    
    for (const file of files) {
      try {
        const blob = await notebookFilesApi.getNotebookFileContent(projectId, notebookId, file.relativePath, file.fileHash);
        const url = window.URL.createObjectURL(blob);
        const anchor = document.createElement('a');
        anchor.href = url;
        anchor.download = file.fileName;
        anchor.style.display = 'none';
        document.body.appendChild(anchor);
        anchor.click();
        document.body.removeChild(anchor);
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        successCount++;
        // Small delay between downloads to prevent browser issues
        await new Promise(resolve => setTimeout(resolve, 100));
      } catch (err) {
        console.error(`Failed to download file ${file.fileName}:`, err);
        errorCount++;
      }
    }
    
    if (errorCount > 0) {
      showToast({ 
        type: 'error', 
        title: 'Some downloads failed', 
        message: `Downloaded ${successCount} of ${files.length} files.` 
      });
    }
    
    setShowFileContextMenu(false);
  }, [projectId, notebookId, showToast]);

  const handleStartFileRename = useCallback(() => {
    if (selectedContextFile) {
      setEditingFileId(selectedContextFile.id);
      setEditingFileName(selectedContextFile.fileName);
      setShowFileContextMenu(false);
    }
  }, [selectedContextFile]);

  const handleSaveFileRename = useCallback(async (fileId: string) => {
    const file = folder.files.find(f => f.id === fileId);
    if (!file || !editingFileName.trim() || editingFileName === file.fileName) {
      setEditingFileId(null);
      setEditingFileName('');
      return;
    }
    const fileIsLinked = Boolean(
      file.isLinked ||
      context?.getMountForPath(file.relativePath) ||
      context?.getEnclosingMount(file.relativePath)
    );
    try {
      if (file.isShared && projectId) {
        // Shared child (R-B, §9.4): rename is a byte-move under the shared root
        // via the shared endpoint — never renameNotebookItem for shared paths.
        await sharedWorkingFoldersApi.renameEntry(projectId, file.relativePath, editingFileName.trim());
      } else if (fileIsLinked && projectId && notebookId) {
        await api.projects.notebooks.renameNotebookItem(projectId, notebookId, file.relativePath, editingFileName.trim());
      } else if (onRenameFile) {
        await onRenameFile(fileId, editingFileName.trim());
      } else {
        setEditingFileId(null);
        setEditingFileName('');
        return;
      }
      setEditingFileId(null);
      setEditingFileName('');
      try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
    } catch (error) {
      console.error('Failed to rename file:', error);
      showToast({ type: 'error', title: 'Failed to rename file', message: 'Please try again.' });
    }
  }, [folder.files, editingFileName, onRenameFile, context, projectId, notebookId]);

  const handleCancelFileRename = useCallback(() => {
    setEditingFileId(null);
    setEditingFileName('');
  }, []);

  const handleFileRenameKeyDown = useCallback((e: React.KeyboardEvent, fileId: string) => {
    // Stop propagation for all keys to prevent tree navigation while renaming
    e.stopPropagation();
    
    if (e.key === 'Enter') {
      e.preventDefault();
      handleSaveFileRename(fileId);
    } else if (e.key === 'Escape') {
      e.preventDefault();
      handleCancelFileRename();
    }
  }, [handleSaveFileRename, handleCancelFileRename]);

  const handleDragOver = useCallback((e: React.DragEvent) => {
    e.preventDefault();
    e.stopPropagation();
    setDragOverFolder(folder.relativePath || '');
  }, [folder.relativePath]);

  const handleDragLeave = useCallback((e: React.DragEvent) => {
    e.preventDefault();
    e.stopPropagation();
    if (!e.currentTarget.contains(e.relatedTarget as Node)) {
      setDragOverFolder(null);
    }
  }, []);

  const handleDrop = useCallback((e: React.DragEvent) => {
    e.preventDefault();
    e.stopPropagation();
    setDragOverFolder(null);

    // Shared working folder drags (R-B/R-D, plan §9.5 "Move / drag"): the drag
    // payload carries the source relative path and a shared flag. Shared moves
    // route to the path-keyed endpoints — within/out of the share via the
    // notebook move endpoint (MoveAsync handles row-less sources, R-D/AD8) —
    // never through moveNotebookFileById, which fails silently for shared
    // children (no NotebookFile row exists while inside a share, R3/R-E).
    // This branch runs BEFORE the host-mount guards below: a shared working
    // folder root is itself a linked mount, so the mount guards would otherwise
    // swallow every drop targeting a shared child (the BUG-1 silent no-op).
    const isSharedDrag = e.dataTransfer.getData('application/x-notebook-file-shared') === '1';
    const draggedPath = e.dataTransfer.getData('application/x-notebook-file-relative-path');
    const isRootFolder = !folder.relativePath || folder.relativePath === '' || level === 0;
    const destinationPath = isRootFolder ? undefined : folder.relativePath;

    if (isSharedDrag && draggedPath && projectId && notebookId && canEdit) {
      if (destinationPath && (destinationPath === draggedPath || destinationPath.startsWith(`${draggedPath}/`))) {
        // Cannot move a folder into itself.
        return;
      }
      void (async () => {
        try {
          await api.projects.notebooks.moveNotebookItem(projectId, notebookId, draggedPath, destinationPath);
          try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
        } catch (error) {
          console.error('Failed to move shared file:', error);
          showToast({
            type: 'error',
            title: 'Failed to move file',
            message: error instanceof Error ? error.message : 'Please try again.',
          });
        }
      })();
      return;
    }

    const linkedTarget = Boolean(
      context?.getMountForPath(folder.relativePath || '') ||
      context?.getEnclosingMount(folder.relativePath || '')
    );
    if (linkedTarget) {
      return;
    }

    const isLinkedDrag = e.dataTransfer.getData('application/x-notebook-file-linked') === '1';
    if (isLinkedDrag) {
      return;
    }

    const fileId = e.dataTransfer.getData('text/plain');
    const originFolderId = e.dataTransfer.getData('application/x-origin-folder');
    if (fileId && originFolderId !== folder.relativePath && canEdit) {
      const destinationFolderId = isRootFolder ? undefined : folder.relativePath;
      void (async () => {
        try {
          await onMoveFile?.(fileId, destinationFolderId);
          try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
        } catch (error) {
          console.error('Failed to move file:', error);
          showToast({ type: 'error', title: 'Failed to move file', message: 'Please try again.' });
        }
      })();
    }
  }, [folder.relativePath, canEdit, onMoveFile, level, context, projectId, notebookId, showToast]);

  const handleFileDragStart = useCallback((e: React.DragEvent, file: NotebookFileDto) => {
    if (!e.dataTransfer) return;
    const isLinked = Boolean(
      file.isLinked ||
      context?.getMountForPath(file.relativePath) ||
      context?.getEnclosingMount(file.relativePath)
    );
    // Shared membership (R-B): DTO flag first (E1), leaf-name fallback second.
    // Shared children move through the path-keyed endpoint, not the by-ID one.
    const isShared = Boolean(file.isShared) || context?.getEnclosingSharedFolder(file.relativePath) != null;
    e.dataTransfer.setData('text/plain', file.id);
    e.dataTransfer.setData('application/x-origin-folder', folder.relativePath || '');
    e.dataTransfer.effectAllowed = 'move';
    e.dataTransfer.setData('application/x-notebook-file-id', file.id);
    e.dataTransfer.setData('application/x-notebook-file-name', file.fileName);
    e.dataTransfer.setData('application/x-notebook-file-relative-path', file.relativePath);
    e.dataTransfer.setData('application/x-notebook-file-linked', isLinked ? '1' : '0');
    e.dataTransfer.setData('application/x-notebook-file-shared', isShared ? '1' : '0');
    (e.currentTarget as HTMLElement).style.opacity = '0.5';
  }, [folder.relativePath, context]);

  const handleFileDragEnd = useCallback((e: React.DragEvent) => {
    (e.currentTarget as HTMLElement).style.opacity = '1';
  }, []);

  const isRootFolder = !folder.relativePath || folder.relativePath === '' || level === 0;

  const handleFolderDragStart = useCallback((e: React.DragEvent) => {
    if (!e.dataTransfer || isRootFolder || isEditing) { e.preventDefault(); return; }
    e.stopPropagation();
    e.dataTransfer.setData('application/x-notebook-folder-relative-path', folder.relativePath || '');
    e.dataTransfer.setData('application/x-notebook-folder-name', folder.name);
    e.dataTransfer.setData('text/plain', folder.relativePath || '');
    e.dataTransfer.effectAllowed = 'copy';
    (e.currentTarget as HTMLElement).style.opacity = '0.5';
  }, [folder.relativePath, folder.name, isRootFolder]);

  const handleFolderDragEnd = useCallback((e: React.DragEvent) => {
    (e.currentTarget as HTMLElement).style.opacity = '1';
  }, []);
  const isLinkedFile = useCallback((file?: NotebookFileDto | null) => Boolean(
    file && (
      file.isLinked ||
      context?.getMountForPath(file.relativePath) ||
      context?.getEnclosingMount(file.relativePath)
    )),
    [context]);
  const selectedFileIsLinked = isLinkedFile(selectedContextFile);
  // Shared children are mutable (R-B) but never publishable/indexable (R3: no
  // NotebookFile row exists; virtual ids 404 on publish and home-page paths).
  const selectedFileIsShared = Boolean(selectedContextFile?.isShared);

  const collectNotebookFilesRecursively = useCallback((node: NotebookFolderTreeDto): NotebookFileDto[] => {
    let files = [...node.files];
    for (const sub of node.subFolders) {
      files = files.concat(collectNotebookFilesRecursively(sub));
    }
    return files;
  }, []);

  const handleDownloadSelectedFolders = useCallback(async () => {
    if (!context) {
      setShowContextMenu(false);
      return;
    }
    const selectedItems = context.multiSelect.getSelectedItems();
    setShowContextMenu(false);

    const filesToDownload: NotebookFileDto[] = [];
    for (const item of selectedItems) {
      if (item.type === 'folder') {
        filesToDownload.push(...collectNotebookFilesRecursively(item.data as NotebookFolderTreeDto));
      } else {
        filesToDownload.push(item.data as NotebookFileDto);
      }
    }

    if (filesToDownload.length === 0) {
      showToast({ type: 'info', title: 'Nothing to download', message: 'The selected folder(s) contain no files.' });
      return;
    }

    await handleDownloadFiles(filesToDownload);
  }, [context, collectNotebookFilesRecursively, handleDownloadFiles, showToast]);

  const handleDeleteSelectedTreeItems = useCallback(async () => {
    if (!context) return;
    const selectedItems = context.multiSelect.getSelectedItems();
    // C1/R-C: shared working folder ROOTS are never deleted from a notebook —
    // removal is project-level ("Remove shared folder").
    const sharedRootSet = new Set(
      (context.sharedFolders ?? []).map((folder) => folder.name),
    );
    const fileIds = selectedItems
      .filter(item => item.type === 'file' && !isLinkedFile(item.data as NotebookFileDto))
      .map(item => item.id);
    // Shared children (R-B): delete by path through the shared endpoint.
    const sharedChildPaths = selectedItems
      .filter(item => {
        const data = item.data as NotebookFileDto;
        return !sharedRootSet.has(data.relativePath) &&
          (data.isShared === true || context.getEnclosingSharedFolder(data.relativePath) != null);
      })
      .map(item => (item.data as NotebookFileDto).relativePath);
    const folderPaths = selectedItems
      .filter(item => item.type === 'folder')
      .map(item => item.id)
      .filter(path => !(context.getMountForPath(path) || context.getEnclosingMount(path)) && !sharedRootSet.has(path));

    if (sharedChildPaths.length > 0 && projectId) {
      let failedCount = 0;
      let lastError: unknown;
      for (const path of sharedChildPaths) {
        try {
          await sharedWorkingFoldersApi.deleteEntry(projectId, path);
        } catch (error) {
          console.error('Failed to delete shared entry:', error);
          failedCount++;
          lastError = error;
        }
      }
      // One summary toast for the whole bulk delete, not one per failed entry.
      // (This component calls its hooks after an early return, so it must not add a hook; use showToast directly.)
      if (failedCount > 0) {
        showToast({
          type: 'error',
          title: `Couldn't delete ${failedCount} of ${sharedChildPaths.length} shared ${sharedChildPaths.length === 1 ? 'entry' : 'entries'}`,
          message: errorMessage(lastError),
        });
      }
    }

    if (onDeleteFile) {
      for (const id of fileIds) {
        await onDeleteFile(id);
      }
    }

    if (folderPaths.length > 0 && onDeleteFolder) {
      for (const path of folderPaths) {
        await onDeleteFolder(path);
        // Server never persists a truly-empty folder, so a delete of one that
        // never got a file is a harmless no-op there. Clear the local placeholder
        // too, or it reappears in the tree on the next merge.
        context.removeLocalEmptyFolder(path);
      }
    }

    try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
    context.multiSelect.clearSelection();
    setShowContextMenu(false);
    setShowFileContextMenu(false);
  }, [context, isLinkedFile, onDeleteFile, onDeleteFolder, projectId, showToast]);

  const renderHostMountMenuItems = () => {
    if (!context?.isAdmin) {
      return null;
    }

    if (isRootFolder) {
      return (
        <>
          <div className="my-1 border-t border-gray-200" />
          <button
            className="block w-full px-4 py-2 text-left text-sm hover:bg-gray-100"
            onClick={() => {
              setShowContextMenu(false);
              context.onOpenMapHostFolderDialog();
            }}
            data-testid="host-mount-menu-map"
          >
            Map host folder here
          </button>
          <button
            className="block w-full px-4 py-2 text-left text-sm hover:bg-gray-100"
            onClick={() => {
              setShowContextMenu(false);
              void context.onCheckMappedFolders();
            }}
            data-testid="host-mount-menu-check"
          >
            Check mapped folders
          </button>
        </>
      );
    }

    if (isMountRoot && mountEntry) {
      return (
        <>
          <div className="my-1 border-t border-gray-200" />
          <button
            className="block w-full px-4 py-2 text-left text-sm text-red-600 hover:bg-gray-100"
            onClick={() => {
              setShowContextMenu(false);
              context.onRemoveMappedFolder(mountEntry.mountId);
            }}
            data-testid="host-mount-menu-remove"
          >
            Remove mapped folder
          </button>
          <button
            className="block w-full px-4 py-2 text-left text-sm hover:bg-gray-100"
            onClick={() => {
              setShowContextMenu(false);
              void context.onShowApplyCommand(mountEntry.mountId);
            }}
            data-testid="host-mount-menu-apply-command"
          >
            Show apply command
          </button>
          <button
            className="block w-full px-4 py-2 text-left text-sm hover:bg-gray-100"
            onClick={() => {
              setShowContextMenu(false);
              void context.onShowRemoveCommand(mountEntry.mountId);
            }}
            data-testid="host-mount-menu-remove-command"
          >
            Show remove command
          </button>
        </>
      );
    }

    return null;
  };

  return (
    <>
      <div className="folder-tree-item">
        <div
          className={`group flex items-center py-0.5 px-2 text-sm cursor-pointer ${
            (context?.multiSelect.isSelected(folder.relativePath || '') ||
              (selectedItem?.type === 'notebookFiles' && selectedItem.id === (folder.relativePath || '')))
              ? 'bg-blue-100'
              : 'hover:bg-gray-100'
          } ${
            selectedItem?.type === 'notebookFiles' && selectedItem.id === (folder.relativePath || '')
              ? 'text-blue-600'
              : ''
          }  ${
            dragOverFolder === (folder.relativePath || '') ? 'ring-2 ring-blue-400 bg-blue-50' : ''
          }`}
          style={{ paddingLeft: `${paddingLeft}px` }}
          onClick={(e) => {
             if (isEditing) return;
             // Single click on folder row toggles expansion (common file explorer UX).
             // A shift/ctrl/cmd-click is a selection modifier, not a navigation action —
             // it should only extend/toggle the selection, matching how file rows behave,
             // not also flip this folder's expansion state.
             if (!e.shiftKey && !e.ctrlKey && !e.metaKey) {
                 toggleExpand();
             }
             if (folder.relativePath && context) {
                 context.multiSelect.handleClick(folder.relativePath, e);
                 context.setFocusedId(folder.relativePath);
             }
          }}
          data-selected={context?.multiSelect.isSelected(folder.relativePath || '') ? 'true' : 'false'}
          aria-selected={context?.multiSelect.isSelected(folder.relativePath || '') ? true : undefined}
          onDoubleClick={(e) => {
              if (!isEditing) {
                  handleToggleExpand(e);
              }
          }}
          onContextMenu={handleContextMenu}
          draggable={!isRootFolder && canEdit && !isEditing}
          onDragStart={handleFolderDragStart}
          onDragEnd={handleFolderDragEnd}
          onDragOver={handleDragOver}
          onDragLeave={handleDragLeave}
          onDrop={handleDrop}
          data-tour-id={isRootFolder ? 'notebook.folder.root' : undefined}
        >
          {hasChildren && (
            <button
              type="button"
              onClick={handleToggleExpand}
              className="mr-1 text-gray-500 hover:text-gray-700"
              aria-label={`${isExpanded ? 'Collapse' : 'Expand'} ${level === 0 ? notebookName || folder.name : folder.name}`}
            >
              {isExpanded ? (
                <svg className="w-3 h-3" fill="currentColor" viewBox="0 0 20 20"><path fillRule="evenodd" d="M5.293 7.293a1 1 0 011.414 0L10 10.586l3.293-3.293a1 1 0 111.414 1.414l-4 4a1 1 0 01-1.414 0l-4-4a1 1 0 010-1.414z" clipRule="evenodd" /></svg>
              ) : (
                <svg className="w-3 h-3" fill="currentColor" viewBox="0 0 20 20"><path fillRule="evenodd" d="M7.293 14.707a1 1 0 010-1.414L10.586 10 7.293 6.707a1 1 0 011.414-1.414l4 4a1 1 0 010 1.414l-4 4a1 1 0 01-1.414 0z" clipRule="evenodd" /></svg>
              )}
            </button>
          )}
          {!hasChildren && <div className="w-3 mr-1" />}
          <svg className="w-4 h-4 mr-2 text-yellow-500" fill="currentColor" viewBox="0 0 20 20"><path d="M2 6a2 2 0 012-2h5l2 2h5a2 2 0 012 2v6a2 2 0 01-2 2H4a2 2 0 01-2-2V6z" /></svg>
          {isEditing ? (
            <input type="text" value={editName} onChange={(e) => setEditName(e.target.value)} onBlur={handleSaveRename} onKeyDown={handleKeyDown} className="flex-1 px-1 py-0 text-sm border border-blue-300 rounded focus:outline-none focus:ring-1 focus:ring-blue-500" autoFocus />
          ) : (
            <span className="flex-1 truncate" title={level === 0 ? notebookName || folder.name : folder.name}>
              {level === 0 ? notebookName || folder.name : folder.name}
            </span>
          )}
          {mountEntry && <HostMountStateBadge state={mountEntry.displayState} className="ml-2 flex-shrink-0" />}
          {isSharedRootNode && sharedRootEntry && (
            <span
              className={`ml-2 inline-flex flex-shrink-0 items-center rounded border px-1.5 py-0.5 text-[10px] font-medium leading-none ${SHARED_DISPLAY_STATE_CLASSES[sharedRootEntry.displayState]}`}
              data-testid={`shared-badge-${sharedRootEntry.folderId}`}
              title={sharedRootEntry.errorMessage ?? undefined}
            >
              {SHARED_DISPLAY_STATE_LABELS[sharedRootEntry.displayState]}
            </span>
          )}
          {canEdit && (
            <div className="opacity-0 group-hover:opacity-100 transition-opacity flex space-x-1">
              {onCreateFolder && <button onClick={(e) => { e.stopPropagation(); openCreateSubfolderInput(); }} className="p-1 text-gray-400 hover:text-blue-600" title="Create subfolder"><svg className="w-3 h-3" fill="none" stroke="currentColor" viewBox="0 0 24 24"><line x1="12" y1="5" x2="12" y2="19"></line><line x1="5" y1="12" x2="19" y2="12"></line></svg></button>}
              {onUploadToFolder && <button onClick={(e) => { e.stopPropagation(); onUploadToFolder(folder.relativePath); }} className="p-1 text-gray-400 hover:text-green-600" title="Upload to this folder"><svg className="w-3 h-3" fill="none" stroke="currentColor" viewBox="0 0 24 24"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"></path><polyline points="17 8 12 3 7 8"></polyline><line x1="12" y1="3" x2="12" y2="15"></line></svg></button>}
            </div>
          )}
        </div>

        {isExpanded && (hasChildren || isCreatingSubfolder) && (
          <div className="folder-children">
            {isCreatingSubfolder && (
              <div className="flex items-center py-0.5 px-2 text-sm" style={{ paddingLeft: `${(level + 1) * 20 + 8}px` }}>
                <div className="w-3 mr-1" />{/* Spacer to align with expand button */}
                <svg className="w-4 h-4 mr-2 text-yellow-500" fill="currentColor" viewBox="0 0 20 20"><path d="M2 6a2 2 0 012-2h5l2 2h5a2 2 0 012 2v6a2 2 0 01-2 2H4a2 2 0 01-2-2V6z" /></svg>
                <input type="text" value={newSubfolderName} onChange={(e) => setNewSubfolderName(e.target.value)} onBlur={handleCreateSubfolder} onKeyDown={(e) => { e.stopPropagation(); if (e.key === 'Enter') handleCreateSubfolder(); else if (e.key === 'Escape') { setIsCreatingSubfolder(false); setNewSubfolderName(''); } }} placeholder="Folder name..." className="flex-1 px-1 py-0 text-sm border border-blue-300 rounded focus:outline-none focus:ring-1 focus:ring-blue-500" autoFocus />
              </div>
            )}
            {[...displaySubFolders].sort((a, b) => a.name.localeCompare(b.name)).map(subFolder => (
              <NotebookFolderNode
                key={subFolder.relativePath || subFolder.name}
                folder={subFolder}
                level={level + 1}
                notebookName={notebookName}
                selectedItem={selectedItem}
                onItemSelect={onItemSelect}
                onCreateFolder={onCreateFolder}
                onRenameFolder={onRenameFolder}
                onDeleteFolder={onDeleteFolder}
                onMoveFile={onMoveFile}
                onDeleteFile={onDeleteFile}
                onRenameFile={onRenameFile}
                onUploadToFolder={onUploadToFolder}
                onPublishToProject={onPublishToProject}
                onPreviewFile={onPreviewFile}
                canEdit={canEdit}
                registerOpenMenu={registerOpenMenu}
                searchTerm={searchTerm}
                homePageFileId={homePageFileId}
                onSetHomePage={onSetHomePage}
              />
            ))}
            {[...displayFiles].sort((a, b) => a.fileName.localeCompare(b.fileName)).map(file => (
              <NotebookFileItem
                key={file.relativePath || file.id}
                file={file}
                paddingLeft={paddingLeft}
                canEdit={canEdit}
                editingFileId={editingFileId}
                editingFileName={editingFileName}
                isIndexing={false}
                onFileClick={handleFileClick}
                onFileContextMenu={handleFileContextMenu}
                onFileDragStart={handleFileDragStart}
                onFileDragEnd={handleFileDragEnd}
                onFileRenameKeyDown={handleFileRenameKeyDown}
                onSaveFileRename={handleSaveFileRename}
                onEditingFileNameChange={setEditingFileName}
              />
            ))}
          </div>
        )}
      </div>

      {showContextMenu && createPortal(
        <div ref={menuRef} className="fixed bg-white shadow-lg rounded-lg py-1 z-[9999]" style={{ top: contextMenuPosition.y, left: contextMenuPosition.x }} onClick={(e) => e.stopPropagation()} onFocus={(e) => e.stopPropagation()} data-tour-id="notebook.folder.context-menu">
          {context?.multiSelect.selectedCount && context.multiSelect.selectedCount > 1 ? (
            (() => {
              const selectedItems = context.multiSelect.getSelectedItems();
              const selectedCount = context.multiSelect.selectedCount;
              const deletableFileIds = selectedItems
                .filter(item => item.type === 'file' && !isLinkedFile(item.data as NotebookFileDto))
                .map(item => item.id);
              const deletableFolderPaths = selectedItems
                .filter(item => item.type === 'folder')
                .map(item => item.id)
                .filter(path => !(context.getMountForPath(path) || context.getEnclosingMount(path)));
              const deletableCount = deletableFileIds.length + deletableFolderPaths.length;
              return (
                <>
                  <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={handleDownloadSelectedFolders}>
                    Download {selectedCount} Item{selectedCount > 1 ? 's' : ''}
                  </button>
                  <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => {
                    handleCopyPaths(selectedItems.map(i => i.data.relativePath));
                  }}>
                    Copy {selectedCount} Path{selectedCount > 1 ? 's' : ''}
                  </button>
                  {canEdit && onDeleteFile && deletableCount > 0 && (
                    <button className="block w-full text-left px-4 py-2 text-sm text-red-600 hover:bg-gray-100" onClick={handleDeleteSelectedTreeItems}>
                      Delete {deletableCount} Item{deletableCount > 1 ? 's' : ''}
                    </button>
                  )}
                </>
              );
            })()
          ) : isSharedRootNode ? (
            <>
              {/* Shared working folder ROOT (R-C): protected from rename/move/delete
                  in a notebook — lifecycle is project-level (project sidebar).
                  Child-creating operations stay available (plan §9.5): they work
                  via the shared endpoints, so per the standing ruling they are
                  not hidden. Copy path stays available (it works). */}
              {canEdit && folder.relativePath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-root-menu-new-markdown" onClick={handleNewMarkdownFile}>New Markdown File</button>}
              {canEdit && folder.relativePath && officeDocsAvailable && BLANK_OFFICE_DOCUMENTS.map(definition => (
                <button key={definition.kind} className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid={`shared-root-menu-office-${definition.kind}`} onClick={() => { void handleNewOfficeDocument(definition); }}>{definition.menuLabel}</button>
              ))}
              {canEdit && folder.relativePath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-root-menu-create-subfolder" onClick={openCreateSubfolderInput}>Create Subfolder</button>}
              {canEdit && folder.relativePath && <SharedUploadMenuItem projectId={projectId} targetPath={folder.relativePath} onUploaded={() => context?.refreshNotebookFiles()} />}
              {!isRootFolder && folder.relativePath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-root-copy-path" onClick={() => handleCopyPaths([folder.relativePath])}>Copy path</button>}
            </>
          ) : (
            <>
              {onRenameFolder && !isMountRoot && !isSharedRootNode && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={handleStartRename}>Rename</button>}
              {canEdit && !isLinkedFolder && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={handleNewMarkdownFile}>New Markdown File</button>}
              {canEdit && !isLinkedFolder && officeDocsAvailable && BLANK_OFFICE_DOCUMENTS.map(definition => (
                <button key={definition.kind} className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => { void handleNewOfficeDocument(definition); }}>{definition.menuLabel}</button>
              ))}
              {(onCreateFolder || insideShared) && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={openCreateSubfolderInput}>Create Subfolder</button>}
              {insideShared ? (
                <SharedUploadMenuItem projectId={projectId} targetPath={folder.relativePath || ''} onUploaded={() => context?.refreshNotebookFiles()} />
              ) : (
                onUploadToFolder && !isLinkedFolder && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => { setShowContextMenu(false); onUploadToFolder(folder.relativePath); }}>Upload Files</button>
              )}
              {!isRootFolder && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => handleCopyPaths([folder.relativePath])}>Copy path</button>}
              {canEdit && !isLinkedFolder && context?.fileClipboard && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="notebook-folder-menu-paste" onClick={() => { if (context?.onClipboardPasteInto) { void context.onClipboardPasteInto(folder.relativePath || undefined); } setShowContextMenu(false); }}>Paste into this folder</button>}
              {onDeleteFolder && !isMountRoot && !isLinkedFolder && !isSharedRootNode && <button className={`block w-full text-left px-4 py-2 text-sm ${hasChildren ? 'text-gray-400 cursor-not-allowed' : 'text-red-600 hover:bg-gray-100'}`} onClick={hasChildren ? undefined : handleDeleteFolder} disabled={hasChildren} title={hasChildren ? 'Cannot delete folder with contents' : 'Delete folder'}>Delete</button>}
              {renderHostMountMenuItems()}
            </>
          )}
        </div>,
        document.body
      )}

      {showFileContextMenu && createPortal(
        <div ref={menuRef} className="fixed bg-white border border-gray-300 rounded-md shadow-lg py-1 z-[9999] min-w-[160px]" style={{ top: contextMenuPosition.y, left: contextMenuPosition.x }} onClick={(e) => e.stopPropagation()} onFocus={(e) => e.stopPropagation()} data-tour-id="notebook.file.context-menu">
          {context?.multiSelect.selectedCount && context.multiSelect.selectedCount > 1 ? (
              (() => {
                  const selectedItems = context.multiSelect.getSelectedItems();
                  const selectedFiles = selectedItems.filter(item => item.type === 'file');
                  const selectedEditableFiles = selectedFiles.filter(item => !isLinkedFile(item.data as NotebookFileDto));
                  const fileCount = selectedFiles.length;
                  const editableFileCount = selectedEditableFiles.length;
                  const editableFolderPaths = selectedItems
                    .filter(item => item.type === 'folder')
                    .map(item => item.id)
                    .filter(path => !(context.getMountForPath(path) || context.getEnclosingMount(path)));
                  const deletableItemCount = editableFileCount + editableFolderPaths.length;
                  return (
                  <>
                      {canEdit && onPublishToProject && editableFileCount > 0 && (
                          <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => {
                              const filesToPublish = selectedEditableFiles.map(item => item.data as NotebookFileDto);
                              onPublishToProject(filesToPublish);
                              setShowFileContextMenu(false);
                          }}>
                              Publish {editableFileCount} File{editableFileCount > 1 ? 's' : ''} to Project
                          </button>
                      )}
                      {fileCount > 0 && (
                          <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => {
                              const filesToDownload = selectedFiles.map(item => item.data as NotebookFileDto);
                              handleDownloadFiles(filesToDownload);
                          }}>
                              Download {fileCount} File{fileCount > 1 ? 's' : ''}
                          </button>
                      )}
                      <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => {
                          handleCopyPaths(selectedItems.map(item => item.data.relativePath));
                      }}>
                          Copy {selectedItems.length} Path{selectedItems.length > 1 ? 's' : ''}
                      </button>
                      {canEdit && (
                          <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="notebook-multi-file-menu-cut" onClick={() => {
                              if (context?.onClipboardCutCopy) {
                                  const files = selectedItems
                                      .filter(item => item.type === 'file')
                                      .map(item => ({ relativePath: (item.data as NotebookFileDto).relativePath }));
                                  context.onClipboardCutCopy(files, 'cut');
                              }
                              setShowFileContextMenu(false);
                          }}>
                              Cut {selectedItems.length} File{selectedItems.length > 1 ? 's' : ''}
                          </button>
                      )}
                      {canEdit && (
                          <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="notebook-multi-file-menu-copy" onClick={() => {
                              if (context?.onClipboardCutCopy) {
                                  const files = selectedItems
                                      .filter(item => item.type === 'file')
                                      .map(item => ({ relativePath: (item.data as NotebookFileDto).relativePath }));
                                  context.onClipboardCutCopy(files, 'copy');
                              }
                              setShowFileContextMenu(false);
                          }}>
                              Copy {selectedItems.length} File{selectedItems.length > 1 ? 's' : ''}
                          </button>
                      )}
                      {canEdit && context?.fileClipboard && (
                          <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="notebook-multi-file-menu-paste" onClick={() => {
                              if (context?.onClipboardPasteInto) {
                                  void context.onClipboardPasteInto(folder.relativePath || undefined);
                              }
                              setShowFileContextMenu(false);
                          }}>
                              Paste into this folder
                          </button>
                      )}
                      {canEdit && onDeleteFile && deletableItemCount > 0 && (
                      <button className="block w-full text-left px-4 py-1.5 text-sm text-red-600 hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleDeleteSelectedTreeItems}>
                          Delete {deletableItemCount} Item{deletableItemCount > 1 ? 's' : ''}
                      </button>
                  )}
              </>
                  );
              })()
          ) : (
              <>
                  {canEdit && isMarkdownFile(selectedContextFile) && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={openMarkdownEditor}>Edit</button>}
                  {onPreviewFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => { if (selectedContextFile) onPreviewFile(selectedContextFile); setShowFileContextMenu(false); }}>Preview</button>}
                  {canEdit && !selectedFileIsLinked && !selectedFileIsShared && onPublishToProject && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => { if (selectedContextFile) onPublishToProject([selectedContextFile]); setShowFileContextMenu(false); }}>Publish to Project</button>}
                  <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleDownloadFile}>Download</button>
                  {selectedContextFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => handleCopyPaths([selectedContextFile.relativePath])}>Copy path</button>}
                  {canEdit && selectedContextFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="notebook-file-menu-cut" onClick={() => { if (context?.onClipboardCutCopy) { context.onClipboardCutCopy([{ relativePath: selectedContextFile.relativePath }], 'cut'); } setShowFileContextMenu(false); }}>Cut</button>}
                  {canEdit && selectedContextFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="notebook-file-menu-copy" onClick={() => { if (context?.onClipboardCutCopy) { context.onClipboardCutCopy([{ relativePath: selectedContextFile.relativePath }], 'copy'); } setShowFileContextMenu(false); }}>Copy</button>}
                  {canEdit && context?.fileClipboard && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="notebook-file-menu-paste" onClick={() => { if (context?.onClipboardPasteInto) { void context.onClipboardPasteInto(folder.relativePath || undefined); } setShowFileContextMenu(false); }}>Paste into this folder</button>}
                  {canEdit && (onRenameFile || selectedFileIsLinked) && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleStartFileRename}>Rename</button>}
                  {canEdit && !selectedFileIsLinked && !selectedFileIsShared && onSetHomePage && selectedContextFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleToggleHomePage}>{homePageFileId === selectedContextFile.id ? 'Clear as Home Page' : 'Set as Notebook Home Page'}</button>}
                  {canEdit && (!selectedFileIsLinked || selectedFileIsShared) && <button className="block w-full text-left px-4 py-1.5 text-sm text-red-600 hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleDeleteFile} data-testid="shared-file-delete">
                    {selectedFileIsShared
                      ? 'Delete'
                      : (isInsideMount || (selectedContextFile && context?.getEnclosingMount(selectedContextFile.relativePath))
                        ? 'Delete on host'
                        : 'Delete')}
                  </button>}
              </>
          )}
        </div>,
        document.body
      )}

      {isMdEditorOpen && createPortal(
        <FullScreenEditor content={mdEditorContent} onSave={saveMarkdownEditor} onCancel={closeMarkdownEditor} mode='edit' title={selectedContextFile ? `Edit File: ${selectedContextFile.fileName}` : creatingMdFileName ? `Create File: ${creatingMdFileName}` : 'Edit File'} placeholder={selectedContextFile?.fileName || creatingMdFileName || 'Markdown'} submitLabel='Save' isLoading={mdEditorLoading} error={mdEditorError} projectId={projectId} notebookId={notebookId} basePath={selectedContextFile && selectedContextFile.relativePath.includes('/') ? selectedContextFile.relativePath.substring(0, selectedContextFile.relativePath.lastIndexOf('/')) : undefined} />,
        document.body
      )}

      <ConfirmationDialog isOpen={showDeleteFolderConfirm} onClose={handleDeleteFolderCancel} onConfirm={handleDeleteFolderConfirm} title="Confirm Delete Folder" message={`Are you sure you want to delete the folder "${folder.name}" and all its contents? This action cannot be undone.`} confirmText="Delete" cancelText="Cancel" />
      <ConfirmationDialog
        isOpen={showDeleteFileConfirm}
        onClose={handleDeleteFileCancel}
        onConfirm={handleDeleteFileConfirm}
        title={fileToDelete && context?.getEnclosingMount(fileToDelete.relativePath) ? 'Delete file on host' : 'Confirm Delete File'}
        message={
          fileToDelete && context?.getEnclosingMount(fileToDelete.relativePath)
            ? `Delete "${fileToDelete.fileName}" on the host machine? This is a real operation against the mapped host folder and cannot be undone.`
            : `Are you sure you want to delete "${selectedContextFile?.fileName}"? This action cannot be undone.`
        }
        confirmText="Delete"
        cancelText="Cancel"
      />
    </>
  );
};

const areNodesEqual = (prev: NotebookFolderNodeProps, next: NotebookFolderNodeProps) => {
  // Context-based memoization might require stricter checks, but since context changes trigger re-render of consumers,
  // we can rely on React to handle it. However, if parent props change, we re-render.
  // The props list is long.
  return (
    prev.folder === next.folder &&
    prev.level === next.level &&
    prev.notebookName === next.notebookName &&
    prev.selectedItem?.type === next.selectedItem?.type &&
    prev.selectedItem?.id === next.selectedItem?.id &&
    prev.canEdit === next.canEdit &&
    prev.searchTerm === next.searchTerm &&
    prev.homePageFileId === next.homePageFileId
    // Function props usually stable or we accept re-render.
  );
};

const NotebookFolderNode = React.memo(NotebookFolderNodeComponent, areNodesEqual);

const NotebookFolderTreeComponent: React.FC<NotebookFolderTreeProps> = ({
  tree,
  notebookName,
  selectedItem,
  onItemSelect,
  onCreateFolder,
  onRenameFolder,
  onDeleteFolder,
  onMoveFile,
  onDeleteFile,
  onRenameFile,
  onUploadToFolder,
  onPublishToProject,
  onPreviewFile,
  canEdit,
  searchTerm,
  homePageFileId,
  onSetHomePage,
  activeSection,
  onSectionActivate,
  isAdmin: isAdmin = false,
  onRefreshFiles,
}) => {
  const { projectId, notebookId } = useParams<{ projectId: string; notebookId: string }>();
  const { showToast } = useToast();
  const { mounts: hostMounts, refresh: refreshHostMounts } = useNotebookHostMounts(projectId, notebookId, isAdmin);
  // Shared working folders (plan §9.2): NOT admin-gated — every authenticated user
  // sees shared roots and can mutate children (server guards enforce RBAC).
  const {
    folders: sharedFolders,
    getSharedFolderForPath,
    getEnclosingSharedFolder: hookGetEnclosingSharedFolder,
  } = useNotebookSharedFolders(projectId);
  const getSharedRootForPath = useCallback(
    (path: string) => getSharedFolderForPath(path),
    [getSharedFolderForPath],
  );
  const getEnclosingSharedFolderFn = useCallback(
    (path: string) => hookGetEnclosingSharedFolder(path),
    [hookGetEnclosingSharedFolder],
  );
  const isSharedRootPath = useCallback(
    (path: string) => getSharedFolderForPath(path) != null,
    [getSharedFolderForPath],
  );
  const isInsideSharedFolderPath = useCallback(
    (path: string) => {
      const enclosing = hookGetEnclosingSharedFolder(path);
      return enclosing != null && getSharedFolderForPath(path) == null;
    },
    [hookGetEnclosingSharedFolder, getSharedFolderForPath],
  );
  const requestNotebookFilesRefresh = useCallback(() => {
    if (onRefreshFiles) {
      onRefreshFiles();
      return;
    }

    try {
      window.dispatchEvent(new Event('refresh-notebook-files'));
    } catch {
      // Best-effort refresh signal for tests and non-browser environments.
    }
  }, [onRefreshFiles]);
  const [showMapHostFolderDialog, setShowMapHostFolderDialog] = useState(false);
  const [commandDialog, setCommandDialog] = useState<{
    title: string;
    description: string;
    command: string;
  } | null>(null);
  const [showRemoveMountConfirm, setShowRemoveMountConfirm] = useState(false);
  const [mountIdPendingRemoval, setMountIdPendingRemoval] = useState<string | null>(null);
  const [isMountActionLoading, setIsMountActionLoading] = useState(false);

  const getMountForPath = useCallback(
    (path: string) => hostMounts.find((mount) => mount.relativePath === path),
    [hostMounts],
  );

  const getEnclosingMount = useCallback(
    (path: string) => hostMounts.find(
      (mount) => path !== mount.relativePath && isPathInsideHostMount(path, mount.relativePath),
    ),
    [hostMounts],
  );

  const handleCreateHostMount = useCallback(async (values: {
    hostPath: string;
    scope: 'Notebook' | 'Project';
    leafName: string;
  }) => {
    if (!projectId || !notebookId) {
      throw new Error('Notebook context is required.');
    }

    const response = await hostFolderMountsApi.create(projectId, {
      hostPath: values.hostPath,
      scope: values.scope,
      notebookId: values.scope === 'Notebook' ? notebookId : undefined,
      leafName: values.leafName || undefined,
    });

    await refreshHostMounts();
    try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}

    setCommandDialog({
      title: 'Apply host mount command',
      description: 'Run this command on the host, then use Check mapped folders to reconcile.',
      command: response.command,
    });
  }, [projectId, notebookId, refreshHostMounts]);

  const handleCheckMappedFolders = useCallback(async () => {
    if (!projectId || !notebookId || hostMounts.length === 0) {
      showToast({ type: 'info', title: 'No mapped folders', message: 'There are no host folder mappings to check.' });
      return;
    }

    setIsMountActionLoading(true);
    try {
      await Promise.all(hostMounts.map((mount) => hostFolderMountsApi.reconcile(projectId, mount.mountId)));
      await refreshHostMounts();
      try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
      showToast({ type: 'success', title: 'Mapped folders checked', message: 'Host folder mappings were reconciled.' });
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Failed to check mapped folders';
      showToast({ type: 'error', title: 'Check failed', message });
    } finally {
      setIsMountActionLoading(false);
    }
  }, [projectId, notebookId, hostMounts, refreshHostMounts, showToast]);

  const handleShowApplyCommand = useCallback(async (mountId: string) => {
    if (!projectId) {
      return;
    }
    setIsMountActionLoading(true);
    try {
      const response = await hostFolderMountsApi.getApplyCommand(projectId, mountId);
      setCommandDialog({
        title: 'Apply host mount command',
        description: 'Run this command on the host to mount the source into containers.',
        command: response.command,
      });
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Failed to load apply command';
      showToast({ type: 'error', title: 'Apply command unavailable', message });
    } finally {
      setIsMountActionLoading(false);
    }
  }, [projectId, showToast]);

  const handleShowRemoveCommand = useCallback(async (mountId: string) => {
    if (!projectId) {
      return;
    }
    setIsMountActionLoading(true);
    try {
      const response = await hostFolderMountsApi.getRemoveCommand(projectId, mountId);
      setCommandDialog({
        title: 'Remove host mount command',
        description: 'Run this command on the host after symlinks are removed.',
        command: response.command,
      });
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Failed to load remove command';
      showToast({ type: 'error', title: 'Remove command unavailable', message });
    } finally {
      setIsMountActionLoading(false);
    }
  }, [projectId, showToast]);

  const handleRemoveMappedFolder = useCallback((mountId: string) => {
    setMountIdPendingRemoval(mountId);
    setShowRemoveMountConfirm(true);
  }, []);

  const confirmRemoveMappedFolder = useCallback(async () => {
    if (!projectId || !mountIdPendingRemoval) {
      return;
    }

    setIsMountActionLoading(true);
    try {
      const response = await hostFolderMountsApi.getRemoveCommand(projectId, mountIdPendingRemoval);
      await refreshHostMounts();
      try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
      setShowRemoveMountConfirm(false);
      setMountIdPendingRemoval(null);
      setCommandDialog({
        title: 'Remove host mount command',
        description: 'Symlinks were removed. Run this command on the host to update compose and restart services.',
        command: response.command,
      });
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Failed to remove mapped folder';
      showToast({ type: 'error', title: 'Remove failed', message });
    } finally {
      setIsMountActionLoading(false);
    }
  }, [projectId, mountIdPendingRemoval, refreshHostMounts, showToast]);
  // Start with only the notebook root expanded and let users opt into deeper expansion.
  const [expandedIds, setExpandedIds] = useState<Set<string>>(() => new Set(['ROOT']));

  const toggleExpansion = useCallback((id: string) => {
      setExpandedIds(prev => {
          const next = new Set(prev);
          if (next.has(id)) next.delete(id);
          else next.add(id);
          return next;
      });
  }, []);

  // Mobile detection for touch-friendly interactions
  const [isMobile, setIsMobile] = useState(false);
  useEffect(() => {
    const checkMobile = () => setIsMobile(window.innerWidth < 768);
    checkMobile();
    window.addEventListener('resize', checkMobile);
    return () => window.removeEventListener('resize', checkMobile);
  }, []);

  // Track locally-created empty folders until they appear in server tree
  const [localEmptyFolders, setLocalEmptyFolders] = useState<Set<string>>(new Set());
  const [listingCompletePaths, setListingCompletePaths] = useState<Set<string>>(() => new Set());
  const [workingTree, setWorkingTree] = useState<NotebookFolderTreeDto | null>(null);
  const listingInFlightRef = useRef<Set<string>>(new Set());

  useEffect(() => {
    setListingCompletePaths(new Set());
    setWorkingTree(null);
    listingInFlightRef.current.clear();
  }, [projectId, notebookId]);

  useEffect(() => {
    if (!tree) {
      setWorkingTree(null);
      return;
    }
    setWorkingTree((prev) => graftLazyMountBranches(tree, prev, listingCompletePaths));
  }, [tree, listingCompletePaths]);

  const loadHostMountListing = useCallback(async (relativePath: string) => {
    if (!projectId || !notebookId || !relativePath) return;
    if (listingCompletePaths.has(relativePath)) return;
    if (listingInFlightRef.current.has(relativePath)) return;
    listingInFlightRef.current.add(relativePath);
    try {
      const listing = await notebookFilesApi.listHostMountLevel(projectId, notebookId, relativePath);
      setWorkingTree((prev) => {
        const base = prev ?? tree;
        if (!base) return prev;
        return mergeHostMountListingIntoTree(base, listing);
      });
      setListingCompletePaths((prev) => {
        const next = new Set(prev);
        next.add(relativePath);
        return next;
      });
    } catch (error) {
      console.error('Failed to lazy-load host mount listing', error);
      showToast({ type: 'error', title: 'Failed to load mapped folder contents', message: 'Please try again.' });
    } finally {
      listingInFlightRef.current.delete(relativePath);
    }
  }, [projectId, notebookId, listingCompletePaths, tree, showToast]);
  
  const addLocalEmptyFolder = useCallback((path: string) => {
    setLocalEmptyFolders(prev => new Set([...prev, path]));
    // Also expand the new folder and its parents
    setExpandedIds(prev => {
      const next = new Set(prev);
      next.add(path);
      // Expand parent folders too
      const parts = path.split('/');
      let current = '';
      for (let i = 0; i < parts.length - 1; i++) {
        current = current ? `${current}/${parts[i]}` : parts[i];
        next.add(current);
      }
      return next;
    });
  }, []);

  const removeLocalEmptyFolder = useCallback((path: string) => {
    setLocalEmptyFolders(prev => {
      if (!prev.has(path)) return prev;
      const next = new Set(prev);
      next.delete(path);
      // Also remove any child folders
      for (const p of prev) {
        if (p.startsWith(path + '/')) {
          next.delete(p);
        }
      }
      return next;
    });
  }, []);

  // Prune local folders that now exist in server tree (they have files now)
  useEffect(() => {
    if (!tree || localEmptyFolders.size === 0) return;
    
    const serverFolderPaths = new Set<string>();
    const collectServerFolders = (node: NotebookFolderTreeDto) => {
      if (node.relativePath) serverFolderPaths.add(node.relativePath);
      node.subFolders.forEach(collectServerFolders);
    };
    collectServerFolders(tree);
    
    // Remove local folders that now exist in server tree (they now have files)
    // Keep local folders that are NOT in the server tree
    setLocalEmptyFolders(prev => {
      const next = new Set<string>();
      for (const path of prev) {
        if (!serverFolderPaths.has(path)) {
          next.add(path); // Keep - not in server tree (still empty)
        }
      }
      return next.size !== prev.size ? next : prev;
    });
  }, [tree, localEmptyFolders.size]);

  // Helper to merge local empty folders into a tree node
  const mergeLocalFolders = useCallback((node: NotebookFolderTreeDto): NotebookFolderTreeDto => {
    if (localEmptyFolders.size === 0) return node;
    
    // Find local folders that belong in this node
    // Root node has relativePath: "" (empty string)
    const isRoot = !node.relativePath || node.relativePath === '';
    const nodePrefix = isRoot ? '' : node.relativePath + '/';
    const localFoldersForNode: string[] = [];
    
    for (const path of localEmptyFolders) {
      // Check if this local folder is a direct child of current node
      if (isRoot) {
        // Root level - direct children have no slashes
        if (!path.includes('/')) {
          localFoldersForNode.push(path);
        }
      } else if (path.startsWith(nodePrefix)) {
        const remainder = path.slice(nodePrefix.length);
        if (!remainder.includes('/')) {
          localFoldersForNode.push(path);
        }
      }
    }
    
    // Recursively process existing subfolders
    const mergedSubFolders = node.subFolders.map(sub => mergeLocalFolders(sub));
    
    // Add local empty folders that don't already exist
    const existingPaths = new Set(mergedSubFolders.map(f => f.relativePath));
    for (const localPath of localFoldersForNode) {
      if (!existingPaths.has(localPath)) {
        const name = localPath.includes('/') ? localPath.split('/').pop()! : localPath;
        mergedSubFolders.push({
          name,
          relativePath: localPath,
          subFolders: [],
          files: []
        });
      }
    }
    
    return {
      ...node,
      subFolders: mergedSubFolders
    };
  }, [localEmptyFolders]);

  // Merge local folders into tree for rendering
  const effectiveTree = useMemo(() => {
    const sourceTree = workingTree ?? tree;
    if (!sourceTree) return null;
    let merged = localEmptyFolders.size === 0 ? sourceTree : mergeLocalFolders(sourceTree);
    if (hostMounts.length === 0) {
      return merged;
    }

    const existingPaths = new Set(merged.subFolders.map((folder) => folder.relativePath));
    const mountSubFolders = [...merged.subFolders];
    for (const mount of hostMounts) {
      if (!existingPaths.has(mount.relativePath)) {
        mountSubFolders.push({
          name: mount.leafName,
          relativePath: mount.relativePath,
          subFolders: [],
          files: [],
        });
      }
    }

    return {
      ...merged,
      subFolders: mountSubFolders,
    };
  }, [workingTree, tree, localEmptyFolders, mergeLocalFolders, hostMounts]);

  const folderHasRenderableChildren = useCallback((node: NotebookFolderTreeDto, relativePath: string): boolean | null => {
    if (node.relativePath === relativePath) {
      return node.subFolders.length > 0 || node.files.length > 0;
    }

    for (const subFolder of node.subFolders) {
      const result = folderHasRenderableChildren(subFolder, relativePath);
      if (result !== null) {
        return result;
      }
    }

    return null;
  }, []);

  // Prefetch one-level listing for empty linked mount roots (no full-tree refresh).
  const emptyLinkedMountListingKeyRef = useRef<string | null>(null);
  useEffect(() => {
    if (!effectiveTree || hostMounts.length === 0) {
      emptyLinkedMountListingKeyRef.current = null;
      return;
    }

    const emptyLinkedMountPaths = hostMounts
      .filter((mount) => mount.displayState === 'Linked')
      .filter((mount) => !listingCompletePaths.has(mount.relativePath))
      .filter((mount) => folderHasRenderableChildren(effectiveTree, mount.relativePath) !== true)
      .map((mount) => mount.relativePath)
      .sort();

    if (emptyLinkedMountPaths.length === 0) {
      emptyLinkedMountListingKeyRef.current = null;
      return;
    }

    const key = emptyLinkedMountPaths.join('|');
    if (emptyLinkedMountListingKeyRef.current === key) {
      return;
    }

    emptyLinkedMountListingKeyRef.current = key;
    for (const path of emptyLinkedMountPaths) {
      void loadHostMountListing(path);
    }
  }, [effectiveTree, hostMounts, folderHasRenderableChildren, listingCompletePaths, loadHostMountListing]);

  const getVisibleItems = useCallback((node: NotebookFolderTreeDto): TreeItem[] => {
      let results: TreeItem[] = [];
      const normalizedSearchTerm = searchTerm?.trim().toLowerCase() ?? '';
      const hasActiveSearch = normalizedSearchTerm.length > 0;
      const hasMatchingDescendants = (n: NotebookFolderTreeDto, term: string): boolean => {
           if (n.files.some(f => f.fileName.toLowerCase().includes(term))) return true;
           return n.subFolders.some(sub => sub.name.toLowerCase().includes(term) || hasMatchingDescendants(sub, term));
      };
      
      const processNode = (n: NotebookFolderTreeDto) => {
          const showMe = !hasActiveSearch || n.name.toLowerCase().includes(normalizedSearchTerm) || hasMatchingDescendants(n, normalizedSearchTerm);
          if (!showMe) return;

          // Add folder itself if not root
          if (n.relativePath && n.relativePath !== '' && n.relativePath !== 'ROOT') {
               results.push({ type: 'folder', data: n, id: n.relativePath });
          }

          if (hasActiveSearch || expandedIds.has(n.relativePath || 'ROOT')) {
              [...n.subFolders]
                  .sort((a, b) => a.name.localeCompare(b.name))
                  .forEach(sub => processNode(sub));
              [...n.files]
                  .sort((a, b) => a.fileName.localeCompare(b.fileName))
                  .forEach(f => {
                      if (!hasActiveSearch || f.fileName.toLowerCase().includes(normalizedSearchTerm)) {
                          results.push({ type: 'file', data: f, id: f.id });
                      }
                  });
          }
      };
      
      if (node) {
          // Process children of root?
          // If node is root, we usually start inside.
          if (hasActiveSearch || expandedIds.has(node.relativePath || 'ROOT')) {
             [...node.subFolders]
                  .sort((a, b) => a.name.localeCompare(b.name))
                  .forEach(sub => processNode(sub));
             [...node.files]
                  .sort((a, b) => a.fileName.localeCompare(b.fileName))
                  .forEach(f => {
                      if (!hasActiveSearch || f.fileName.toLowerCase().includes(normalizedSearchTerm)) {
                          results.push({ type: 'file', data: f, id: f.id });
                      }
                  });
          }
      }
      return results;
  }, [expandedIds, searchTerm]);

  const visibleItems = useMemo(() => effectiveTree ? getVisibleItems(effectiveTree) : [], [effectiveTree, getVisibleItems]);

  const multiSelect = useMultiSelect<TreeItem>({
      items: visibleItems,
      getId: item => item.id,
      onSelectionChange: (ids) => {
          if (ids.size > 0 && onSectionActivate) {
              onSectionActivate('notebookFiles');
          }
      }
  });

  const listNav = useListKeyboardNavigation<TreeItem>({
      items: visibleItems,
      getId: item => item.id,
      onNavigate: (id) => {
          const item = visibleItems.find(i => i.id === id);
          if (item?.type === 'file') {
              if (onPreviewFile) onPreviewFile(item.data);
          } else if (item?.type === 'folder') {
              // Only toggle expansion for folders - don't navigate away
              toggleExpansion(id);
          }
      },
      onSelectionChange: (id, shift) => {
          multiSelect.handleClick(id, { shiftKey: shift, ctrlKey: false } as any);
          onSectionActivate?.('notebookFiles');
      }
  });

  useEffect(() => {
      if (activeSection !== 'notebookFiles') {
          multiSelect.clearSelection();
          listNav.setFocusedId(null);
      }
  }, [activeSection, multiSelect, listNav]);

  const [showBatchDeleteConfirm, setShowBatchDeleteConfirm] = useState(false);

  const performBatchDelete = useCallback(async () => {
        if (multiSelect.selectedCount === 0) return;
        
        const selectedItems = multiSelect.getSelectedItems();
        const fileIds = selectedItems
          .filter(i => i.type === 'file')
          .filter(i => {
            const file = i.data as NotebookFileDto;
            return !(file.isLinked || hostMounts.some(m => i.id === m.relativePath || isPathInsideHostMount(file.relativePath, m.relativePath)));
          })
          .map(i => i.id);
        const folderIds = selectedItems
          .filter(i => i.type === 'folder')
          .map(i => i.id)
          .filter(path => !hostMounts.some(m => path === m.relativePath || isPathInsideHostMount(path, m.relativePath)));

        if (fileIds.length > 0 && onDeleteFile) {
            for (const id of fileIds) await onDeleteFile(id);
        }

        if (folderIds.length > 0 && onDeleteFolder) {
            for (const path of folderIds) {
                await onDeleteFolder(path);
                // Clear any local empty-folder placeholder so it doesn't reappear
                // on the next tree merge (the server never persists an empty folder).
                removeLocalEmptyFolder(path);
            }
        }

        try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
        multiSelect.clearSelection();
        setShowBatchDeleteConfirm(false);
    }, [multiSelect, onDeleteFile, onDeleteFolder, hostMounts, removeLocalEmptyFolder]);

  const handleDeleteSelected = useCallback(async () => {
        if (multiSelect.selectedCount === 0) return;
        setShowBatchDeleteConfirm(true);
    }, [multiSelect]);

    // ---- Cut / copy / paste (in-app clipboard, files only; notebook tree is path-keyed) ----
    const { clipboard: fileClipboard, setClipboard: setFileClipboard } = useFileClipboard();

    const onClipboardCutCopy = useCallback((files: { relativePath: string }[], mode: 'cut' | 'copy') => {
        if (files.length === 0) return;
        setFileClipboard({ kind: 'notebook', paths: files.map(f => f.relativePath), mode });
        showToast({
            type: 'info',
            title: mode === 'cut' ? 'Cut' : 'Copied',
            message: files.length === 1 ? files[0].relativePath : `${files.length} files`,
            duration: 2500,
        });
    }, [setFileClipboard, showToast]);

    // Flat list of every file in the tree for paste-time domain lookup.
    const collectNotebookFiles = (node: NotebookFolderTreeDto): NotebookFileDto[] => {
        let files = [...node.files];
        for (const sub of node.subFolders) {
            files = files.concat(collectNotebookFiles(sub));
        }
        return files;
    };

    const onClipboardPasteInto = useCallback(async (destinationFolderPath: string | undefined) => {
        if (!fileClipboard || fileClipboard.kind !== 'notebook' || !projectId || !notebookId) return;
        let ok = 0;
        const failures: string[] = [];
        // Domain classification comes from the tree (isShared / isLinked); the
        // SERVER owns every copy/move operation for all domains.
        const allFiles = effectiveTree ? collectNotebookFiles(effectiveTree) : [];
        for (const relativePath of fileClipboard.paths) {
            const file = allFiles.find(f => f.relativePath === relativePath);
            const domain = file?.isShared ? 'shared'
                : (file?.isLinked || hostMounts.some(m => isPathInsideHostMount(relativePath, m.relativePath))) ? 'mount'
                : 'db';
            try {
                if (fileClipboard.mode === 'copy') {
                    await api.projects.notebooks.clipboardCopy(projectId, notebookId, relativePath, domain, destinationFolderPath);
                } else {
                    await api.projects.notebooks.clipboardMove(projectId, notebookId, relativePath, domain, destinationFolderPath);
                }
                ok += 1;
            } catch (error) {
                console.error('Failed to paste notebook file:', error);
                failures.push(relativePath);
            }
        }
        if (fileClipboard.mode === 'cut') {
            setFileClipboard(null);
        }
        try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
        if (ok > 0) {
            showToast({
                type: failures.length > 0 ? 'warning' : 'success',
                title: failures.length > 0 ? 'Paste completed with errors' : (fileClipboard.mode === 'cut' ? 'Moved' : 'Pasted'),
                message: destinationFolderPath || 'Notebook root',
                duration: 3000,
            });
        } else if (failures.length > 0) {
            showToast({ type: 'error', title: 'Paste failed', message: failures.join(', '), duration: 5000 });
        }
    }, [fileClipboard, projectId, notebookId, setFileClipboard, showToast, effectiveTree, hostMounts]);

  // Paste destination: the focused folder when focus is on a folder node,
  // otherwise the notebook root (undefined).
  const resolveNotebookPasteDestination = useCallback((): string | undefined => {
    const focusedId = listNav.focusedId;
    if (!focusedId || !effectiveTree) return undefined;
    const findFolder = (node: NotebookFolderTreeDto): NotebookFolderTreeDto | null => {
      if (node.relativePath === focusedId || node.id === focusedId) return node;
      for (const sub of node.subFolders) {
        const found = findFolder(sub);
        if (found) return found;
      }
      return null;
    };
    const target = findFolder(effectiveTree);
    if (!target) return undefined;
    const isRoot = !target.relativePath || target.relativePath === '';
    return isRoot ? undefined : target.relativePath;
  }, [listNav.focusedId, effectiveTree]);
    const [renamingId, setRenamingId] = useState<string | null>(null);

    useSidebarKeyboardShortcuts({
        isActive: activeSection === 'notebookFiles',
        onDelete: handleDeleteSelected,
        onSelectAll: () => multiSelect.selectAll(),
        onClearSelection: () => multiSelect.clearSelection(),
        onCopy: () => {
            const files = multiSelect.getSelectedItems()
                .filter(i => i.type === 'file')
                .map(i => ({ relativePath: (i.data as NotebookFileDto).relativePath }));
            onClipboardCutCopy(files, 'copy');
        },
        onCut: () => {
            const files = multiSelect.getSelectedItems()
                .filter(i => i.type === 'file')
                .map(i => ({ relativePath: (i.data as NotebookFileDto).relativePath }));
            onClipboardCutCopy(files, 'cut');
        },
        onPaste: () => {
            void onClipboardPasteInto(resolveNotebookPasteDestination());
        },
        onRename: () => {
             if (multiSelect.selectedCount === 1) {
                 const item = multiSelect.getSelectedItems()[0];
                 const isMountRootItem = item.type === 'folder' && hostMounts.some(m => item.id === m.relativePath);
                 if (!isMountRootItem && ((item.type === 'file') || (item.type === 'folder' && onRenameFolder))) {
                     setRenamingId(item.id);
                 }
             }
        }
    });

  const contextValue: NotebookFolderTreeContextType = {
      expandedIds,
      toggleExpansion,
      multiSelect,
      focusedId: listNav.focusedId,
      setFocusedId: listNav.setFocusedId,
      handleKeyDown: listNav.handleKeyDown,
      searchTerm,
      renamingId,
      setRenamingId,
      isActive: activeSection === 'notebookFiles',
      focusIntentRef: listNav.focusIntentRef,
      isMobile,
      localEmptyFolders,
      addLocalEmptyFolder,
      removeLocalEmptyFolder,
      hostMounts,
      isAdmin,
      getMountForPath,
      getEnclosingMount,
      sharedFolders,
      getSharedRootForPath,
      getEnclosingSharedFolder: getEnclosingSharedFolderFn,
      isSharedRoot: isSharedRootPath,
      isInsideSharedFolder: isInsideSharedFolderPath,
      loadHostMountListing,
      listingCompletePaths,
      onOpenMapHostFolderDialog: () => setShowMapHostFolderDialog(true),
      onCheckMappedFolders: handleCheckMappedFolders,
      onRemoveMappedFolder: handleRemoveMappedFolder,
      onShowApplyCommand: handleShowApplyCommand,
      onShowRemoveCommand: handleShowRemoveCommand,
      refreshNotebookFiles: requestNotebookFilesRefresh,
      fileClipboard,
      onClipboardCutCopy,
      onClipboardPasteInto,
  };

  const closeCurrentMenuRef = useRef<(() => void) | null>(null);
  const registerOpenMenu = useCallback((closer: () => void) => {
    if (closeCurrentMenuRef.current) closeCurrentMenuRef.current();
    closeCurrentMenuRef.current = closer;
  }, []);

  useEffect(() => {
    const handleClose = () => {
        if (closeCurrentMenuRef.current) {
            closeCurrentMenuRef.current();
            closeCurrentMenuRef.current = null;
        }
    };
    
    // Test-plan §1 convention: context menus close on Escape. Only fires
    // while a menu is open, so Escape still reaches rename inputs/dialogs.
    const handleEscape = (event: KeyboardEvent) => {
        if (event.key === 'Escape' && closeCurrentMenuRef.current) {
            event.stopPropagation();
            handleClose();
        }
    };

    window.addEventListener('click', handleClose);
    window.addEventListener('focusin', handleClose);
    window.addEventListener('close-context-menus', handleClose);
    window.addEventListener('keydown', handleEscape);
    
    return () => {
        window.removeEventListener('click', handleClose);
        window.removeEventListener('focusin', handleClose);
        window.removeEventListener('close-context-menus', handleClose);
        window.removeEventListener('keydown', handleEscape);
    };
  }, []);

  // Helper to find a file by relative path and get its parent folder paths
  const findFileAndParents = useCallback((node: NotebookFolderTreeDto, relativePath: string, parentPaths: string[] = []): { file: NotebookFileDto; parentPaths: string[] } | null => {
    // Check files in this folder
    for (const file of node.files) {
      if (
        notebookPathMatches(file.relativePath, relativePath) ||
        notebookPathMatches(file.fileName, relativePath)
      ) {
        return { file, parentPaths: [...parentPaths, node.relativePath || 'ROOT'] };
      }
    }
    
    // Check subfolders recursively
    for (const subFolder of node.subFolders) {
      const found = findFileAndParents(subFolder, relativePath, [...parentPaths, node.relativePath || 'ROOT']);
      if (found) return found;
    }
    
    return null;
  }, []);

  // Keep a live ref so pill-click retry can see the tree after refresh-notebook-files.
  const effectiveTreeRef = useRef<NotebookFolderTreeDto | null>(null);
  useEffect(() => {
    effectiveTreeRef.current = effectiveTree;
  }, [effectiveTree]);

  // Listen for external file selection requests (from turn file pills)
  useEffect(() => {
    const selectInTree = (relativePath: string, currentTree: NotebookFolderTreeDto) => {
      const result = findFileAndParents(currentTree, relativePath);
      if (!result) {
        return false;
      }

      const { file, parentPaths } = result;

      setExpandedIds(prev => {
        const next = new Set(prev);
        for (const path of parentPaths) {
          next.add(path);
        }
        return next;
      });

      multiSelect.setSelection([file.id]);
      listNav.setFocusedId(file.id);
      onSectionActivate?.('notebookFiles');

      setTimeout(() => {
        const fileElement = document.querySelector(`[data-file-id="${file.id}"]`);
        if (fileElement) {
          fileElement.scrollIntoView({ behavior: 'smooth', block: 'center' });
        }
      }, 100);

      return true;
    };

    const handleSelectFile = (event: Event) => {
      const customEvent = event as CustomEvent<{ relativePath: string }>;
      const { relativePath } = customEvent.detail;

      if (!relativePath) return;

      const currentTree = effectiveTreeRef.current ?? tree;
      if (currentTree && selectInTree(relativePath, currentTree)) {
        return;
      }

      // Pills can appear before the polled tree catches RegisterFiles — refresh and retry.
      console.warn(`File not found for path: ${relativePath}; refreshing notebook files and retrying`);
      requestNotebookFilesRefresh();

      let attempts = 0;
      const retry = () => {
        attempts += 1;
        const latestTree = effectiveTreeRef.current;
        if (latestTree && selectInTree(relativePath, latestTree)) {
          return;
        }
        if (attempts < 5) {
          window.setTimeout(retry, 300);
          return;
        }
        console.warn(`File still not found for path after refresh: ${relativePath}`);
      };
      window.setTimeout(retry, 300);
    };
    
    window.addEventListener('select-notebook-file', handleSelectFile);
    
    return () => {
      window.removeEventListener('select-notebook-file', handleSelectFile);
    };
  }, [tree, findFileAndParents, multiSelect, listNav, onSectionActivate, requestNotebookFilesRefresh]);

  if (!effectiveTree) {
    return (
      <div className="p-4 text-center text-gray-500">
        <p className="text-sm">No files available</p>
      </div>
    );
  }

  return (
    <NotebookFolderTreeContext.Provider value={contextValue}>
    <div className="folder-tree overflow-auto" onContextMenuCapture={(e)=>e.preventDefault()}>
      <NotebookFolderNode
        folder={effectiveTree}
        level={0}
        notebookName={notebookName}
        selectedItem={selectedItem}
        onItemSelect={onItemSelect}
        onCreateFolder={onCreateFolder}
        onRenameFolder={onRenameFolder}
        onDeleteFolder={onDeleteFolder}
        onMoveFile={onMoveFile}
        onDeleteFile={onDeleteFile}
        onRenameFile={onRenameFile}
        onUploadToFolder={onUploadToFolder}
        onPublishToProject={onPublishToProject}
        onPreviewFile={onPreviewFile}
        canEdit={canEdit}
        registerOpenMenu={registerOpenMenu}
        searchTerm={searchTerm}
        homePageFileId={homePageFileId}
        onSetHomePage={onSetHomePage}
      />
    </div>
    <ConfirmationDialog 
        isOpen={showBatchDeleteConfirm} 
        onClose={() => setShowBatchDeleteConfirm(false)} 
        onConfirm={performBatchDelete} 
        title="Confirm Deletion" 
        message={`Are you sure you want to delete ${multiSelect.selectedCount} item${multiSelect.selectedCount > 1 ? 's' : ''}? This action cannot be undone.`} 
        confirmText="Delete" 
        cancelText="Cancel" 
    />
    <MapHostFolderDialog
      isOpen={showMapHostFolderDialog}
      onClose={() => setShowMapHostFolderDialog(false)}
      onSubmit={handleCreateHostMount}
      scope="Notebook"
    />
    <HostMountCommandDialog
      isOpen={commandDialog != null}
      title={commandDialog?.title ?? ''}
      description={commandDialog?.description ?? ''}
      command={commandDialog?.command ?? ''}
      onClose={() => setCommandDialog(null)}
    />
    <ConfirmationDialog
      isOpen={showRemoveMountConfirm}
      onClose={() => {
        setShowRemoveMountConfirm(false);
        setMountIdPendingRemoval(null);
      }}
      onConfirm={() => void confirmRemoveMappedFolder()}
      title="Remove mapped folder"
      message="Remove this host folder mapping from the notebook? Host files are not deleted; symlinks will be removed and you will receive a host command to update compose."
      confirmText="Remove mapping"
      cancelText="Cancel"
      isLoading={isMountActionLoading}
    />
    </NotebookFolderTreeContext.Provider>
  );
}; 

export const NotebookFolderTree = React.memo(NotebookFolderTreeComponent);
