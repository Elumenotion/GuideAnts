import React, { useState, useCallback, useEffect, useRef, useLayoutEffect, createContext, useContext, useMemo } from 'react';
import { FolderTreeDto, CreateFolderDto, ProjectFolderDto, ProjectContentFile } from '../../../types/project';
import { createPortal } from 'react-dom';
import { FileIcon } from '../../common/FileIcon';
import { api } from '../../../services/api';
import { sharedWorkingFoldersApi } from '../../../services/sharedWorkingFolders';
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
import { ConfirmationDialog } from '../../common/ConfirmationDialog';
import { useToast } from '../../common/Toast';
import { useActionErrorToast } from '../../../features/notifications/errorToasts';
import { HostMountStateBadge } from '../../notebook/hostMounts/HostMountStateBadge';
import type { HostFolderMountStatus } from '../../../types/hostFolderMount';
import { deriveHostMountDisplayState } from '../../../utils/hostMountDisplayState';
import { deriveSharedDisplayState, SHARED_DISPLAY_STATE_CLASSES, SHARED_DISPLAY_STATE_LABELS } from '../../../utils/sharedDisplayState';
import {
  graftLazyMountBranchesProject,
  mergeHostMountListingIntoProjectTree,
} from '../../../utils/hostMountTreeMerge';

// Context for sharing state down the tree
type TreeItem = 
    | { type: 'file'; data: ProjectContentFile; id: string }
    | { type: 'folder'; data: FolderTreeDto; id: string };

interface FolderTreeContextType {
    expandedIds: Set<string>;
    toggleExpansion: (id: string) => void;
    multiSelect: UseMultiSelectReturn<TreeItem>;
    focusedId: string | null;
    setFocusedId: (id: string | null) => void;
    // We pass handleKeyDown to be attached to items
    handleKeyDown: (event: React.KeyboardEvent) => void;
    searchTerm?: string;
    renamingId: string | null;
    setRenamingId: (id: string | null) => void;
    isActive: boolean;
    /** Ref that indicates focus should be programmatically applied. Check and reset to false after applying. */
    focusIntentRef: React.MutableRefObject<boolean>;
    /** Mobile detection for touch-friendly single-tap behavior */
    isMobile: boolean;
    listingCompletePaths: Set<string>;
    loadHostMountListing: (relativePath: string) => Promise<void>;
    /** In-app file clipboard (cut/copy/paste). Files only; folders are never cut/copied. */
    fileClipboard: import('../../../hooks/useFileClipboard').FileClipboardPayload | null;
    /** Queue the selected files (from the current selection or a specific file) for cut/copy. */
    onClipboardCutCopy: (files: { id: string; relativePath: string }[], mode: 'cut' | 'copy') => void;
    /** Paste the clipboard into the given destination folder (undefined = project root). */
    onClipboardPasteInto: (destinationFolderId: string | undefined) => Promise<void>;
}

const FolderTreeContext = createContext<FolderTreeContextType | undefined>(undefined);

// Props for the ProjectFileItem component (extracted for useLongPress hook)
interface ProjectFileItemProps {
  file: ProjectContentFile;
  paddingLeft: number;
  disabled: boolean;
  selectedFileId?: string;
  editingFileId: string | null;
  editingFileName: string;
  onFileSelect?: (fileId: string) => void;
  onFileContextMenu: (e: React.MouseEvent, file: ProjectContentFile) => void;
  onFileDragStart: (e: React.DragEvent, file: ProjectContentFile) => void;
  onFileDragEnd: (e: React.DragEvent) => void;
  onFileRenameKeyDown: (e: React.KeyboardEvent, fileId: string) => void;
  onSaveFileRename: (fileId: string) => void;
  onEditingFileNameChange: (value: string) => void;
}

/**
 * Individual file item component for project files.
 * Extracted to properly use the useLongPress hook (hooks can't be called in loops).
 */
function ProjectFileItem({
  file,
  paddingLeft,
  disabled,
  selectedFileId,
  editingFileId,
  editingFileName,
  onFileSelect,
  onFileContextMenu,
  onFileDragStart,
  onFileDragEnd,
  onFileRenameKeyDown,
  onSaveFileRename,
  onEditingFileNameChange,
}: ProjectFileItemProps) {
  const context = useContext(FolderTreeContext);
  const isSelected = context?.multiSelect.isSelected(file.id);
  const isFocused = context?.focusedId === file.id;
  const isOpen = selectedFileId === file.id;
  const isMobile = context?.isMobile ?? false;

  // Long press handler for mobile context menu
  const longPressHandlers = useLongPress({
    onLongPress: (e) => {
      if (!disabled && isMobile) {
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
    disabled: disabled || !isMobile,
    threshold: 500,
  });

  return (
    <div
      key={file.id}
      draggable={!disabled && editingFileId !== file.id}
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
      onContextMenu={(e) => onFileContextMenu(e, file)}
      className={`
        flex items-center px-2 py-1 cursor-pointer text-sm outline-none
        ${isSelected ? 'bg-blue-100' : 'hover:bg-gray-100'}
        ${isFocused ? 'ring-2 ring-blue-500 ring-inset' : ''}
        ${isOpen ? 'text-blue-600' : ''}
      `}
      style={{ paddingLeft: `${paddingLeft + 20}px` }}
      onClick={(e) => {
        if (!disabled) {
          // On mobile: single tap opens immediately
          // On desktop: single click selects, double-click opens
          if (isMobile) {
            onFileSelect?.(file.id);
          } else {
            context?.multiSelect.handleClick(file.id, e);
            context?.setFocusedId(file.id);
          }
        }
      }}
      onDoubleClick={() => {
        if (!disabled && !isMobile && editingFileId !== file.id) onFileSelect?.(file.id);
      }}
      onKeyDown={(e) => {
        if (disabled) return;
        context?.handleKeyDown(e);
      }}
      {...longPressHandlers}
      data-selected={isSelected ? 'true' : 'false'}
      aria-selected={isSelected ? true : undefined}
      data-tour-id="sidebar.file.item"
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
        <span className="truncate flex-grow">{file.fileName}</span>
      )}
      <span className="text-xs text-gray-500 ml-2 flex-shrink-0">{formatFileSize(file.fileSize || 0)}</span>
    </div>
  );
}

interface FolderTreeProps {
    folderTree: FolderTreeDto | null;
    folders: ProjectFolderDto[];
    projectId: string;
    selectedFileId?: string;
    selectedFolderId?: string;
    onFileSelect?: (fileId: string) => void;
    onFolderSelect?: (folderId: string) => void;
    onCreateFolder?: (parentFolderId: string | undefined, folderData: CreateFolderDto) => Promise<void>;
    onRenameFolder?: (folderId: string, newName: string) => Promise<void>;
    onDeleteFolder?: (folderId: string) => Promise<void>;
    onMoveFile?: (fileId: string, destinationFolderId: string | undefined) => Promise<void>;
    onUploadToFolder?: (folderId?: string) => void;
    onDeleteFile?: (fileId: string) => Promise<void>;
    onDeleteFiles?: (fileIds: string[]) => Promise<void>;
    onRenameFile?: (fileId: string, newName: string) => Promise<void>;
    onCreateNotebookFromFile?: (fileId: string, fileName: string) => void;
    onCreateNotebookFromFiles?: (files: { id: string; fileName: string }[]) => void;
    onDownloadFiles?: (files: { id: string; fileName: string }[]) => void;
    resolveProjectFilePath?: (relativePath: string) => string | undefined;
    homePageContentFileId?: string;
    onSetHomePage?: (fileId: string | null) => Promise<void>;
    disabled?: boolean;
    searchTerm?: string;
    onFileContentChanged?: (fileId: string, newVersion: number) => void;

    // Host mount props
    isAdmin?: boolean;
    onMapHostFolder?: () => void;
    onRemoveMappedFolder?: (mountId: string) => void;
    onShowApplyCommand?: (mountId: string) => void;
    onShowRemoveCommand?: (mountId: string) => void;
    onCheckMappedFolders?: (mountId: string) => void;

    // Shared working folder props (plan §9.2)
    canEditShared?: boolean;
    onOpenSharedFolders?: () => void;
    /** R1: opens the shared-folders dialog in the create form (root menu only). */
    onNewSharedFolder?: () => void;
    onRenameSharedFolder?: (folderId: string) => void;
    onRemoveSharedFolder?: (folderId: string) => void;
    onCheckSharedFolders?: () => void;
    /** Opens a file picker that uploads into the shared folder at `relativePath`. */
    onUploadSharedToPath?: (relativePath: string) => void;

    // Coordination props
    activeSection?: string;
    onSectionActivate?: (section: string) => void;
}

interface FolderNodeProps {
    folder: FolderTreeDto;
    level: number;
    // Props passed via recursion
    folders: ProjectFolderDto[];
    projectId: string;
    selectedFileId?: string;
    selectedFolderId?: string;
    onFileSelect?: (fileId: string) => void;
    onFolderSelect?: (folderId: string) => void;
    onCreateFolder?: (parentFolderId: string | undefined, folderData: CreateFolderDto) => Promise<void>;
    onRenameFolder?: (folderId: string, newName: string) => Promise<void>;
    onDeleteFolder?: (folderId: string) => Promise<void>;
    onMoveFile?: (fileId: string, destinationFolderId: string | undefined) => Promise<void>;
    onUploadToFolder?: (folderId?: string) => void;
    onDeleteFile?: (fileId: string) => Promise<void>;
    onDeleteFiles?: (fileIds: string[]) => Promise<void>;
    onRenameFile?: (fileId: string, newName: string) => Promise<void>;
    onCreateNotebookFromFile?: (fileId: string, fileName: string) => void;
    onCreateNotebookFromFiles?: (files: { id: string; fileName: string }[]) => void;
    resolveProjectFilePath?: (relativePath: string) => string | undefined;
    homePageContentFileId?: string;
    onSetHomePage?: (fileId: string | null) => Promise<void>;
    disabled?: boolean;
    registerOpenMenu: (closer: () => void) => void;
    searchTerm?: string;
    onFileContentChanged?: (fileId: string, newVersion: number) => void;
    isAdmin?: boolean;
    onMapHostFolder?: () => void;
    onRemoveMappedFolder?: (mountId: string) => void;
    onShowApplyCommand?: (mountId: string) => void;
    onShowRemoveCommand?: (mountId: string) => void;
    onCheckMappedFolders?: (mountId: string) => void;
    canEditShared?: boolean;
    onOpenSharedFolders?: () => void;
    onNewSharedFolder?: () => void;
    onRenameSharedFolder?: (folderId: string) => void;
    onRemoveSharedFolder?: (folderId: string) => void;
    onCheckSharedFolders?: () => void;
    onUploadSharedToPath?: (relativePath: string) => void;
    parentInsideMount?: boolean;
    parentInsideShared?: boolean;
}

const FolderNode: React.FC<FolderNodeProps> = ({
    folder,
    level,
    folders,
    projectId,
    selectedFileId,
    selectedFolderId,
    onFileSelect,
    onFolderSelect,
    onCreateFolder,
    onRenameFolder,
    onDeleteFolder,
    onMoveFile,
    onUploadToFolder,
    onDeleteFile,
    onDeleteFiles,
    onRenameFile,
    onCreateNotebookFromFile,
    onCreateNotebookFromFiles,
    resolveProjectFilePath,
    homePageContentFileId,
    onSetHomePage,
    disabled = false,
    registerOpenMenu,
    searchTerm,
    onFileContentChanged,
    isAdmin,
    onMapHostFolder,
    onRemoveMappedFolder,
    onShowApplyCommand,
    onShowRemoveCommand,
    onCheckMappedFolders,
    canEditShared,
    onOpenSharedFolders,
    onNewSharedFolder,
    onRenameSharedFolder,
    onRemoveSharedFolder,
    onCheckSharedFolders,
    onUploadSharedToPath,
    parentInsideMount = false,
    parentInsideShared = false,
}) => {
    const { showToast } = useToast();
    const showActionError = useActionErrorToast();
    const insideMount = parentInsideMount || !!folder.isHostMount || !!folder.isLinked;
    // Shared working folders: the root node is the shared folder itself; children
    // inside it are `insideShared` (fully mutable per R-B, routed to the shared
    // endpoints). The root is protected from rename/move/delete (R-C).
    const isSharedRoot = !!folder.isShared;
    const insideShared = parentInsideShared;
    // Files rendered directly under the shared root belong to the shared domain too:
    // their mutations (delete/rename/upload/save) must route to the shared endpoints,
    // never the DB-row paths (R3/R-E). Folder-level insideShared stays false on the
    // root itself (the root is protected, R-C); this flag is for the node's FILES.
    const filesInsideShared = insideShared || isSharedRoot;
    const context = useContext(FolderTreeContext);
    
    // Helper function to check if a folder has matching descendants
    const hasMatchingDescendants = (folderNode: FolderTreeDto, term: string): boolean => {
        const hasMatchingFiles = folderNode.files.some(file => 
            file.fileName.toLowerCase().includes(term)
        );
        if (hasMatchingFiles) return true;
        return folderNode.subFolders.some(subFolder => 
            subFolder.name.toLowerCase().includes(term) || 
            hasMatchingDescendants(subFolder, term)
        );
    };

    // Local files state to reflect optimistic additions
    const [localFiles, setLocalFiles] = useState<ProjectContentFile[]>(folder.files);
    useEffect(() => {
        setLocalFiles(folder.files);
    }, [folder.files]);

    const sourceFilesForSearch = localFiles;
    const scopedFilterBySearch = (term: string) => {
        if (!term?.trim()) {
            return {
                filteredSubFolders: folder.subFolders,
                filteredFiles: sourceFilesForSearch,
                shouldShow: true
            };
        }
        const searchLower = term.toLowerCase().trim();
        const filteredSubFolders = folder.subFolders.filter(sub =>
            sub.name.toLowerCase().includes(searchLower) || hasMatchingDescendants(sub, searchLower)
        );
        const filteredFiles = sourceFilesForSearch.filter(f => f.fileName.toLowerCase().includes(searchLower));
        const shouldShow = filteredSubFolders.length > 0 || filteredFiles.length > 0 || folder.name.toLowerCase().includes(searchLower);
        return { filteredSubFolders, filteredFiles, shouldShow };
    };

    const { filteredSubFolders, filteredFiles, shouldShow } = scopedFilterBySearch(searchTerm || '');
    
    // Use expanded state from context or fallback
    const isExpanded = context?.expandedIds.has(folder.id || 'ROOT') ?? true;
    const needsLazyListing = Boolean(
      insideMount
      && folder.relativePath
      && context
      && !context.listingCompletePaths.has(folder.relativePath),
    );
    const toggleExpand = () => {
      context?.toggleExpansion(folder.id || 'ROOT');
      if (needsLazyListing && folder.relativePath) {
        void context?.loadHostMountListing(folder.relativePath);
      }
    };

    const [isEditing, setIsEditing] = useState(false);
    const [editName, setEditName] = useState(folder.name);
    const [showContextMenu, setShowContextMenu] = useState(false);
    const [showFileContextMenu, setShowFileContextMenu] = useState(false);
    const [contextMenuPosition, setContextMenuPosition] = useState({ x: 0, y: 0 });
    const [selectedContextFile, setSelectedContextFile] = useState<ProjectContentFile | null>(null);
    const [isCreatingSubfolder, setIsCreatingSubfolder] = useState(false);
    const [newSubfolderName, setNewSubfolderName] = useState('');
    const [dragOverFolder, setDragOverFolder] = useState<string | null>(null);
    const [editingFileId, setEditingFileId] = useState<string | null>(null);
    const [editingFileName, setEditingFileName] = useState('');
    const [isMdEditorOpen, setIsMdEditorOpen] = useState(false);
    const [mdEditorContent, setMdEditorContent] = useState('');
    const [mdEditorLoading, setMdEditorLoading] = useState(false);
    const [mdEditorError, setMdEditorError] = useState<string | undefined>(undefined);
    // C1-01: relative path of a markdown file created through the shared upload
    // endpoint in this editor session; its Save routes back to that endpoint.
    const [sharedCreatedMdPath, setSharedCreatedMdPath] = useState<string | null>(null);
    const [isCreatingMd, setIsCreatingMd] = useState(false);
    const [creatingMdFolderId, setCreatingMdFolderId] = useState<string | undefined>(undefined);
    const [creatingMdFileName, setCreatingMdFileName] = useState<string>('');
    const [officeDocsAvailable, setOfficeDocsAvailable] = useState(false);
    const officeDocsCheckRef = useRef(0);

    const menuRef = useRef<HTMLDivElement | null>(null);

    useLayoutEffect(() => {
        if ((showContextMenu || showFileContextMenu) && menuRef.current) {
            const rect = menuRef.current.getBoundingClientRect();
            const margin = 8;
            let newX = contextMenuPosition.x;
            let newY = contextMenuPosition.y;
            if (rect.right + margin > window.innerWidth) {
                newX = Math.max(margin, newX - (rect.right + margin - window.innerWidth));
            }
            if (rect.bottom + margin > window.innerHeight) {
                newY = Math.max(margin, newY - (rect.bottom + margin - window.innerHeight));
            }
            if (newX !== contextMenuPosition.x || newY !== contextMenuPosition.y) {
                setContextMenuPosition({ x: newX, y: newY });
            }
        }
    }, [showContextMenu, showFileContextMenu, contextMenuPosition, officeDocsAvailable]);

    const [showDeleteFolderConfirm, setShowDeleteFolderConfirm] = useState(false);
    const [showDeleteFileConfirm, setShowDeleteFileConfirm] = useState(false);
    const [showBatchDeleteConfirm, setShowBatchDeleteConfirm] = useState(false);
    const [folderToDelete, setFolderToDelete] = useState<string | null>(null);
    const [fileToDelete, setFileToDelete] = useState<ProjectContentFile | null>(null);

    const hasChildren = filteredSubFolders.length > 0 || filteredFiles.length > 0;
    const paddingLeft = level === 0 ? 0 : level * 20 + 8;

    const handleFolderClick = useCallback(() => {
        if (!disabled && folder.id) {
            onFolderSelect?.(folder.id);
        }
    }, [disabled, folder.id, onFolderSelect]);

    const handleToggleExpand = useCallback((e: React.MouseEvent) => {
        e.stopPropagation();
        toggleExpand();
    }, [toggleExpand]);

    const handleContextMenu = useCallback((e: React.MouseEvent) => {
        if (disabled) return;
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
        if (context && folder.id && !context.multiSelect.isSelected(folder.id)) {
            context.multiSelect.setSelection([folder.id]);
        }
        setContextMenuPosition({ x: e.clientX, y: e.clientY });
        setShowContextMenu(true);
        if (!insideMount) {
            // Only the latest open's answer counts, so an older, slower check can't
            // switch the items on after a newer one found DocumentServer down.
            const check = ++officeDocsCheckRef.current;
            setOfficeDocsAvailable(false);
            void isDocumentServerLive().then((live) => {
                if (officeDocsCheckRef.current === check) setOfficeDocsAvailable(live);
            });
        }
    }, [disabled, registerOpenMenu, context, folder.id, insideMount]);

    const handleStartRename = useCallback(() => {
        setIsEditing(true);
        setEditName(folder.name);
        setShowContextMenu(false);
    }, [folder.name]);

    useEffect(() => {
        if (context?.renamingId) {
            // Check if this folder needs renaming
            if (context.renamingId === folder.id) {
                handleStartRename();
                context.setRenamingId(null);
                return;
            }
            // Check if a file in this folder needs renaming
            const fileToRename = localFiles.find(f => f.id === context.renamingId);
            if (fileToRename) {
                setEditingFileId(context.renamingId);
                setEditingFileName(fileToRename.fileName);
                setShowFileContextMenu(false); // Ensure menu is closed
                context.setRenamingId(null);
            }
        }
    }, [context?.renamingId, folder.id, localFiles, handleStartRename, context]);

    const handleSaveRename = useCallback(async () => {
        if (editName.trim() && editName !== folder.name) {
            try {
                // C3-01: the shared branch is tested FIRST. A shared child folder
                // also satisfies insideMount (it is linked), and the mounted
                // rename endpoint does not serve shared roots — the rename must
                // go through the shared endpoint (R-B).
                if (insideShared && folder.relativePath && canEditShared) {
                    // Shared working folder child (R-B): rename is a byte-move under
                    // the shared root, routed to the shared endpoint. Every notebook sees it.
                    setIsEditing(false);
                    await sharedWorkingFoldersApi.renameEntry(projectId, folder.relativePath, editName.trim());
                    try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                    try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
                } else if (insideMount && folder.relativePath) {
                    setIsEditing(false);
                    await api.projects.renameMountedByPath(projectId, folder.relativePath, editName.trim());
                    try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                } else if (folder.id) {
                    await onRenameFolder?.(folder.id, editName.trim());
                    setIsEditing(false);
                }
            } catch (error) {
                console.error('Failed to rename folder:', error);
                showToast({ type: 'error', title: 'Failed to rename folder', message: 'Please try again.' });
            }
        } else {
            setIsEditing(false);
            setEditName(folder.name);
        }
    }, [editName, folder.name, folder.id, folder.relativePath, onRenameFolder, insideMount, insideShared, canEditShared, projectId]);

    const handleCancelRename = useCallback(() => {
        setIsEditing(false);
        setEditName(folder.name);
    }, [folder.name]);

    const handleKeyDownFolderRename = useCallback((e: React.KeyboardEvent) => {
        if (e.key === 'Enter') handleSaveRename();
        else if (e.key === 'Escape') handleCancelRename();
    }, [handleSaveRename, handleCancelRename]);

    const handleCreateSubfolder = useCallback(() => {
        setShowContextMenu(false);
        setIsCreatingSubfolder(true);
        setNewSubfolderName('');
        // Ensure expanded if not already
        if (!isExpanded) toggleExpand();
    }, [isExpanded, toggleExpand]);

    const handleSaveNewSubfolder = useCallback(async () => {
        if (!newSubfolderName.trim()) {
            setIsCreatingSubfolder(false);
            return;
        }
        let parentId: string | undefined;
        if (level === 0) parentId = undefined;
        else if (folder.id) parentId = folder.id;
        else {
            const match = folders.find(f => f.relativePath === folder.relativePath);
            parentId = match?.id;
        }
        try {
            if ((insideShared || isSharedRoot) && folder.relativePath && canEditShared) {
                // Shared working folder child (R-B): mkdir under the shared root.
                // The shared ROOT itself may receive child folders (plan §9.5).
                const parentPath = level === 0
                    ? folder.relativePath
                    : (folder.id ? folder.relativePath : `${folder.relativePath}`);
                await sharedWorkingFoldersApi.createFolder(projectId, `${parentPath}/${newSubfolderName.trim()}`);
                try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
            } else {
                await onCreateFolder?.(parentId, { name: newSubfolderName.trim() });
            }
        } finally {
            setIsCreatingSubfolder(false);
        }
    }, [newSubfolderName, folder, onCreateFolder, level, folders, insideShared, isSharedRoot, canEditShared, projectId]);

    const handleKeyDownNewSubfolder = useCallback((e: React.KeyboardEvent) => {
        if (e.key === 'Enter') handleSaveNewSubfolder();
        else if (e.key === 'Escape') setIsCreatingSubfolder(false);
    }, [handleSaveNewSubfolder]);

    const isMarkdownFileName = (fileName: string, contentType?: string) => {
        const lower = fileName.toLowerCase();
        return lower.endsWith('.md') || lower.endsWith('.markdown') || contentType === 'text/markdown' || contentType === 'text/x-markdown';
    };

    const getUniqueMarkdownFileName = useCallback((proposedName: string) => {
        const ensureMdExt = (name: string) => name.toLowerCase().endsWith('.md') ? name : `${name}.md`;
        const sanitized = ensureMdExt(proposedName.trim() || 'Untitled.md');
        const existing = new Set(localFiles.map(f => f.fileName.toLowerCase()));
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
    }, [localFiles]);

    const handleDeleteFolder = useCallback(async () => {
        setShowContextMenu(false);
        if (folder.id) {
            setFolderToDelete(folder.id);
            setShowDeleteFolderConfirm(true);
        }
    }, [folder.id]);

    // C2-01/C6-01: a shared child folder's Delete routes through the shared
    // delete endpoint (handled in handleDeleteFolderConfirm). The ordinary
    // branch would call the DB-row folder delete with a virtual id.

    const handleDeleteFolderConfirm = async () => {
        if (folderToDelete) {
            try {
                if (insideShared && folder.relativePath && canEditShared) {
                    // Shared child folder (R-B, §9.5 P-child Delete ✔): the delete
                    // removes bytes under the shared root via the shared endpoint.
                    // The ordinary branch below would call the DB-row folder delete
                    // with a virtual id, which has no row (R3).
                    await sharedWorkingFoldersApi.deleteEntry(projectId, folder.relativePath);
                    try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                    try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
                } else if (onDeleteFolder) {
                    await onDeleteFolder(folderToDelete);
                }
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

    const handleDragOver = useCallback((e: React.DragEvent) => {
        e.preventDefault();
        e.stopPropagation();
        setDragOverFolder(folder.id || '');
    }, [folder.id]);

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
        const fileId = e.dataTransfer.getData('text/plain');
        const originFolderId = e.dataTransfer.getData('application/x-origin-folder');
        if (fileId && originFolderId !== folder.id && !disabled) {
            const isRootFolder = !folder.id || folder.relativePath === '' || level === 0;
            const resolvedId = folder.id || folders.find(f => f.relativePath === folder.relativePath)?.id;
            const destinationFolderId = isRootFolder ? undefined : resolvedId;
            onMoveFile?.(fileId, destinationFolderId);
        }
    }, [folder.id, folder.relativePath, folders, disabled, onMoveFile, level]);

    const handleFileDragStart = useCallback((e: React.DragEvent, file: ProjectContentFile) => {
        e.dataTransfer.setData('text/plain', file.id);
        e.dataTransfer.setData('application/x-origin-folder', folder.id || '');
        e.dataTransfer.effectAllowed = 'move';
        (e.currentTarget as HTMLElement).style.opacity = '0.5';
    }, [folder.id]);

    const handleFileDragEnd = useCallback((e: React.DragEvent) => {
        (e.currentTarget as HTMLElement).style.opacity = '1';
    }, []);

    const handleFileContextMenu = useCallback((e: React.MouseEvent, file: ProjectContentFile) => {
        if (disabled) return;
        window.dispatchEvent(new Event('close-context-menus'));
        registerOpenMenu(() => {
            setShowContextMenu(false);
            setShowFileContextMenu(false);
        });
        e.preventDefault();
        e.stopPropagation();
        
        // Auto-select if not already selected (for single selection case), or if not part of multi-select
        if (context) {
            const isSelected = context.multiSelect.isSelected(file.id);
            if (!isSelected) {
                context.multiSelect.setSelection([file.id]);
            }
        }
        
        setContextMenuPosition({ x: e.clientX, y: e.clientY });
        setSelectedContextFile(file);
        setShowFileContextMenu(true);
        setShowContextMenu(false);
    }, [disabled, registerOpenMenu, context]);

    const handleDeleteFileWrapper = useCallback(async () => {
        if (selectedContextFile && onDeleteFile) {
            setFileToDelete(selectedContextFile);
            setShowDeleteFileConfirm(true);
            setShowFileContextMenu(false);
        }
    }, [selectedContextFile, onDeleteFile]);

    const handleDeleteFileConfirm = async () => {
        if (fileToDelete) {
            try {
                if (filesInsideShared && fileToDelete.relativePath && canEditShared) {
                    // Shared working folder child (R-B): delete removes bytes under
                    // the shared root via the shared delete endpoint.
                    await sharedWorkingFoldersApi.deleteEntry(projectId, fileToDelete.relativePath);
                    try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                    try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
                } else if (onDeleteFile) {
                    await onDeleteFile(fileToDelete.id);
                }
            } catch (error) {
                console.error('Failed to delete file:', error);
                showActionError("Couldn't delete file", error);
            }
        }
        setShowDeleteFileConfirm(false);
        setFileToDelete(null);
    };

    const handleDeleteFileCancel = () => {
        setShowDeleteFileConfirm(false);
        setFileToDelete(null);
    };

    const handleBatchDeleteConfirm = async () => {
        if (!context) {
            setShowBatchDeleteConfirm(false);
            return;
        }
        const selectedItems = context.multiSelect.getSelectedItems();
        // C1/G5: exclude shared working folder ROOTS from batch delete — the root is
        // removed via "Remove shared folder" (project-level, R-C), never by a
        // virtual-id delete. The notebook tree already has this filter.
        const sharedRootPaths = selectedItems
            .filter(i => (i.data as FolderTreeDto).isShared)
            .map(i => (i.data as FolderTreeDto).relativePath);
        const isSharedChild = (rel: string) =>
            filesInsideShared && folder.relativePath != null &&
            (rel === folder.relativePath || rel.startsWith(folder.relativePath + '/'));
        if (filesInsideShared && canEditShared) {
            // Shared children (R-B): delete by path through the shared endpoint.
            const sharedPaths = selectedItems
                .filter(i => !(i.data as FolderTreeDto).isShared && isSharedChild((i.data as FolderTreeDto).relativePath))
                .map(i => (i.data as FolderTreeDto).relativePath);
            let failedCount = 0;
            let lastError: unknown;
            for (const p of sharedPaths) {
                try {
                    await sharedWorkingFoldersApi.deleteEntry(projectId, p);
                } catch (error) {
                    console.error('Failed to delete shared entry:', error);
                    failedCount++;
                    lastError = error;
                }
            }
            if (failedCount > 0) {
                showActionError(
                    `Couldn't delete ${failedCount} of ${sharedPaths.length} shared ${sharedPaths.length === 1 ? 'entry' : 'entries'}`,
                    lastError,
                );
            }
            if (sharedPaths.length > 0) {
                try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
            }
            context.multiSelect.clearSelection();
            setShowBatchDeleteConfirm(false);
            return;
        }
        void sharedRootPaths;
        const fileIds = selectedItems.filter(i => i.type === 'file').map(i => i.id);
        const folderIds = selectedItems
            .filter(i => i.type === 'folder' && !(i.data as FolderTreeDto).isShared)
            .map(i => i.id);
        
        if (fileIds.length > 0) {
            if (onDeleteFiles) {
                await onDeleteFiles(fileIds);
            } else if (onDeleteFile) {
                for (const id of fileIds) await onDeleteFile(id);
            }
        }
        
        if (folderIds.length > 0 && onDeleteFolder) {
            for (const id of folderIds) await onDeleteFolder(id);
        }

        context.multiSelect.clearSelection();
        setShowBatchDeleteConfirm(false);
    };

    const handleBatchDeleteCancel = () => {
        setShowBatchDeleteConfirm(false);
    };

    const openMarkdownEditor = useCallback(async () => {
        if (!selectedContextFile) return;
        if (!isMarkdownFileName(selectedContextFile.fileName, selectedContextFile.contentType)) return;
        setShowFileContextMenu(false);
        setMdEditorError(undefined);
        setMdEditorLoading(true);
        try {
            const result = (insideMount || filesInsideShared)
                ? await api.projects.getMountedContentByPath(projectId, selectedContextFile.relativePath)
                : await api.projects.getContentFileContent(projectId, selectedContextFile.id, selectedContextFile.latestVersion);
            const text = await result.blob.text();
            setMdEditorContent(text);
            setIsMdEditorOpen(true);
        } catch (err) {
            // DEF-2 (C1-01): a load failure must never be silent — the editor
            // itself only renders on success, so mdEditorError is rendered in a
            // visible alert next to the tree (see the render block below).
            setMdEditorError(err instanceof Error && err.message ? err.message : 'Failed to load markdown content.');
        } finally {
            setMdEditorLoading(false);
        }
    }, [selectedContextFile, projectId, insideMount, filesInsideShared]);

    const handleNewMarkdownFile = useCallback(async () => {
        setShowContextMenu(false);
        setMdEditorError(undefined);
        setMdEditorLoading(true);
        try {
            const finalName = getUniqueMarkdownFileName('New Markdown.md');
            const title = finalName.replace(/\.md$/i, '');
            const initialContent = `# ${title}\n\n`;
            const file = new File([initialContent], finalName, { type: 'text/markdown' });
            if ((insideShared || isSharedRoot) && folder.relativePath && canEditShared) {
                // Shared working folder (R-B): the file is created under the shared
                // root via the shared upload endpoint, never through the DB-row path.
                // R-C protects the root node itself; creating children at the root is
                // allowed (plan §9.5: New Markdown File / New Office document are ✔ at the root).
                const targetPath = `${folder.relativePath}/${finalName}`;
                await sharedWorkingFoldersApi.upload(projectId, targetPath, file);
                try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
                // C1-01: remember the shared target so Save routes back through
                // the shared upload endpoint instead of the DB-row upload path
                // (which has no row for a shared child and failed the save).
                setSharedCreatedMdPath(targetPath);
                setMdEditorContent(initialContent);
                setIsCreatingMd(false);
                setCreatingMdFolderId(undefined);
                setCreatingMdFileName('');
                setSelectedContextFile(null);
                setIsMdEditorOpen(true);
                return;
            }
            const targetFolderId = level === 0 ? undefined : folder.id;
            const results = await api.projects.uploadFiles(projectId, [file], targetFolderId);
            const created = Array.isArray(results) && results.length > 0 ? results[0] as any : null;
            const newFile: ProjectContentFile = created ? {
                id: created.id,
                fileName: created.fileName || finalName,
                path: created.relativePath || finalName,
                relativePath: created.relativePath || finalName,
                contentType: created.contentType || 'text/markdown',
                index: created.index ?? false,
                documentId: created.documentId || '',
                created: created.created || new Date().toISOString(),
                fileSize: created.fileSize ?? 0,
                folderId: created.folderId || targetFolderId,
                folderPath: created.folderPath,
                latestVersion: (created as any)?.latestVersion,
            } : {
                id: `${Date.now()}`,
                fileName: finalName,
                path: finalName,
                relativePath: finalName,
                contentType: 'text/markdown',
                index: false,
                documentId: '',
                created: new Date().toISOString(),
                fileSize: 0,
                folderId: targetFolderId,
                folderPath: undefined,
                latestVersion: undefined,
            };
            setLocalFiles(prev => {
                const exists = prev.some(f => f.fileName.toLowerCase() === newFile.fileName.toLowerCase());
                return exists ? prev : [...prev, newFile];
            });
            setCreatingMdFolderId(targetFolderId);
            setCreatingMdFileName(finalName);
            setIsCreatingMd(true);
            setMdEditorContent(initialContent);
            setIsMdEditorOpen(true);
        } catch (err) {
            setMdEditorError('Failed to create markdown file.');
        } finally {
            setMdEditorLoading(false);
        }
    }, [projectId, folder.id, level, getUniqueMarkdownFileName, insideShared, isSharedRoot, folder.relativePath, canEditShared]);

    const handleNewOfficeDocument = useCallback(async (definition: BlankOfficeDocumentDefinition) => {
        setShowContextMenu(false);
        try {
            const file = await createBlankOfficeFile(definition.kind, localFiles.map(f => f.fileName));
            if ((insideShared || isSharedRoot) && folder.relativePath && canEditShared) {
                // Shared working folder (R-B): office creation is the same shared
                // upload call as markdown (createBlankOfficeFile is client-side).
                await sharedWorkingFoldersApi.upload(projectId, `${folder.relativePath}/${file.name}`, file);
                try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
                return;
            }
            const targetFolderId = level === 0 ? undefined : folder.id;
            const results = await api.projects.uploadFiles(projectId, [file], targetFolderId);
            const created = (Array.isArray(results) && results.length > 0 ? results[0] : null) as Partial<ProjectContentFile> | null;
            try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
            if (!created?.id) return;
            const newFile: ProjectContentFile = {
                id: created.id,
                fileName: created.fileName || file.name,
                path: created.relativePath || file.name,
                relativePath: created.relativePath || file.name,
                contentType: created.contentType || definition.contentType,
                index: created.index ?? false,
                documentId: created.documentId || '',
                created: created.created || new Date().toISOString(),
                fileSize: created.fileSize ?? file.size,
                folderId: created.folderId || targetFolderId,
                folderPath: created.folderPath,
                latestVersion: created.latestVersion,
            };
            setLocalFiles(prev => prev.some(f => f.id === newFile.id) ? prev : [...prev, newFile]);
            onFileSelect?.(newFile.id);
        } catch (err) {
            console.error(`Failed to create ${definition.displayName}:`, err);
            showToast({ type: 'error', title: `Couldn't create ${definition.displayName}`, message: 'Please try again.' });
        }
    }, [localFiles, level, folder.id, projectId, onFileSelect, showToast, insideShared, isSharedRoot, folder.relativePath, canEditShared]);

    const closeMarkdownEditor = useCallback((_current?: string) => {
        setIsMdEditorOpen(false);
        setIsCreatingMd(false);
        setCreatingMdFolderId(undefined);
        setCreatingMdFileName('');
        setSharedCreatedMdPath(null);
        setMdEditorError(undefined);
    }, []);

    const saveMarkdownEditor = useCallback(async (newContent: string) => {
        setMdEditorLoading(true);
        setMdEditorError(undefined);
        try {
            if (sharedCreatedMdPath) {
                // C1-01: a shared child has no DB row — the save writes bytes
                // under the shared root through the shared upload endpoint.
                const markdownFile = new File([newContent], sharedCreatedMdPath.split('/').pop() || 'New Markdown.md', { type: 'text/markdown' });
                await sharedWorkingFoldersApi.upload(projectId, sharedCreatedMdPath, markdownFile);
                try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
            } else if ((insideMount || filesInsideShared) && !isCreatingMd && selectedContextFile) {
                await api.projects.saveMountedByPath(projectId, selectedContextFile.relativePath, newContent);
            } else {
                let folderIdForUpload: string | undefined = undefined;
                let fileNameForUpload: string = '';
                if (isCreatingMd) {
                    folderIdForUpload = creatingMdFolderId;
                    fileNameForUpload = creatingMdFileName;
                } else if (selectedContextFile) {
                    folderIdForUpload = selectedContextFile.folderId || undefined;
                    fileNameForUpload = selectedContextFile.fileName;
                } else {
                    throw new Error('No target file specified');
                }
                const markdownFile = new File([newContent], fileNameForUpload, { type: 'text/markdown' });
                const uploadResults = await api.projects.uploadFiles(projectId, [markdownFile], folderIdForUpload);
                const newVersion = uploadResults[0]?.latestVersion;
                if (newVersion !== undefined && selectedContextFile) {
                    setSelectedContextFile(prev => prev ? { ...prev, latestVersion: newVersion } : null);
                    setLocalFiles(prev => prev.map(f =>
                        f.id === selectedContextFile.id ? { ...f, latestVersion: newVersion } : f
                    ));
                    onFileContentChanged?.(selectedContextFile.id, newVersion);
                }
            }
            setIsMdEditorOpen(false);
            setIsCreatingMd(false);
            setCreatingMdFolderId(undefined);
            setCreatingMdFileName('');
            setSharedCreatedMdPath(null);
        } catch (err) {
            setMdEditorError('Failed to save markdown file.');
        } finally {
            setMdEditorLoading(false);
        }
    }, [projectId, isCreatingMd, creatingMdFolderId, creatingMdFileName, selectedContextFile, insideMount, filesInsideShared, sharedCreatedMdPath]);

    const handleDownloadSelectedFile = useCallback(async () => {
        if (!selectedContextFile) {
            setShowFileContextMenu(false);
            return;
        }
        try {
            const result = (insideMount || insideShared)
                ? await api.projects.getMountedContentByPath(projectId, selectedContextFile.relativePath)
                : await api.projects.getContentFileContent(projectId, selectedContextFile.id);
            const url = window.URL.createObjectURL(result.blob);
            const anchor = document.createElement('a');
            anchor.href = url;
            const bestName = result.fileName && result.fileName.toLowerCase() !== 'unknown' ? result.fileName : selectedContextFile.fileName;
            anchor.download = bestName;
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
    }, [selectedContextFile, projectId, insideMount, insideShared]);

    const collectFilesRecursively = useCallback((node: FolderTreeDto): ProjectContentFile[] => {
        let files = [...node.files];
        for (const sub of node.subFolders) {
            files = files.concat(collectFilesRecursively(sub));
        }
        return files;
    }, []);

    // P9-04: single-node Download at the shared working folder root (§9.5).
    // No archive endpoint exists, so the subtree's files are collected
    // recursively and downloaded one by one through the shared content
    // endpoint — the same mechanism as the multi-select Download handler.
    const handleDownloadSharedSubtree = useCallback(async () => {
        setShowContextMenu(false);
        const filesToDownload = collectFilesRecursively(folder);
        if (filesToDownload.length === 0) {
            showToast({ type: 'info', title: 'Nothing to download', message: 'The shared folder contains no files.' });
            return;
        }

        let failedCount = 0;
        let lastError: unknown;
        for (const file of filesToDownload) {
            try {
                const result = await api.projects.getMountedContentByPath(projectId, file.relativePath);
                const url = window.URL.createObjectURL(result.blob);
                const anchor = document.createElement('a');
                anchor.href = url;
                const bestName = result.fileName && result.fileName.toLowerCase() !== 'unknown' ? result.fileName : file.fileName;
                anchor.download = bestName;
                anchor.style.display = 'none';
                document.body.appendChild(anchor);
                anchor.click();
                document.body.removeChild(anchor);
                setTimeout(() => URL.revokeObjectURL(url), 1000);
                await new Promise(r => setTimeout(r, 200));
            } catch (err) {
                console.error(`Failed to download file ${file.fileName}:`, err);
                failedCount++;
                lastError = err;
            }
        }
        if (failedCount > 0) {
            showActionError(
                `Couldn't download ${failedCount} of ${filesToDownload.length} ${filesToDownload.length === 1 ? 'file' : 'files'}`,
                lastError,
            );
        }
    }, [folder, projectId, collectFilesRecursively, showToast, showActionError]);

    const handleDownloadSelectedFolders = useCallback(async () => {
        if (!context) {
            setShowContextMenu(false);
            return;
        }
        const selectedItems = context.multiSelect.getSelectedItems();
        setShowContextMenu(false);

        const filesToDownload: ProjectContentFile[] = [];
        for (const item of selectedItems) {
            if (item.type === 'folder') {
                filesToDownload.push(...collectFilesRecursively(item.data as FolderTreeDto));
            } else {
                filesToDownload.push(item.data as ProjectContentFile);
            }
        }

        if (filesToDownload.length === 0) {
            showToast({ type: 'info', title: 'Nothing to download', message: 'The selected folder(s) contain no files.' });
            return;
        }

        for (const file of filesToDownload) {
            try {
                const result = (insideMount || insideShared)
                    ? await api.projects.getMountedContentByPath(projectId, file.relativePath)
                    : await api.projects.getContentFileContent(projectId, file.id);
                const url = window.URL.createObjectURL(result.blob);
                const anchor = document.createElement('a');
                anchor.href = url;
                const bestName = result.fileName && result.fileName.toLowerCase() !== 'unknown' ? result.fileName : file.fileName;
                anchor.download = bestName;
                anchor.style.display = 'none';
                document.body.appendChild(anchor);
                anchor.click();
                document.body.removeChild(anchor);
                setTimeout(() => URL.revokeObjectURL(url), 1000);
                await new Promise(r => setTimeout(r, 200));
            } catch (err) {
                console.error(`Failed to download file ${file.fileName}:`, err);
                showToast({ type: 'error', title: 'Failed to download file', message: file.fileName });
            }
        }
    }, [context, collectFilesRecursively, insideMount, insideShared, projectId, showToast]);

    const handleCreateNotebookFromFile = useCallback(() => {
        if (selectedContextFile && onCreateNotebookFromFile) {
            onCreateNotebookFromFile(selectedContextFile.id, selectedContextFile.fileName);
            setShowFileContextMenu(false);
        }
    }, [selectedContextFile, onCreateNotebookFromFile]);

    const handleStartFileRename = useCallback(() => {
        if (selectedContextFile) {
            setEditingFileId(selectedContextFile.id);
            setEditingFileName(selectedContextFile.fileName);
            setShowFileContextMenu(false);
        }
    }, [selectedContextFile]);

    const handleSaveFileRename = useCallback(async (fileId: string) => {
        if (!editingFileId) return;
        const file = localFiles.find(f => f.id === fileId);
        if (editingFileName.trim() && file && editingFileName !== file.fileName) {
            try {
                if (insideMount) {
                    setEditingFileId(null);
                    setEditingFileName('');
                    await api.projects.renameMountedByPath(projectId, file.relativePath, editingFileName.trim());
                    try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                } else if (filesInsideShared && canEditShared) {
                    // Shared working folder child (R-B): rename is a byte-move under
                    // the shared root via the shared rename endpoint.
                    setEditingFileId(null);
                    setEditingFileName('');
                    await sharedWorkingFoldersApi.renameEntry(projectId, file.relativePath, editingFileName.trim());
                    try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
                    try { window.dispatchEvent(new Event('refresh-notebook-files')); } catch {}
                } else {
                    await onRenameFile?.(fileId, editingFileName.trim());
                    setEditingFileId(null);
                    setEditingFileName('');
                    setLocalFiles(prev => prev.map(f => f.id === fileId ? { ...f, fileName: editingFileName.trim() } : f));
                }
            } catch (error) {
                console.error('Failed to rename file:', error);
                showToast({ type: 'error', title: 'Failed to rename file', message: 'Please try again.' });
            }
        } else {
            setEditingFileId(null);
            setEditingFileName('');
        }
    }, [editingFileId, editingFileName, localFiles, onRenameFile, insideMount, filesInsideShared, canEditShared, projectId]);

    const handleCancelFileRename = useCallback(() => {
        setEditingFileId(null);
        setEditingFileName('');
    }, []);

    const handleFileRenameKeyDown = useCallback((e: React.KeyboardEvent, fileId: string) => {
        e.stopPropagation();
        if (e.key === 'Enter') {
            e.preventDefault();
            handleSaveFileRename(fileId);
        } else if (e.key === 'Escape') {
            e.preventDefault();
            handleCancelFileRename();
        }
    }, [handleSaveFileRename, handleCancelFileRename]);

    const handleToggleHomePage = useCallback(() => {
        if (!onSetHomePage || !selectedContextFile) return;
        const isHome = homePageContentFileId === selectedContextFile.id;
        onSetHomePage(isHome ? null : selectedContextFile.id);
        setShowFileContextMenu(false);
    }, [onSetHomePage, selectedContextFile, homePageContentFileId]);

    const { copyPaths } = useCopyPath();
    const handleCopyPaths = useCallback((paths: string[]) => {
        setShowContextMenu(false);
        setShowFileContextMenu(false);
        void copyPaths(paths);
    }, [copyPaths]);

    // Early return check AFTER all hooks are called
    if (searchTerm && searchTerm.trim() && !shouldShow) {
        return null;
    }

    return (
        <>
            <div className="folder-tree-item">
                <div
                    className={`group flex items-center py-0.5 px-2 text-sm cursor-pointer ${
                        (context?.multiSelect.isSelected(folder.id || '') || selectedFolderId === folder.id) ? 'bg-blue-100' : 'hover:bg-gray-100'
                    } ${selectedFolderId === folder.id ? 'text-blue-600' : ''} ${disabled ? 'opacity-50 cursor-not-allowed' : ''} ${
                        dragOverFolder === folder.id ? 'ring-2 ring-blue-400 bg-blue-50' : ''
                    }`}
                    style={{ paddingLeft: `${paddingLeft}px` }}
                    onClick={(e) => {
                        if (!disabled && !isEditing) {
                            // On mobile: single tap toggles expansion
                            // On desktop: single click selects folder
                            if (context?.isMobile) {
                                handleToggleExpand(e);
                            } else if (folder.id && context) {
                                context.multiSelect.handleClick(folder.id, e);
                                context.setFocusedId(folder.id);
                            }
                        }
                    }}
                    onDoubleClick={(e) => {
                        if (!disabled && !context?.isMobile && !isEditing) {
                            handleFolderClick();
                            handleToggleExpand(e);
                        }
                    }}
                    onContextMenu={handleContextMenu}
                    onDragOver={handleDragOver}
                    onDragLeave={handleDragLeave}
                    onDrop={handleDrop}
                    data-selected={context?.multiSelect.isSelected(folder.id || '') ? 'true' : 'false'}
                    aria-selected={context?.multiSelect.isSelected(folder.id || '') ? true : undefined}
                    {...(level === 0 ? { 'data-tour-id': 'sidebar.folder.root' } : {})}
                >
                    {hasChildren && (
                        <button onClick={handleToggleExpand} className="mr-1 text-gray-500 hover:text-gray-700" disabled={disabled}>
                            {isExpanded ? (
                                <svg className="w-3 h-3" fill="currentColor" viewBox="0 0 20 20"><path fillRule="evenodd" d="M5.293 7.293a1 1 0 011.414 0L10 10.586l3.293-3.293a1 1 0 111.414 1.414l-4 4a1 1 0 01-1.414 0l-4-4a1 1 0 010-1.414z" clipRule="evenodd" /></svg>
                            ) : (
                                <svg className="w-3 h-3" fill="currentColor" viewBox="0 0 20 20"><path fillRule="evenodd" d="M7.293 14.707a1 1 0 010-1.414L10.586 10 7.293 6.707a1 1 0 011.414-1.414l4 4a1 1 0 010 1.414l-4 4a1 1 0 01-1.414 0z" clipRule="evenodd" /></svg>
                            )}
                        </button>
                    )}
                    {!hasChildren && <div className="w-3 mr-1" />}
                    <svg className="w-4 h-4 mr-2 text-yellow-500" fill="currentColor" viewBox="0 0 20 20"><path d="M2 6a2 2 0 012-2h5l2 2h5a2 2 0 012 2v6a2 2 0 01-2 2H4a2 2 0 01-2-2V6z" /></svg>
                    {isEditing && !folder.isHostMount ? (
                        <input type="text" value={editName} onChange={(e) => setEditName(e.target.value)} onBlur={handleSaveRename} onKeyDown={handleKeyDownFolderRename} className="flex-1 px-1 py-0 text-sm border border-blue-300 rounded focus:outline-none focus:ring-1 focus:ring-blue-500" autoFocus />
                    ) : (
                        <span className="flex-1 truncate" title={folder.name}>{folder.name}</span>
                    )}
                    {folder.isHostMount && folder.mountStatus && (
                        <HostMountStateBadge
                            state={deriveHostMountDisplayState(
                                folder.mountStatus as HostFolderMountStatus,
                                folder.mountStatus === 'Active' ? 'Linked' : null,
                                null,
                                null,
                            )}
                            className="ml-2 flex-shrink-0"
                        />
                    )}
                    {isSharedRoot && (
                        <span
                            className={`ml-2 inline-flex flex-shrink-0 items-center rounded border px-1.5 py-0.5 text-[10px] font-medium leading-none ${SHARED_DISPLAY_STATE_CLASSES[deriveSharedDisplayState((folder.sharedStatus as 'Active' | 'Error' | 'Removed') ?? 'Active', 'Linked')]}`}
                            data-testid={`shared-badge-${folder.sharedFolderId}`}
                        >
                            {SHARED_DISPLAY_STATE_LABELS[deriveSharedDisplayState((folder.sharedStatus as 'Active' | 'Error' | 'Removed') ?? 'Active', 'Linked')]}
                        </span>
                    )}
                    {!disabled && (
                        <div className="opacity-0 group-hover:opacity-100 transition-opacity flex space-x-1">
                            {onCreateFolder && <button onClick={(e) => { e.stopPropagation(); handleCreateSubfolder(); }} className="p-1 text-gray-400 hover:text-blue-600" title="Create subfolder"><svg className="w-3 h-3" fill="none" stroke="currentColor" viewBox="0 0 24 24"><line x1="12" y1="5" x2="12" y2="19"></line><line x1="5" y1="12" x2="19" y2="12"></line></svg></button>}
                            {!insideShared && !isSharedRoot && onUploadToFolder && <button onClick={(e) => { e.stopPropagation(); const isRootFolder = level === 0; const resolvedId = folder.id || folders.find(f => f.relativePath === folder.relativePath)?.id; onUploadToFolder(isRootFolder ? undefined : resolvedId); }} className="p-1 text-gray-400 hover:text-green-600" title="Upload to this folder"><svg className="w-3 h-3" fill="none" stroke="currentColor" viewBox="0 0 24 24"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"></path><polyline points="17 8 12 3 7 8"></polyline><line x1="12" y1="3" x2="12" y2="15"></line></svg></button>}
                            {(insideShared || isSharedRoot) && canEditShared && onUploadSharedToPath && folder.relativePath && <button onClick={(e) => { e.stopPropagation(); onUploadSharedToPath(folder.relativePath!); }} className="p-1 text-gray-400 hover:text-green-600" title="Upload to this shared folder"><svg className="w-3 h-3" fill="none" stroke="currentColor" viewBox="0 0 24 24"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"></path><polyline points="17 8 12 3 7 8"></polyline><line x1="12" y1="3" x2="12" y2="15"></line></svg></button>}
                        </div>
                    )}
                </div>

                {isExpanded && (hasChildren || isCreatingSubfolder) && (
                    <div className="folder-children">
                        {[...filteredSubFolders].sort((a, b) => a.name.localeCompare(b.name)).map((subFolder) => (
                            <FolderNode
                                key={subFolder.id || subFolder.relativePath}
                                folder={subFolder}
                                level={level + 1}
                                folders={folders}
                                projectId={projectId}
                                selectedFileId={selectedFileId}
                                selectedFolderId={selectedFolderId}
                                onFileSelect={onFileSelect}
                                onFolderSelect={onFolderSelect}
                                onCreateFolder={onCreateFolder}
                                resolveProjectFilePath={resolveProjectFilePath}
                                onRenameFolder={onRenameFolder}
                                onDeleteFolder={onDeleteFolder}
                                onMoveFile={onMoveFile}
                                onUploadToFolder={onUploadToFolder}
                                onDeleteFile={onDeleteFile}
                                onDeleteFiles={onDeleteFiles}
                                onRenameFile={onRenameFile}
                                onCreateNotebookFromFile={onCreateNotebookFromFile}
                                onCreateNotebookFromFiles={onCreateNotebookFromFiles}
                                homePageContentFileId={homePageContentFileId}
                                onSetHomePage={onSetHomePage}
                                disabled={disabled}
                                registerOpenMenu={registerOpenMenu}
                                searchTerm={searchTerm}
                                onFileContentChanged={onFileContentChanged}
                                isAdmin={isAdmin}
                                onMapHostFolder={onMapHostFolder}
                                onRemoveMappedFolder={onRemoveMappedFolder}
                                onShowApplyCommand={onShowApplyCommand}
                                onShowRemoveCommand={onShowRemoveCommand}
                                onCheckMappedFolders={onCheckMappedFolders}
                                canEditShared={canEditShared}
                                onOpenSharedFolders={onOpenSharedFolders}
                                onRenameSharedFolder={onRenameSharedFolder}
                                onRemoveSharedFolder={onRemoveSharedFolder}
                                onCheckSharedFolders={onCheckSharedFolders}
                                onUploadSharedToPath={onUploadSharedToPath}
                                parentInsideMount={insideMount}
                                parentInsideShared={isSharedRoot || parentInsideShared}
                            />
                        ))}
                        {isCreatingSubfolder && !disabled && (
                            <div className="flex items-center py-0.5 px-2 text-sm" style={{ paddingLeft: `${paddingLeft + 20}px` }}>
                                <svg className="w-4 h-4 mr-2 text-yellow-500" fill="currentColor" viewBox="0 0 20 20"><path d="M2 6a2 2 0 012-2h5l2 2h5a2 2 0 012 2v6a2 2 0 01-2 2H4a2 2 0 01-2-2V6z" /></svg>
                                <input type="text" value={newSubfolderName} onChange={(e) => setNewSubfolderName(e.target.value)} onBlur={handleSaveNewSubfolder} onKeyDown={handleKeyDownNewSubfolder} className="flex-1 px-1 py-0 text-sm border border-blue-300 rounded focus:outline-none focus:ring-1 focus:ring-blue-500" autoFocus />
                            </div>
                        )}
                        {[...filteredFiles].sort((a, b) => a.fileName.localeCompare(b.fileName)).map(file => (
                            <ProjectFileItem
                                key={file.id}
                                file={file}
                                paddingLeft={paddingLeft}
                                disabled={disabled}
                                selectedFileId={selectedFileId}
                                editingFileId={editingFileId}
                                editingFileName={editingFileName}
                                onFileSelect={onFileSelect}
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

            {showContextMenu && !disabled && createPortal(
                <div ref={menuRef} className="fixed bg-white shadow-lg rounded-lg py-1 z-[9999]" style={{ top: contextMenuPosition.y, left: contextMenuPosition.x }} data-tour-id="folder.context-menu" onClick={(e) => e.stopPropagation()} onFocus={(e) => e.stopPropagation()}>
                    {context?.multiSelect.selectedCount && context.multiSelect.selectedCount > 1 ? (
                        <>
                            <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={handleDownloadSelectedFolders}>
                                Download {context.multiSelect.selectedCount} Items
                            </button>
                            <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => {
                                if (!context) return;
                                handleCopyPaths(context.multiSelect.getSelectedItems().map(i => i.data.relativePath));
                            }}>
                                Copy {context.multiSelect.selectedCount} Paths
                            </button>
                            {!insideMount && (onDeleteFolder || onDeleteFile) && (
                                <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100 text-red-600" onClick={() => {
                                    setShowContextMenu(false);
                                    setShowBatchDeleteConfirm(true);
                                }}>
                                    Delete {context.multiSelect.selectedCount} Items
                                </button>
                            )}
                        </>
                    ) : isSharedRoot ? (
                        <>
                            {/* Shared working folder root (R-C): project-level lifecycle only.
                                Rename/Remove/Check live here; the root is never deleted, moved,
                                or renamed from inside a notebook. */}
                            {canEditShared && onRenameSharedFolder && folder.sharedFolderId && (
                                <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-menu-rename" onClick={() => { setShowContextMenu(false); onRenameSharedFolder(folder.sharedFolderId!); }}>Rename shared folder</button>
                            )}
                            {canEditShared && onRemoveSharedFolder && folder.sharedFolderId && (
                                <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100 text-red-600" data-testid="shared-menu-remove" onClick={() => { setShowContextMenu(false); onRemoveSharedFolder(folder.sharedFolderId!); }}>Remove shared folder</button>
                            )}
                            {canEditShared && onCheckSharedFolders && (
                                <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-menu-check" onClick={() => { setShowContextMenu(false); onCheckSharedFolders(); }}>Check shared folders</button>
                            )}
                            {onOpenSharedFolders && (
                                <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-menu-manage" onClick={() => { setShowContextMenu(false); onOpenSharedFolders(); }}>Manage shared folders…</button>
                            )}
                            {/* Child-creating operations at the shared root (plan §9.5): R-C
                                protects the root from rename/move/delete of itself; creating
                                children at the root works via the shared endpoints and is
                                therefore not hidden (standing ruling). */}
                            {canEditShared && folder.relativePath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-root-menu-new-markdown" onClick={handleNewMarkdownFile}>New Markdown File</button>}
                            {canEditShared && folder.relativePath && officeDocsAvailable && BLANK_OFFICE_DOCUMENTS.map(definition => (
                                <button key={definition.kind} className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid={`shared-root-menu-office-${definition.kind}`} onClick={() => { void handleNewOfficeDocument(definition); }}>{definition.menuLabel}</button>
                            ))}
                            {canEditShared && folder.relativePath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-root-menu-create-subfolder" onClick={handleCreateSubfolder}>Create Subfolder</button>}
                            {canEditShared && folder.relativePath && onUploadSharedToPath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-root-menu-upload" onClick={() => { setShowContextMenu(false); onUploadSharedToPath!(folder.relativePath!); }}>Upload Files</button>}
                            {/* P9-04 / §9.5: single-node Download at the shared root.
                                There is no archive endpoint, so the download collects
                                the root's files recursively and downloads each through
                                the mounted/shared content endpoint (same mechanism as
                                the multi-select Download). */}
                            <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-root-menu-download" onClick={() => { void handleDownloadSharedSubtree(); }}>Download</button>
                            {folder.relativePath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => handleCopyPaths([folder.relativePath])}>Copy path</button>}
                        </>
                    ) : folder.isHostMount && folder.mountId ? (
                        <>
                            {onRemoveMappedFolder && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100 text-red-600" onClick={() => { setShowContextMenu(false); onRemoveMappedFolder(folder.mountId!); }}>Remove mapped folder</button>}
                            {onShowApplyCommand && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => { setShowContextMenu(false); onShowApplyCommand(folder.mountId!); }}>Show apply command</button>}
                            {onShowRemoveCommand && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => { setShowContextMenu(false); onShowRemoveCommand(folder.mountId!); }}>Show remove command</button>}
                            {onCheckMappedFolders && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => { setShowContextMenu(false); onCheckMappedFolders(folder.mountId!); }}>Check mapped folders</button>}
                            {folder.relativePath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => handleCopyPaths([folder.relativePath])}>Copy path</button>}
                        </>
                    ) : folder.isLinked && !insideShared ? (
                        <>
                            <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={handleStartRename}>Rename</button>
                            {folder.relativePath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => handleCopyPaths([folder.relativePath])}>Copy path</button>}
                        </>
                    ) : (
                        <>
                            <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={handleNewMarkdownFile}>New Markdown File</button>
                            {officeDocsAvailable && !insideMount && BLANK_OFFICE_DOCUMENTS.map(definition => (
                                <button key={definition.kind} className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => { void handleNewOfficeDocument(definition); }}>{definition.menuLabel}</button>
                            ))}
                            {onRenameFolder && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={handleStartRename}>Rename</button>}
                            {onCreateFolder && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={handleCreateSubfolder}>Create Subfolder</button>}
                            {insideShared ? (
                                canEditShared && onUploadSharedToPath && folder.relativePath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-menu-upload" onClick={() => { setShowContextMenu(false); onUploadSharedToPath!(folder.relativePath!); }}>Upload Files</button>
                            ) : (
                                onUploadToFolder && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => { setShowContextMenu(false); const isRootFolder = level === 0; const targetFolderId = isRootFolder ? undefined : folder.id; onUploadToFolder?.(targetFolderId); }}>Upload Files</button>
                            )}
                            {canEditShared && level === 0 && onNewSharedFolder && (
                                <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="shared-menu-new" onClick={() => { setShowContextMenu(false); onNewSharedFolder(); }}>New shared working folder</button>
                            )}
                            {isAdmin && level === 0 && onMapHostFolder && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="host-mount-menu-map" onClick={() => { setShowContextMenu(false); onMapHostFolder(); }}>Map host folder here</button>}
                            {isAdmin && level === 0 && onCheckMappedFolders && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="host-mount-menu-check" onClick={() => { setShowContextMenu(false); onCheckMappedFolders(''); }}>Check mapped folders</button>}
                            {folder.relativePath && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" onClick={() => handleCopyPaths([folder.relativePath])}>Copy path</button>}
                            {context?.fileClipboard && !insideMount && <button className="block w-full text-left px-4 py-2 text-sm hover:bg-gray-100" data-testid="folder-menu-paste" onClick={() => { if (context?.onClipboardPasteInto) { void context.onClipboardPasteInto(level === 0 ? undefined : folder.id); } setShowContextMenu(false); }}>Paste into this folder</button>}
                            {folder.id && onDeleteFolder && <button className={`block w-full text-left px-4 py-2 text-sm hover:bg-gray-100 ${hasChildren ? 'opacity-50 cursor-not-allowed' : 'text-red-600'}`} onClick={hasChildren ? undefined : handleDeleteFolder} disabled={hasChildren}>Delete</button>}
                        </>
                    )}
                </div>,
                document.body
            )}

            {showFileContextMenu && !disabled && createPortal(
                <div ref={menuRef} data-tour-id="file.context-menu" className="fixed bg-white border border-gray-300 rounded-md shadow-lg py-1 z-[9999] min-w-[160px]" style={{ top: contextMenuPosition.y, left: contextMenuPosition.x }} onClick={(e) => e.stopPropagation()} onFocus={(e) => e.stopPropagation()}>
                    {context?.multiSelect.selectedCount && context.multiSelect.selectedCount > 1 ? (
                        <>
                            {/* Multi-select context menu */}
                            {!insideMount && !insideShared && onCreateNotebookFromFiles && (
                                <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => {
                                    if (!context) return;
                                    const selectedItems = context.multiSelect.getSelectedItems();
                                    const files = selectedItems.filter(i => i.type === 'file').map(i => ({ id: i.id, fileName: (i.data as ProjectContentFile).fileName }));

                                    if (files.length > 0) {
                                        onCreateNotebookFromFiles(files);
                                    }
                                    setShowFileContextMenu(false);
                                }}>
                                    Create Notebook from {context.multiSelect.selectedCount} Files
                                </button>
                            )}
                            <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={async () => {
                                if (!context) return;
                                const selectedItems = context.multiSelect.getSelectedItems();
                                setShowFileContextMenu(false);

                                let failedCount = 0;
                                let attemptedCount = 0;
                                let lastError: unknown;
                                for (const item of selectedItems) {
                                    if (item.type === 'file') {
                                        attemptedCount++;
                                        const file = item.data as ProjectContentFile;
                                        try {
                                            const result = (insideMount || insideShared)
                                                ? await api.projects.getMountedContentByPath(projectId, file.relativePath)
                                                : await api.projects.getContentFileContent(projectId, file.id);
                                            const url = window.URL.createObjectURL(result.blob);
                                            const anchor = document.createElement('a');
                                            anchor.href = url;
                                            const bestName = result.fileName && result.fileName.toLowerCase() !== 'unknown' ? result.fileName : file.fileName;
                                            anchor.download = bestName;
                                            anchor.style.display = 'none';
                                            document.body.appendChild(anchor);
                                            anchor.click();
                                            document.body.removeChild(anchor);
                                            setTimeout(() => URL.revokeObjectURL(url), 1000);
                                            await new Promise(r => setTimeout(r, 200));
                                        } catch (err) {
                                            console.error(`Failed to download file ${file.fileName}:`, err);
                                            failedCount++;
                                            lastError = err;
                                        }
                                    }
                                }
                                if (failedCount > 0) {
                                    showActionError(
                                        `Couldn't download ${failedCount} of ${attemptedCount} ${attemptedCount === 1 ? 'file' : 'files'}`,
                                        lastError,
                                    );
                                }
                            }}>
                                Download {context.multiSelect.selectedCount} Items
                            </button>
                            <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => {
                                if (!context) return;
                                handleCopyPaths(context.multiSelect.getSelectedItems().map(i => i.data.relativePath));
                            }}>
                                Copy {context.multiSelect.selectedCount} Paths
                            </button>
                            {canEditShared && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="multi-file-menu-cut" onClick={() => { if (context?.onClipboardCutCopy) { const files = context.multiSelect.getSelectedItems().filter(i => i.type === 'file').map(i => ({ id: i.id, relativePath: (i.data as ProjectContentFile).relativePath })); context.onClipboardCutCopy(files, 'cut'); } setShowFileContextMenu(false); }}>Cut {context.multiSelect.selectedCount} Files</button>}
                            {canEditShared && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="multi-file-menu-copy" onClick={() => { if (context?.onClipboardCutCopy) { const files = context.multiSelect.getSelectedItems().filter(i => i.type === 'file').map(i => ({ id: i.id, relativePath: (i.data as ProjectContentFile).relativePath })); context.onClipboardCutCopy(files, 'copy'); } setShowFileContextMenu(false); }}>Copy {context.multiSelect.selectedCount} Files</button>}
                            {canEditShared && context?.fileClipboard && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="multi-file-menu-paste" onClick={() => { if (context?.onClipboardPasteInto) { void context.onClipboardPasteInto(folder.id && folder.relativePath !== '' ? folder.id : undefined); } setShowFileContextMenu(false); }}>Paste into this folder</button>}
                            {!insideMount && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap text-red-600" onClick={() => {
                                setShowFileContextMenu(false);
                                setShowBatchDeleteConfirm(true);
                            }}>
                                Delete {context.multiSelect.selectedCount} Items
                            </button>}
                        </>
                    ) : (insideMount || filesInsideShared) ? (
                        <>
                            {selectedContextFile && isMarkdownFileName(selectedContextFile.fileName, selectedContextFile.contentType) && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={openMarkdownEditor}>Edit</button>}
                            {onFileSelect && selectedContextFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => { onFileSelect(selectedContextFile.id); setShowFileContextMenu(false); }}>Preview</button>}
                            <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleStartFileRename}>Rename</button>
                            <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleDownloadSelectedFile}>Download</button>
                            {selectedContextFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => handleCopyPaths([selectedContextFile.relativePath])}>Copy path</button>}
                            {canEditShared && selectedContextFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="file-menu-cut" onClick={() => { if (selectedContextFile && context?.onClipboardCutCopy) { context.onClipboardCutCopy([{ id: selectedContextFile.id, relativePath: selectedContextFile.relativePath }], 'cut'); } setShowFileContextMenu(false); }}>Cut</button>}
                            {canEditShared && selectedContextFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="file-menu-copy" onClick={() => { if (selectedContextFile && context?.onClipboardCutCopy) { context.onClipboardCutCopy([{ id: selectedContextFile.id, relativePath: selectedContextFile.relativePath }], 'copy'); } setShowFileContextMenu(false); }}>Copy</button>}
                            {canEditShared && context?.fileClipboard && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="file-menu-paste" onClick={() => { if (context?.onClipboardPasteInto) { void context.onClipboardPasteInto(folder.id && folder.relativePath !== '' ? folder.id : undefined); } setShowFileContextMenu(false); }}>Paste</button>}
                            {filesInsideShared && canEditShared && onDeleteFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap text-red-600" onClick={handleDeleteFileWrapper} data-testid="shared-file-delete">Delete</button>}
                        </>
                    ) : (
                        <>
                            {selectedContextFile && isMarkdownFileName(selectedContextFile.fileName, selectedContextFile.contentType) && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={openMarkdownEditor}>Edit</button>}
                            {onCreateNotebookFromFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleCreateNotebookFromFile}>Create Notebook from File</button>}
                            {onSetHomePage && selectedContextFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleToggleHomePage}>{homePageContentFileId === selectedContextFile.id ? 'Clear as Home Page' : 'Set Project Home Page'}</button>}
                            {onRenameFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleStartFileRename}>Rename</button>}
                            <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={handleDownloadSelectedFile}>Download</button>
                            {selectedContextFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" onClick={() => handleCopyPaths([selectedContextFile.relativePath])}>Copy path</button>}
                            {canEditShared && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="file-menu-cut" onClick={() => { if (selectedContextFile && context?.onClipboardCutCopy) { context.onClipboardCutCopy([{ id: selectedContextFile.id, relativePath: selectedContextFile.relativePath }], 'cut'); } setShowFileContextMenu(false); }}>Cut</button>}
                            {canEditShared && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="file-menu-copy" onClick={() => { if (selectedContextFile && context?.onClipboardCutCopy) { context.onClipboardCutCopy([{ id: selectedContextFile.id, relativePath: selectedContextFile.relativePath }], 'copy'); } setShowFileContextMenu(false); }}>Copy</button>}
                            {canEditShared && context?.fileClipboard && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap" data-testid="file-menu-paste" onClick={() => { if (context?.onClipboardPasteInto) { void context.onClipboardPasteInto(folder.id && folder.relativePath !== '' ? folder.id : undefined); } setShowFileContextMenu(false); }}>Paste</button>}
                            {onDeleteFile && <button className="block w-full text-left px-4 py-1.5 text-sm hover:bg-gray-100 cursor-pointer whitespace-nowrap text-red-600" onClick={handleDeleteFileWrapper}>Delete</button>}
                        </>
                    )}
                </div>,
                document.body
            )}

            {mdEditorError && (
                <div
                    className="fixed bottom-4 right-4 z-[10001] max-w-sm rounded-lg border border-red-200 bg-red-50 p-4 shadow-lg"
                    role="alert"
                    data-testid="md-editor-error"
                >
                    <p className="text-sm font-medium text-red-800">{mdEditorError}</p>
                    <button
                        type="button"
                        className="mt-2 text-xs text-red-600 underline"
                        onClick={() => setMdEditorError(undefined)}
                    >
                        Dismiss
                    </button>
                </div>
            )}
            {isMdEditorOpen && <FullScreenEditor content={mdEditorContent} onSave={saveMarkdownEditor} onCancel={closeMarkdownEditor} mode={'edit'} title={selectedContextFile?.fileName ? `Edit File: ${selectedContextFile.fileName}` : creatingMdFileName ? `Create File: ${creatingMdFileName}` : 'Edit File'} placeholder={selectedContextFile?.fileName || creatingMdFileName || 'Markdown'} submitLabel={'Save'} isLoading={mdEditorLoading} error={mdEditorError} projectId={projectId} notebookId={undefined} resolveProjectFilePath={resolveProjectFilePath} />}
            <ConfirmationDialog isOpen={showDeleteFolderConfirm} onClose={handleDeleteFolderCancel} onConfirm={handleDeleteFolderConfirm} title="Confirm Deletion" message={`Are you sure you want to delete the folder "${folder.name}"? This action cannot be undone.`} confirmText="Delete" cancelText="Cancel" />
            <ConfirmationDialog isOpen={showDeleteFileConfirm} onClose={handleDeleteFileCancel} onConfirm={handleDeleteFileConfirm} title="Confirm Deletion" message={`Are you sure you want to delete "${selectedContextFile?.fileName}"? This action cannot be undone.`} confirmText="Delete" cancelText="Cancel" />
            <ConfirmationDialog isOpen={showBatchDeleteConfirm} onClose={handleBatchDeleteCancel} onConfirm={handleBatchDeleteConfirm} title="Confirm Deletion" message={`Are you sure you want to delete ${context?.multiSelect.selectedCount || 0} item${(context?.multiSelect.selectedCount || 0) > 1 ? 's' : ''}? This action cannot be undone.`} confirmText="Delete" cancelText="Cancel" />
        </>
    );
};

export const FolderTree: React.FC<FolderTreeProps> = ({
    folderTree,
    folders,
    projectId,
    selectedFileId,
    selectedFolderId,
    onFileSelect,
    onFolderSelect,
    onCreateFolder,
    onRenameFolder,
    onDeleteFolder,
    onMoveFile,
    onUploadToFolder,
    onDeleteFile,
    onDeleteFiles,
    onRenameFile,
    onCreateNotebookFromFile,
    onCreateNotebookFromFiles,
    resolveProjectFilePath,
    homePageContentFileId,
    onSetHomePage,
    disabled = false,
    searchTerm,
    onFileContentChanged,
    isAdmin,
    onMapHostFolder,
    onRemoveMappedFolder,
    onShowApplyCommand,
    onShowRemoveCommand,
    onCheckMappedFolders,
    canEditShared,
    onOpenSharedFolders,
    onNewSharedFolder,
    onRenameSharedFolder,
    onRemoveSharedFolder,
    onCheckSharedFolders,
    onUploadSharedToPath,
    activeSection,
    onSectionActivate
}) => {
    // Shared state
    const [expandedIds, setExpandedIds] = useState<Set<string>>(new Set(['ROOT']));
    const [listingCompletePaths, setListingCompletePaths] = useState<Set<string>>(() => new Set());
    const [workingTree, setWorkingTree] = useState<FolderTreeDto | null>(null);
    const listingInFlightRef = useRef<Set<string>>(new Set());
    const { showToast } = useToast();

    useEffect(() => {
      setListingCompletePaths(new Set());
      setWorkingTree(null);
      listingInFlightRef.current.clear();
    }, [projectId]);

    useEffect(() => {
      if (!folderTree) {
        setWorkingTree(null);
        return;
      }
      setWorkingTree((prev) => graftLazyMountBranchesProject(folderTree, prev, listingCompletePaths));
    }, [folderTree, listingCompletePaths]);

    const loadHostMountListing = useCallback(async (relativePath: string) => {
      if (!projectId || !relativePath) return;
      if (listingCompletePaths.has(relativePath)) return;
      if (listingInFlightRef.current.has(relativePath)) return;
      listingInFlightRef.current.add(relativePath);
      try {
        const listing = await api.projects.folders.listHostMountLevel(projectId, relativePath);
        setWorkingTree((prev) => {
          const base = prev ?? folderTree;
          if (!base) return prev;
          return mergeHostMountListingIntoProjectTree(base, listing);
        });
        setListingCompletePaths((prev) => {
          const next = new Set(prev);
          next.add(relativePath);
          return next;
        });
      } catch (error) {
        console.error('Failed to lazy-load project host mount listing', error);
        showToast({ type: 'error', title: 'Failed to load mapped folder contents', message: 'Please try again.' });
      } finally {
        listingInFlightRef.current.delete(relativePath);
      }
    }, [projectId, listingCompletePaths, folderTree, showToast]);

    const effectiveFolderTree = workingTree ?? folderTree;
    
    // Initialize expandedIds with root folder ID if present
    useEffect(() => {
        if (effectiveFolderTree?.id) {
            setExpandedIds(prev => new Set(prev).add(effectiveFolderTree.id || 'ROOT'));
        }
    }, [effectiveFolderTree?.id]);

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

    // Helper to get visible items (folders AND files) for navigation and multi-select
    const getVisibleItems = useCallback((node: FolderTreeDto): TreeItem[] => {
        let results: TreeItem[] = [];
        
        const hasMatchingDescendants = (n: FolderTreeDto, term: string): boolean => {
             const lower = term.toLowerCase();
             if (n.files.some(f => f.fileName.toLowerCase().includes(lower))) return true;
             return n.subFolders.some(sub => sub.name.toLowerCase().includes(lower) || hasMatchingDescendants(sub, term));
        };
        
        const processNode = (n: FolderTreeDto) => {
            const showMe = !searchTerm?.trim() || n.name.toLowerCase().includes(searchTerm.toLowerCase()) || hasMatchingDescendants(n, searchTerm);
            if (!showMe) return;

            // Add the folder itself (except root if we don't want it selectable/navigable, but typically root is not in the list passed to processNode if we start inside? 
            // Actually recursion usually starts with children. But here we passed root. 
            // The root folder is usually a container. 
            // Let's check FolderNode rendering. It renders "FolderNode" for root.
            // But we usually want to navigate *inside* the tree.
            // If n is root, we usually don't select it.
            // Let's assume root is handled separately or we filter it.
            if (n.id && n.id !== 'ROOT' && n.id !== effectiveFolderTree?.id) { 
                 results.push({ type: 'folder', data: n, id: n.id });
            }

            if (expandedIds.has(n.id || 'ROOT')) {
                // Process subfolders
                [...n.subFolders]
                    .sort((a, b) => a.name.localeCompare(b.name))
                    .forEach(sub => processNode(sub));
                // Process files
                [...n.files]
                    .sort((a, b) => a.fileName.localeCompare(b.fileName))
                    .forEach(f => {
                        if (!searchTerm?.trim() || f.fileName.toLowerCase().includes(searchTerm.toLowerCase())) {
                            results.push({ type: 'file', data: f, id: f.id });
                        }
                    });
            }
        };
        
        // Start processing from root's children, or root itself? 
        // FolderNode implementation renders root folder content.
        // We probably want items *inside* the root.
        if (node) {
             if (expandedIds.has(node.id || 'ROOT')) {
                [...node.subFolders]
                    .sort((a, b) => a.name.localeCompare(b.name))
                    .forEach(sub => processNode(sub));
                [...node.files]
                    .sort((a, b) => a.fileName.localeCompare(b.fileName))
                    .forEach(f => {
                        if (!searchTerm?.trim() || f.fileName.toLowerCase().includes(searchTerm.toLowerCase())) {
                            results.push({ type: 'file', data: f, id: f.id });
                        }
                    });
             }
        }
        return results;
    }, [expandedIds, searchTerm, effectiveFolderTree?.id]);

    const visibleItems = useMemo(() => effectiveFolderTree ? getVisibleItems(effectiveFolderTree) : [], [effectiveFolderTree, getVisibleItems]);

    // Selection hooks
    const multiSelect = useMultiSelect<TreeItem>({
        items: visibleItems,
        getId: item => item.id,
        onSelectionChange: (ids) => {
            if (ids.size > 0 && onSectionActivate) {
                onSectionActivate('contentFiles');
            }
        }
    });

    const listNav = useListKeyboardNavigation<TreeItem>({
        items: visibleItems,
        getId: item => item.id,
        onNavigate: (id) => {
            const item = visibleItems.find(i => i.id === id);
            if (item?.type === 'file') {
                onFileSelect?.(id);
            } else if (item?.type === 'folder') {
                toggleExpansion(id);
                onFolderSelect?.(id);
            }
        },
        onSelectionChange: (id, shift) => {
            multiSelect.handleClick(id, { shiftKey: shift, ctrlKey: false } as any);
            onSectionActivate?.('contentFiles');
        }
    });

    // Clear selection if not active
    useEffect(() => {
        if (activeSection !== 'contentFiles') {
            multiSelect.clearSelection();
            listNav.setFocusedId(null);
        }
    }, [activeSection, multiSelect, listNav]);
    // ---- Cut / copy / paste (in-app clipboard, files only) ----
    const { clipboard: fileClipboard, setClipboard: setFileClipboard } = useFileClipboard();

    // Collect every file in the tree, classified by domain: 'db' (content-file
    // rows), 'shared' (children of a shared working folder root) or 'mount'
    // (children of a host-mount root). Standing ruling: no file is excluded
    // from cut/copy/paste; the domain only selects the routing.
    const collectTreeFiles = useCallback((node: FolderTreeDto, insideSharedParent = false, insideMountParent = false): { id: string; relativePath: string; fileName: string; domain: 'db' | 'shared' | 'mount' }[] => {
        const insideShared = insideSharedParent || !!node.isShared;
        // The server tree flags mount roots (isHostMount) and their linked
        // children (isLinked); shared roots take precedence for domain routing.
        const insideMount = insideMountParent || !!node.isHostMount || !!node.isLinked;
        const domain: 'db' | 'shared' | 'mount' = insideShared ? 'shared' : insideMount ? 'mount' : 'db';
        let files = node.files.map(f => ({ id: f.id, relativePath: f.relativePath, fileName: f.fileName, domain }));
        for (const sub of node.subFolders) {
            files = files.concat(collectTreeFiles(sub, insideShared, insideMount || !!sub.isHostMount || !!sub.isLinked));
        }
        return files;
    }, []);

    // Resolve the paste destination: the focused folder when focus is on a
    // folder node, otherwise the project root. Mirrors the drop-target
    // resolution used by drag-and-drop (folder.id, falling back to a lookup
    // through the folders list; root => undefined).
    const resolvePasteDestinationFolderId = useCallback((): string | undefined => {
        const focusedId = listNav.focusedId;
        if (!focusedId || !effectiveFolderTree) return undefined;
        const findFolder = (node: FolderTreeDto): FolderTreeDto | null => {
            if (node.id === focusedId) return node;
            for (const sub of node.subFolders) {
                const found = findFolder(sub);
                if (found) return found;
            }
            return null;
        };
        const target = findFolder(effectiveFolderTree);
        if (!target) return undefined;
        const isRoot = !target.id || target.relativePath === '' || target.id === effectiveFolderTree.id;
        if (isRoot) return undefined;
        return target.id || folders.find(f => f.relativePath === target.relativePath)?.id;
    }, [listNav.focusedId, effectiveFolderTree, folders]);

    const onClipboardCutCopy = useCallback((files: { id: string; relativePath: string }[], mode: 'cut' | 'copy') => {
        if (files.length === 0) return;
        setFileClipboard({ kind: 'project', paths: files.map(f => f.relativePath), mode });
        showToast({
            type: 'info',
            title: mode === 'cut' ? 'Cut' : 'Copied',
            message: files.length === 1 ? files[0].relativePath : `${files.length} files`,
            duration: 2500,
        });
    }, [setFileClipboard, showToast]);

    // Find the shared-root-relative prefix for a paste destination: if the
    // destination folder (or an ancestor) is inside a shared working folder,
    // the upload path must stay under that root.
    const findSharedRootPathForPaste = useCallback((destinationFolderId: string | undefined): string | undefined => {
        if (!effectiveFolderTree) return undefined;
        const walk = (node: FolderTreeDto, prefix: string | undefined): string | undefined => {
            const nodePrefix = node.isShared ? node.relativePath : prefix;
            if (destinationFolderId && node.id === destinationFolderId) return nodePrefix;
            for (const sub of node.subFolders) {
                const found = walk(sub, nodePrefix);
                if (found !== undefined) return found;
            }
            return undefined;
        };
        return walk(effectiveFolderTree, undefined);
    }, [effectiveFolderTree]);

    const onClipboardPasteInto = useCallback(async (destinationFolderId: string | undefined) => {
        if (!fileClipboard || fileClipboard.kind !== 'project' || !effectiveFolderTree) return;
        const allFiles = collectTreeFiles(effectiveFolderTree);
        // Resolve the destination from the TREE (virtual shared/mount nodes are
        // not in the folders prop); fall back to the folders list.
        const findFolderNode = (node: FolderTreeDto): FolderTreeDto | undefined => {
            if (node.id === destinationFolderId) return node;
            for (const sub of node.subFolders) {
                const found = findFolderNode(sub);
                if (found) return found;
            }
            return undefined;
        };
        const destinationNode = destinationFolderId ? findFolderNode(effectiveFolderTree) : undefined;
        const destinationFolder = destinationNode ?? folders.find(f => f.id === destinationFolderId);
        // Domain classification (db | shared | mount) lives with the file in the
        // tree; the SERVER owns every copy/move operation for all domains. The
        // client resolves the destination path and calls the server endpoint.
        const destIsShared = destinationFolder ? findSharedRootPathForPaste(destinationFolderId) !== undefined : false;
        const destPath = destinationFolder?.relativePath || '';
        let ok = 0;
        const failures: string[] = [];
        for (const relativePath of fileClipboard.paths) {
            const file = allFiles.find(f => f.relativePath === relativePath);
            if (!file) {
                failures.push(relativePath);
                continue;
            }
            try {
                const targetPath = destPath ? `${destPath}/${file.fileName}` : file.fileName;
                if (fileClipboard.mode === 'copy') {
                    await api.projects.clipboardCopy(projectId, relativePath, file.domain, targetPath, destIsShared);
                } else {
                    await api.projects.clipboardMove(projectId, relativePath, file.domain, targetPath, destIsShared);
                }
                ok += 1;
            } catch (error) {
                console.error('Failed to paste file:', error);
                failures.push(relativePath);
            }
        }
        if (fileClipboard.mode === 'cut') {
            setFileClipboard(null);
        }
        try { window.dispatchEvent(new Event('refresh-project-files')); } catch {}
        if (ok > 0) {
            showToast({
                type: failures.length > 0 ? 'warning' : 'success',
                title: failures.length > 0 ? 'Paste completed with errors' : (fileClipboard.mode === 'cut' ? 'Moved' : 'Pasted'),
                message: destinationFolder?.relativePath || 'Project root',
                duration: 3000,
            });
        } else if (failures.length > 0) {
            showToast({ type: 'error', title: 'Paste failed', message: failures.join(', '), duration: 5000 });
        }
    }, [fileClipboard, effectiveFolderTree, folders, projectId, setFileClipboard, showToast, collectTreeFiles, findSharedRootPathForPaste]);

    const [showBatchDeleteConfirm, setShowBatchDeleteConfirm] = useState(false);

    const performBatchDelete = useCallback(async () => {
        if (multiSelect.selectedCount === 0) return;
        
        const selectedItems = multiSelect.getSelectedItems();
        const fileIds = selectedItems.filter(i => i.type === 'file').map(i => i.id);
        const folderIds = selectedItems.filter(i => i.type === 'folder').map(i => i.id);

        // Prioritize batch file delete
        if (fileIds.length > 0) {
            if (onDeleteFiles) {
                await onDeleteFiles(fileIds);
            } else if (onDeleteFile) {
                for (const id of fileIds) await onDeleteFile(id);
            }
        }

        // Serial folder delete (batch not supported usually)
        if (folderIds.length > 0 && onDeleteFolder) {
            for (const id of folderIds) {
                await onDeleteFolder(id);
            }
        }
        
        multiSelect.clearSelection();
        setShowBatchDeleteConfirm(false);
    }, [multiSelect, onDeleteFiles, onDeleteFile, onDeleteFolder]);

    const handleDeleteSelected = useCallback(async () => {
        if (multiSelect.selectedCount === 0) return;
        setShowBatchDeleteConfirm(true);
    }, [multiSelect]);

    const closeCurrentMenuRef = useRef<(() => void) | null>(null);
    const [renamingId, setRenamingId] = useState<string | null>(null);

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

    useSidebarKeyboardShortcuts({
        isActive: activeSection === 'contentFiles',
        onDelete: handleDeleteSelected,
        onSelectAll: () => multiSelect.selectAll(),
        onClearSelection: () => multiSelect.clearSelection(),
        onCopy: () => {
            const files = multiSelect.getSelectedItems()
                .filter(i => i.type === 'file')
                .map(i => ({ id: i.id, relativePath: (i.data as ProjectContentFile).relativePath }));
            onClipboardCutCopy(files, 'copy');
        },
        onCut: () => {
            const files = multiSelect.getSelectedItems()
                .filter(i => i.type === 'file')
                .map(i => ({ id: i.id, relativePath: (i.data as ProjectContentFile).relativePath }));
            onClipboardCutCopy(files, 'cut');
        },
        onPaste: () => {
            void onClipboardPasteInto(resolvePasteDestinationFolderId());
        },
        onRename: () => {
            if (multiSelect.selectedCount === 1) {
                const item = multiSelect.getSelectedItems()[0];
                if ((item.type === 'file' && onRenameFile) || (item.type === 'folder' && onRenameFolder)) {
                    setRenamingId(item.id);
                }
            }
        }
    });

    // Context value
    const contextValue: FolderTreeContextType = {
        expandedIds,
        toggleExpansion,
        multiSelect,
        focusedId: listNav.focusedId,
        setFocusedId: listNav.setFocusedId,
        handleKeyDown: listNav.handleKeyDown,
        searchTerm,
        renamingId,
        setRenamingId,
        isActive: activeSection === 'contentFiles',
        focusIntentRef: listNav.focusIntentRef,
        isMobile,
        listingCompletePaths,
        loadHostMountListing,
        fileClipboard,
        onClipboardCutCopy,
        onClipboardPasteInto,
    };

    return (
        <FolderTreeContext.Provider value={contextValue}>
            <div className="folder-tree overflow-auto" onContextMenuCapture={(e)=>e.preventDefault()}>
                <FolderNode
                    folder={effectiveFolderTree!}
                    level={0}
                    folders={folders}
                    projectId={projectId}
                    selectedFileId={selectedFileId}
                    selectedFolderId={selectedFolderId}
                    onFileSelect={onFileSelect}
                    onFolderSelect={onFolderSelect}
                    onCreateFolder={onCreateFolder}
                    resolveProjectFilePath={resolveProjectFilePath}
                    onRenameFolder={onRenameFolder}
                    onDeleteFolder={onDeleteFolder}
                    onMoveFile={onMoveFile}
                    onUploadToFolder={onUploadToFolder}
                    onDeleteFile={onDeleteFile}
                    onDeleteFiles={onDeleteFiles}
                    onRenameFile={onRenameFile}
                    onCreateNotebookFromFile={onCreateNotebookFromFile}
                    onCreateNotebookFromFiles={onCreateNotebookFromFiles}
                    homePageContentFileId={homePageContentFileId}
                    onSetHomePage={onSetHomePage}
                    disabled={disabled}
                    registerOpenMenu={registerOpenMenu}
                    searchTerm={searchTerm}
                    onFileContentChanged={onFileContentChanged}
                    isAdmin={isAdmin}
                    onMapHostFolder={onMapHostFolder}
                    onRemoveMappedFolder={onRemoveMappedFolder}
                    onShowApplyCommand={onShowApplyCommand}
                    onShowRemoveCommand={onShowRemoveCommand}
                    onCheckMappedFolders={onCheckMappedFolders}
                    canEditShared={canEditShared}
                    onOpenSharedFolders={onOpenSharedFolders}
                    onNewSharedFolder={onNewSharedFolder}
                    onRenameSharedFolder={onRenameSharedFolder}
                    onRemoveSharedFolder={onRemoveSharedFolder}
                    onCheckSharedFolders={onCheckSharedFolders}
                    onUploadSharedToPath={onUploadSharedToPath}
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
        </FolderTreeContext.Provider>
    );
};
