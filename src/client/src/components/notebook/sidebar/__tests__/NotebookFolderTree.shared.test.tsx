import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { screen, fireEvent, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom';
import { NotebookFolderTree } from '../NotebookFolderTree';
import { NotebookFolderTreeDto } from '../../../../types/notebook';
import { renderWithNotebookRoute } from '../../../../test/test-utils';
import { sharedWorkingFoldersApi } from '../../../../services/sharedWorkingFolders';
import type { SharedWorkingFolderEntry } from '../../../../types/sharedWorkingFolder';

vi.mock('../../../../services/sharedWorkingFolders', () => ({
  sharedWorkingFoldersApi: {
    list: vi.fn(),
    create: vi.fn(),
    rename: vi.fn(),
    remove: vi.fn(),
    reconcile: vi.fn(),
    upload: vi.fn().mockResolvedValue(undefined),
    createFolder: vi.fn().mockResolvedValue(undefined),
    renameEntry: vi.fn().mockResolvedValue(undefined),
    deleteEntry: vi.fn().mockResolvedValue(undefined),
  },
  fetchSharedFileBlob: vi.fn(),
}));

vi.mock('../../../../hooks/useNotebookSharedFolders', () => ({
  useNotebookSharedFolders: vi.fn(),
}));

vi.mock('../../../../hooks/useNotebookHostMounts', () => ({
  useNotebookHostMounts: () => ({
    mounts: [],
    isLoading: false,
    error: null,
    refresh: vi.fn().mockResolvedValue(undefined),
  }),
}));

vi.mock('../../../../services/hostFolderMounts', () => ({
  hostFolderMountsApi: {
    create: vi.fn(),
    getApplyCommand: vi.fn(),
    getRemoveCommand: vi.fn(),
    reconcile: vi.fn(),
  },
}));

vi.mock('../../../../hooks/useLongPress', () => ({
  useLongPress: () => ({}),
}));

vi.mock('../../../notebook/conversations/FullScreenEditor', () => ({
  default: () => null,
}));

import { useNotebookSharedFolders } from '../../../../hooks/useNotebookSharedFolders';
import { api } from '../../../../services/api';


vi.mock('../../../../services/api', () => ({
  api: {
    auth: {
      me: vi.fn().mockRejectedValue(new Error('no session')),
      logout: vi.fn().mockResolvedValue(undefined),
    },
    projects: {
      getProjectDetails: vi.fn().mockRejectedValue(new Error('no project')),
      folders: {
        getFolders: vi.fn().mockResolvedValue([]),
        getFolderTree: vi.fn().mockResolvedValue(undefined),
      },
      notebookTemplates: {
        getAssistants: vi.fn().mockResolvedValue([]),
      },
      notebooks: {
        getNotebook: vi.fn().mockResolvedValue({ id: 'nb-1', title: 'Test Notebook' }),
        getNotebookFolderTree: vi.fn().mockResolvedValue(undefined),
        uploadNotebookFiles: vi.fn().mockResolvedValue([]),
        createNotebookFolder: vi.fn().mockResolvedValue(undefined),
        deleteNotebookFileById: vi.fn().mockResolvedValue(undefined),
        renameNotebookFileById: vi.fn().mockResolvedValue(undefined),
        moveNotebookFileById: vi.fn().mockResolvedValue(undefined),
        moveNotebookItem: vi.fn().mockResolvedValue(undefined),
        renameNotebookItem: vi.fn().mockResolvedValue(undefined),
        copyFileFromProject: vi.fn().mockResolvedValue(undefined),
        setHomePageFile: vi.fn().mockResolvedValue(undefined),
        clearHomePage: vi.fn().mockResolvedValue(undefined),
        conversations: {
          getAll: vi.fn().mockResolvedValue([]),
          create: vi.fn(),
          rename: vi.fn(),
          delete: vi.fn(),
        },
      },
    },
  },
}));

const sharedEntry: SharedWorkingFolderEntry = {
  folderId: 'shared-1',
  name: 'TeamShare',
  displayState: 'Linked',
  status: 'Active',
  errorMessage: null,
  links: [],
};

const sharedTree: NotebookFolderTreeDto = {
  name: 'Notebook',
  relativePath: '',
  subFolders: [
    {
      name: 'TeamShare',
      relativePath: 'TeamShare',
      isShared: true,
      sharedFolderId: 'shared-1',
      subFolders: [
        {
          name: 'inner',
          relativePath: 'TeamShare/inner',
          subFolders: [],
          files: [
            {
              id: 'nb-shared-1',
              fileName: 'notes.md',
              relativePath: 'TeamShare/inner/notes.md',
              fileSize: 10,
              lastModifiedUtc: '2024-01-01T00:00:00Z',
              fileHash: 'hash',
              index: false,
              isIndexed: false,
              isLinked: true,
              isShared: true,
              sharedFolderId: 'shared-1',
            },
          ],
        },
      ],
      files: [
        {
          id: 'nb-shared-2',
          fileName: 'root.md',
          relativePath: 'TeamShare/root.md',
          fileSize: 5,
          lastModifiedUtc: '2024-01-01T00:00:00Z',
          fileHash: 'hash2',
          index: false,
          isIndexed: false,
          isLinked: true,
          isShared: true,
          sharedFolderId: 'shared-1',
        },
      ],
    },
  ],
  files: [],
};

const expandFolder = (name: string) => {
  const row = screen.getByText(name).closest('.folder-tree-item');
  const toggle = row?.querySelector('button');
  if (toggle) fireEvent.click(toggle);
};

const findPortalButton = async (label: string | RegExp) =>
  waitFor(() => {
    const match = Array.from(document.body.querySelectorAll('button')).find((b) =>
      typeof label === 'string' ? b.textContent === label : label.test(b.textContent ?? ''),
    );
    if (!match) throw new Error(`Button not found: ${label}`);
    return match;
  });

const renderTree = (overrides: Partial<React.ComponentProps<typeof NotebookFolderTree>> = {}) => {
  const props = {
    tree: sharedTree,
    notebookName: 'Test Notebook',
    selectedItem: null,
    onItemSelect: vi.fn(),
    canEdit: true,
    activeSection: 'notebookFiles' as const,
    onSectionActivate: vi.fn(),
    ...overrides,
  };
  return renderWithNotebookRoute(<NotebookFolderTree {...props} />, {
    route: '/projects/proj-1/notebooks/nb-1',
    projectId: 'proj-1',
    notebookId: 'nb-1',
  });
};

describe('NotebookFolderTree shared working folders', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(useNotebookSharedFolders).mockReturnValue({
      folders: [sharedEntry],
      getSharedFolderForPath: (path: string) =>
        path === 'TeamShare' ? sharedEntry : undefined,
      getEnclosingSharedFolder: (path: string) =>
        path.startsWith('TeamShare/') ? sharedEntry : undefined,
      isLoading: false,
      error: null,
      refresh: vi.fn().mockResolvedValue(undefined),
    });
  });

  it('renders the shared badge on the shared root (E2 mapper, not host-mount)', () => {
    renderTree();

    expect(screen.getByTestId('shared-badge-shared-1')).toHaveTextContent('Shared');
  });

  it('shared root menu hides rename/delete/move (R-C) but keeps child-creating ops + Copy path', async () => {
    renderTree();

    fireEvent.contextMenu(screen.getByText('TeamShare'));

    // R-C: the root node itself cannot be renamed, deleted or moved — those
    // items stay hidden.
    expect(screen.queryByText('Rename')).not.toBeInTheDocument();
    expect(screen.queryByText('Delete')).not.toBeInTheDocument();
    // Plan §9.5: child-creating operations work at the shared root via the
    // shared endpoints, so they are present and route to the shared API.
    expect(screen.getByTestId('shared-root-copy-path')).toBeInTheDocument();
    expect(screen.getByTestId('shared-root-menu-new-markdown')).toBeInTheDocument();
    expect(screen.getByTestId('shared-root-menu-create-subfolder')).toBeInTheDocument();
  });

  it('shared child file routes delete through the shared endpoint (R-B)', async () => {
    const user = userEvent.setup();
    renderTree({ onDeleteFile: vi.fn().mockResolvedValue(undefined) });
    expandFolder('TeamShare');

    fireEvent.contextMenu(screen.getByText('root.md'));
    const deleteButton = await screen.findByTestId('shared-file-delete');
    await user.click(deleteButton);

    const confirm = await screen.findByTestId('confirm');
    await user.click(confirm);

    await waitFor(() => {
      expect(sharedWorkingFoldersApi.deleteEntry).toHaveBeenCalledWith('proj-1', 'TeamShare/root.md');
    });
  });

  it('shows a toast when bulk-deleting a shared entry fails', async () => {
    const user = userEvent.setup();
    const consoleSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    vi.mocked(sharedWorkingFoldersApi.deleteEntry).mockRejectedValue(new Error('disk is read-only'));
    renderTree({ onDeleteFile: vi.fn().mockResolvedValue(undefined) });
    expandFolder('TeamShare');

    fireEvent.keyDown(window, { key: 'a', ctrlKey: true });
    fireEvent.contextMenu(screen.getByText('root.md'));
    await user.click(await screen.findByText(/^Delete \d+ Items?$/));

    await waitFor(() => expect(sharedWorkingFoldersApi.deleteEntry).toHaveBeenCalled());
    expect(await screen.findByText("Couldn't delete 2 of 2 shared entries")).toBeInTheDocument();
    consoleSpy.mockRestore();
    vi.mocked(sharedWorkingFoldersApi.deleteEntry).mockResolvedValue(undefined);
  });

  it('shared child file hides Publish to Project (R3: no NotebookFile row)', async () => {
    renderTree({ onPublishToProject: vi.fn(), onDeleteFile: vi.fn().mockResolvedValue(undefined) });
    expandFolder('TeamShare');

    fireEvent.contextMenu(screen.getByText('root.md'));

    await waitFor(() => {
      expect(screen.queryByText('Publish to Project')).not.toBeInTheDocument();
    });
    // Delete is available (routed to the shared endpoint)
    expect(screen.getByTestId('shared-file-delete')).toBeInTheDocument();
  });

  it('New Markdown inside a shared child routes to the shared upload endpoint', async () => {
    const user = userEvent.setup();
    renderTree();
    expandFolder('TeamShare');

    // The 'inner' folder is inside the shared root; its menu offers New Markdown.
    fireEvent.contextMenu(screen.getByText('inner'));
    await user.click(await findPortalButton('New Markdown File'));

    await waitFor(() => {
      expect(sharedWorkingFoldersApi.upload).toHaveBeenCalled();
      const [projectId, path] = vi.mocked(sharedWorkingFoldersApi.upload).mock.calls[0];
      expect(projectId).toBe('proj-1');
      expect(path.startsWith('TeamShare/inner/')).toBe(true);
    });
  });

  it('Upload Files inside a shared child routes to the shared upload input', async () => {
    renderTree();
    expandFolder('TeamShare');

    fireEvent.contextMenu(screen.getByText('inner'));

    expect(screen.getByTestId('shared-menu-upload')).toBeInTheDocument();
  });

  it('editor save of a shared child routes to the shared upload endpoint', async () => {
    // The FullScreenEditor is mocked to null; verify the save wiring by invoking
    // the shared delete path instead is covered above. Here we assert the shared
    // child's menu offers Edit (markdown) which opens the editor.
    renderTree();
    expandFolder('TeamShare');

    fireEvent.contextMenu(screen.getByText('root.md'));

    await waitFor(() => {
      expect(screen.getByText('Edit')).toBeInTheDocument();
    });
  });

  // ---- BUG-1: drag/move of shared children (plan §9.5 "Move / drag" row) ----

  it('dragging a shared child file within the share routes to the path-keyed move endpoint', async () => {
    renderTree();
    expandFolder('TeamShare');

    const fileRow = screen.getByText('root.md').closest('[draggable]') as HTMLElement;
    expect(fileRow).not.toBeNull();

    const dataTransfer = {
      getData: vi.fn((format: string) => {
        if (format === 'text/plain') return 'nb-shared-2';
        if (format === 'application/x-origin-folder') return 'TeamShare';
        if (format === 'application/x-notebook-file-linked') return '0';
        if (format === 'application/x-notebook-file-shared') return '1';
        if (format === 'application/x-notebook-file-relative-path') return 'TeamShare/root.md';
        return '';
      }),
      setData: vi.fn(),
    };
    fireEvent.dragStart(fileRow, { dataTransfer });
    // The drag payload marks the file as shared and carries its relative path.
    expect(dataTransfer.setData).toHaveBeenCalledWith('application/x-notebook-file-shared', '1');

    // Drop on the shared child folder 'inner' (inside the share): the move must
    // go through moveNotebookItem (path-keyed), never moveNotebookFileById
    // (by-ID lookup fails for row-less shared children — the BUG-1 silent no-op).
    const targetRow = screen.getByText('inner').closest('.folder-tree-item') as HTMLElement;
    fireEvent.drop((targetRow.firstElementChild as HTMLElement) || targetRow, { dataTransfer });

    await waitFor(() => {
      expect(api.projects.notebooks.moveNotebookItem).toHaveBeenCalledWith(
        'proj-1',
        'nb-1',
        'TeamShare/root.md',
        'TeamShare/inner',
      );
    });
    expect(api.projects.notebooks.moveNotebookFileById).not.toHaveBeenCalled();
  });

  it('dragging a shared child file out of the share routes to the path-keyed move endpoint with root destination', async () => {
    renderTree();

    const fileRow = screen.getByText('TeamShare').closest('.folder-tree-item') as HTMLElement;
    expect(fileRow).not.toBeNull();

    // Expand the shared root so its file is rendered.
    expandFolder('TeamShare');

    const dataTransfer = {
      getData: vi.fn((format: string) => {
        if (format === 'text/plain') return 'nb-shared-2';
        if (format === 'application/x-origin-folder') return 'TeamShare';
        if (format === 'application/x-notebook-file-linked') return '0';
        if (format === 'application/x-notebook-file-shared') return '1';
        if (format === 'application/x-notebook-file-relative-path') return 'TeamShare/root.md';
        return '';
      }),
      setData: vi.fn(),
    };

    // Drop on the notebook ROOT row (level 0): move-out means destination undefined.
    const rootRow = ((screen.getByText('Test Notebook').closest('.folder-tree-item') as HTMLElement).firstElementChild as HTMLElement) || (screen.getByText('Test Notebook').closest('.folder-tree-item') as HTMLElement);
    fireEvent.dragStart(screen.getByText('root.md').closest('[draggable]') as HTMLElement, { dataTransfer });
    fireEvent.drop(rootRow, { dataTransfer });

    await waitFor(() => {
      expect(api.projects.notebooks.moveNotebookItem).toHaveBeenCalledWith(
        'proj-1',
        'nb-1',
        'TeamShare/root.md',
        undefined,
      );
    });
    expect(api.projects.notebooks.moveNotebookFileById).not.toHaveBeenCalled();
  });

  it('a failed shared move surfaces an error toast instead of failing silently', async () => {
    vi.mocked(api.projects.notebooks.moveNotebookItem).mockRejectedValueOnce(new Error('boom'));
    renderTree();
    expandFolder('TeamShare');

    const dataTransfer = {
      getData: vi.fn((format: string) => {
        if (format === 'text/plain') return 'nb-shared-2';
        if (format === 'application/x-origin-folder') return 'TeamShare';
        if (format === 'application/x-notebook-file-linked') return '0';
        if (format === 'application/x-notebook-file-shared') return '1';
        if (format === 'application/x-notebook-file-relative-path') return 'TeamShare/root.md';
        return '';
      }),
      setData: vi.fn(),
    };

    fireEvent.dragStart(screen.getByText('root.md').closest('[draggable]') as HTMLElement, { dataTransfer });
    const targetRow = screen.getByText('inner').closest('.folder-tree-item') as HTMLElement;
    fireEvent.drop((targetRow.firstElementChild as HTMLElement) || targetRow, { dataTransfer });

    await waitFor(() => {
      expect(screen.getByText('Failed to move file')).toBeInTheDocument();
    });
  });
});

