import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { screen, fireEvent, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom';
import { NotebookFolderTree } from '../NotebookFolderTree';
import type { NotebookFolderTreeDto } from '../../../../types/notebook';
import { renderWithNotebookRoute } from '../../../../test/test-utils';
import { sharedWorkingFoldersApi } from '../../../../services/sharedWorkingFolders';
import { api } from '../../../../services/api';
import { notebookFilesApi } from '../../../../services/notebookFiles';
import { useNotebookSharedFolders } from '../../../../hooks/useNotebookSharedFolders';
import { useNotebookHostMounts } from '../../../../hooks/useNotebookHostMounts';
import type { SharedWorkingFolderEntry } from '../../../../types/sharedWorkingFolder';
import type { NotebookHostMountEntry } from '../../../../types/hostFolderMount';

vi.mock('../../../../hooks/useNotebookSharedFolders', () => ({
  useNotebookSharedFolders: vi.fn(),
}));

vi.mock('../../../../hooks/useNotebookHostMounts', () => ({
  useNotebookHostMounts: vi.fn(),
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
}));

vi.mock('../../../../services/notebookFiles', () => ({
  notebookFilesApi: {
    getNotebookFileContent: vi.fn(),
    getNotebookFileMarkdownContent: vi.fn(),
    uploadFiles: vi.fn().mockResolvedValue([]),
  },
}));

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
        copyNotebookItem: vi.fn().mockResolvedValue(undefined),
        clipboardCopy: vi.fn().mockResolvedValue(undefined),
        clipboardMove: vi.fn().mockResolvedValue(undefined),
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

const hostMountEntry: NotebookHostMountEntry = {
  mountId: 'mount-1',
  leafName: 'HostData',
  relativePath: 'HostData',
  displayName: 'Host data',
  displayState: 'Linked',
  mountStatus: 'Active',
  scope: 'Notebook',
  linkStatus: 'Linked',
};

const tree: NotebookFolderTreeDto = {
  name: 'Notebook',
  relativePath: '',
  subFolders: [
    {
      name: 'TeamShare',
      relativePath: 'TeamShare',
      isShared: true,
      sharedFolderId: 'shared-1',
      subFolders: [],
      files: [
        {
          id: 'nb-shared-1',
          fileName: 'share.md',
          relativePath: 'TeamShare/share.md',
          fileSize: 5,
          lastModifiedUtc: '2024-01-01T00:00:00Z',
          fileHash: 'h1',
          index: false,
          isIndexed: false,
          isLinked: true,
          isShared: true,
          sharedFolderId: 'shared-1',
        },
      ],
    },
    {
      name: 'HostData',
      relativePath: 'HostData',
      subFolders: [],
      files: [
        {
          id: 'nb-mount-1',
          fileName: 'host.txt',
          relativePath: 'HostData/host.txt',
          fileSize: 7,
          lastModifiedUtc: '2024-01-01T00:00:00Z',
          fileHash: 'h2',
          index: false,
          isIndexed: false,
          isLinked: true,
        },
      ],
    },
    {
      name: 'Docs',
      relativePath: 'Docs',
      subFolders: [],
      files: [
        {
          id: 'nb-doc-1',
          fileName: 'readme.txt',
          relativePath: 'Docs/readme.txt',
          fileSize: 3,
          lastModifiedUtc: '2024-01-01T00:00:00Z',
          fileHash: 'h3',
          index: false,
          isIndexed: false,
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
    tree,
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

describe('NotebookFolderTree clipboard (server-owned operations)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(useNotebookSharedFolders).mockReturnValue({
      folders: [sharedEntry],
      getSharedFolderForPath: (path: string) => (path === 'TeamShare' ? sharedEntry : undefined),
      getEnclosingSharedFolder: (path: string) => (path.startsWith('TeamShare/') ? sharedEntry : undefined),
      isLoading: false,
      error: null,
      refresh: vi.fn().mockResolvedValue(undefined),
    });
    vi.mocked(useNotebookHostMounts).mockReturnValue({
      mounts: [hostMountEntry],
      isLoading: false,
      error: null,
      refresh: vi.fn().mockResolvedValue(undefined),
    });
  });

  const pasteIntoDocs = async (user: ReturnType<typeof userEvent.setup>, fileName: string, label: 'Copy' | 'Cut') => {
    fireEvent.contextMenu(screen.getByText(fileName));
    const item = await findPortalButton(label);
    await user.click(item);

    expandFolder('Docs');
    fireEvent.contextMenu(screen.getByText('Docs'));
    const paste = await findPortalButton('Paste into this folder');
    await user.click(paste);
  };

  it('shared child copy is classified shared and sent to the server clipboard endpoint', async () => {
    const user = userEvent.setup();
    renderTree();
    expandFolder('TeamShare');

    await pasteIntoDocs(user, 'share.md', 'Copy');

    await waitFor(() => {
      expect(api.projects.notebooks.clipboardCopy).toHaveBeenCalledWith(
        'proj-1', 'nb-1', 'TeamShare/share.md', 'shared', 'Docs',
      );
    });
    // The client never moves bytes.
    expect(sharedWorkingFoldersApi.upload).not.toHaveBeenCalled();
    expect(notebookFilesApi.getNotebookFileContent).not.toHaveBeenCalled();
  });

  it('shared child cut uses the server clipboard move endpoint', async () => {
    const user = userEvent.setup();
    renderTree();
    expandFolder('TeamShare');

    await pasteIntoDocs(user, 'share.md', 'Cut');

    await waitFor(() => {
      expect(api.projects.notebooks.clipboardMove).toHaveBeenCalledWith(
        'proj-1', 'nb-1', 'TeamShare/share.md', 'shared', 'Docs',
      );
    });
    expect(sharedWorkingFoldersApi.deleteEntry).not.toHaveBeenCalled();
  });

  it('host-mount child cut uses the server clipboard move endpoint (cut works)', async () => {
    const user = userEvent.setup();
    renderTree();
    expandFolder('HostData');

    await pasteIntoDocs(user, 'host.txt', 'Cut');

    await waitFor(() => {
      expect(api.projects.notebooks.clipboardMove).toHaveBeenCalledWith(
        'proj-1', 'nb-1', 'HostData/host.txt', 'mount', 'Docs',
      );
    });
    expect(screen.queryByText('Paste failed')).not.toBeInTheDocument();
  });

  it('host-mount child copy uses the server clipboard copy endpoint', async () => {
    const user = userEvent.setup();
    renderTree();
    expandFolder('HostData');

    await pasteIntoDocs(user, 'host.txt', 'Copy');

    await waitFor(() => {
      expect(api.projects.notebooks.clipboardCopy).toHaveBeenCalledWith(
        'proj-1', 'nb-1', 'HostData/host.txt', 'mount', 'Docs',
      );
    });
  });

  it('db file copy is classified db and sent to the server clipboard endpoint', async () => {
    const user = userEvent.setup();
    renderTree();
    expandFolder('Docs');

    await pasteIntoDocs(user, 'readme.txt', 'Copy');

    await waitFor(() => {
      expect(api.projects.notebooks.clipboardCopy).toHaveBeenCalledWith(
        'proj-1', 'nb-1', 'Docs/readme.txt', 'db', 'Docs',
      );
    });
  });
});
