import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { screen, fireEvent, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom';
import { FolderTree } from '../FolderTree';
import type { FolderTreeDto } from '../../../../types/project';
import { render } from '../../../../test/test-utils';
import { sharedWorkingFoldersApi } from '../../../../services/sharedWorkingFolders';
import { api } from '../../../../services/api';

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

vi.mock('../../../notebook/conversations/FullScreenEditor', () => ({
  default: () => null,
}));

vi.mock('../../../../services/api', () => ({
  api: {
    projects: {
      uploadFiles: vi.fn().mockResolvedValue([]),
      getContentFileContent: vi.fn(),
      getMountedContentByPath: vi.fn(),
      saveMountedByPath: vi.fn().mockResolvedValue(undefined),
      renameMountedByPath: vi.fn().mockResolvedValue(undefined),
      copyContentFile: vi.fn().mockResolvedValue(undefined),
      clipboardCopy: vi.fn().mockResolvedValue(undefined),
      clipboardMove: vi.fn().mockResolvedValue(undefined),
      moveContentFile: vi.fn().mockResolvedValue(undefined),
      deleteContentFile: vi.fn().mockResolvedValue(undefined),
      folders: {
        listHostMountLevel: vi.fn().mockResolvedValue({ path: '', folders: [], files: [], truncated: false }),
      },
      notebooks: {},
    },
  },
}));

const dbFile = {
  id: 'file-db-1',
  fileName: 'notes.txt',
  path: 'notes.txt',
  relativePath: 'notes.txt',
  contentType: 'text/plain',
  index: false,
  documentId: 'doc-1',
  created: '2024-01-01T00:00:00Z',
  fileSize: 10,
};

const sharedFile = {
  id: 'shared-file-1',
  fileName: 'share.md',
  path: 'TeamShare/share.md',
  relativePath: 'TeamShare/share.md',
  contentType: 'text/markdown',
  index: false,
  documentId: '',
  created: '2024-01-01T00:00:00Z',
  fileSize: 5,
};

const mountFile = {
  id: 'mount-file-1',
  fileName: 'host.txt',
  path: '',
  relativePath: 'HostData/host.txt',
  contentType: 'application/octet-stream',
  index: false,
  documentId: '',
  created: '2024-01-01T00:00:00Z',
  fileSize: 7,
  folderPath: 'HostData',
};

const tree: FolderTreeDto = {
  name: 'Project',
  relativePath: '',
  subFolders: [
    {
      id: 'shared-root',
      name: 'TeamShare',
      relativePath: 'TeamShare',
      isShared: true,
      sharedFolderId: 'shared-1',
      sharedStatus: 'Active',
      subFolders: [],
      files: [sharedFile],
    },
    {
      id: 'mount-root',
      name: 'HostData',
      relativePath: 'HostData',
      isHostMount: true,
      mountId: 'mount-1',
      mountStatus: 'Active',
      subFolders: [],
      files: [mountFile],
    },
  ],
  files: [dbFile],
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

const renderTree = (overrides: Partial<React.ComponentProps<typeof FolderTree>> = {}) => {
  const props = {
    folderTree: tree,
    folders: [],
    projectId: 'proj-1',
    canEditShared: true,
    activeSection: 'contentFiles' as const,
    onSectionActivate: vi.fn(),
    ...overrides,
  };
  return { ...render(<FolderTree {...props} />), props };
};

describe('FolderTree clipboard (server-owned operations)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  const pasteSharedIntoRoot = async (user: ReturnType<typeof userEvent.setup>, label: 'Copy' | 'Cut') => {
    fireEvent.contextMenu(screen.getByText('share.md'));
    const item = await findPortalButton(label);
    await user.click(item);

    const rootRow = document.querySelector('[data-tour-id="sidebar.folder.root"]');
    expect(rootRow).not.toBeNull();
    fireEvent.contextMenu(rootRow as Element);
    const paste = await findPortalButton('Paste into this folder');
    await user.click(paste);
  };

  it('shared child copy calls the server clipboard endpoint only - never upload', async () => {
    const user = userEvent.setup();
    renderTree();
    expandFolder('TeamShare');

    await pasteSharedIntoRoot(user, 'Copy');

    await waitFor(() => {
      expect(api.projects.clipboardCopy).toHaveBeenCalledWith(
        'proj-1', 'TeamShare/share.md', 'shared', 'share.md', false,
      );
    });
    // The client never moves bytes: no shared upload, no mounted fetch.
    expect(sharedWorkingFoldersApi.upload).not.toHaveBeenCalled();
    expect(api.projects.getMountedContentByPath).not.toHaveBeenCalled();
    expect(api.projects.uploadFiles).not.toHaveBeenCalled();
  });

  it('shared child cut calls the server clipboard move endpoint only', async () => {
    const user = userEvent.setup();
    renderTree();
    expandFolder('TeamShare');

    await pasteSharedIntoRoot(user, 'Cut');

    await waitFor(() => {
      expect(api.projects.clipboardMove).toHaveBeenCalledWith(
        'proj-1', 'TeamShare/share.md', 'shared', 'share.md', false,
      );
    });
    expect(sharedWorkingFoldersApi.upload).not.toHaveBeenCalled();
    expect(sharedWorkingFoldersApi.deleteEntry).not.toHaveBeenCalled();
  });

  it('host-mount child copy is classified mount and sent to the server', async () => {
    const user = userEvent.setup();
    renderTree();
    expandFolder('HostData');

    fireEvent.contextMenu(screen.getByText('host.txt'));
    const copy = await findPortalButton('Copy');
    await user.click(copy);

    const rootRow = document.querySelector('[data-tour-id="sidebar.folder.root"]');
    fireEvent.contextMenu(rootRow as Element);
    const paste = await findPortalButton('Paste into this folder');
    await user.click(paste);

    await waitFor(() => {
      expect(api.projects.clipboardCopy).toHaveBeenCalledWith(
        'proj-1', 'HostData/host.txt', 'mount', 'host.txt', false,
      );
    });
    expect(api.projects.uploadFiles).not.toHaveBeenCalled();
  });

  it('host-mount child cut is sent to the server (cut works; no client refusal)', async () => {
    const user = userEvent.setup();
    renderTree();
    expandFolder('HostData');

    fireEvent.contextMenu(screen.getByText('host.txt'));
    const cut = await findPortalButton('Cut');
    await user.click(cut);

    const rootRow = document.querySelector('[data-tour-id="sidebar.folder.root"]');
    fireEvent.contextMenu(rootRow as Element);
    const paste = await findPortalButton('Paste into this folder');
    await user.click(paste);

    await waitFor(() => {
      expect(api.projects.clipboardMove).toHaveBeenCalledWith(
        'proj-1', 'HostData/host.txt', 'mount', 'host.txt', false,
      );
    });
    // Paste succeeded: no failure toast.
    expect(screen.queryByText('Paste failed')).not.toBeInTheDocument();
  });

  it('db file copy routes through the server clipboard endpoint with db domain', async () => {
    const user = userEvent.setup();
    renderTree();

    fireEvent.contextMenu(screen.getByText('notes.txt'));
    const copy = await findPortalButton('Copy');
    await user.click(copy);

    const rootRow = document.querySelector('[data-tour-id="sidebar.folder.root"]');
    fireEvent.contextMenu(rootRow as Element);
    const paste = await findPortalButton('Paste into this folder');
    await user.click(paste);

    await waitFor(() => {
      expect(api.projects.clipboardCopy).toHaveBeenCalledWith(
        'proj-1', 'notes.txt', 'db', 'notes.txt', false,
      );
    });
  });

  it('paste into a shared folder marks the destination as shared', async () => {
    const user = userEvent.setup();
    renderTree();

    expandFolder('TeamShare');
    fireEvent.contextMenu(screen.getByText('notes.txt'));
    const copy = await findPortalButton('Copy');
    await user.click(copy);

    fireEvent.contextMenu(screen.getByText('share.md'));
    const paste = await findPortalButton('Paste');
    await user.click(paste);

    await waitFor(() => {
      expect(api.projects.clipboardCopy).toHaveBeenCalledWith(
        'proj-1', 'notes.txt', 'db', 'TeamShare/notes.txt', true,
      );
    });
  });

  it('keyboard Ctrl+C then Ctrl+V uses the server clipboard endpoint', async () => {
    renderTree();

    fireEvent.click(screen.getByText('notes.txt'));
    fireEvent.keyDown(window, { key: 'c', ctrlKey: true });
    fireEvent.keyDown(window, { key: 'v', ctrlKey: true });

    await waitFor(() => {
      expect(api.projects.clipboardCopy).toHaveBeenCalled();
    });
  });

  it('folders are never cut or copied (no folder-level Cut/Copy items)', async () => {
    renderTree();
    const rootRow = document.querySelector('[data-tour-id="sidebar.folder.root"]');
    fireEvent.contextMenu(rootRow as Element);
    await waitFor(() => {
      expect(document.body.querySelector('button')).toBeTruthy();
    });
    expect(screen.queryByTestId('folder-menu-cut')).not.toBeInTheDocument();
    expect(screen.queryByTestId('folder-menu-copy')).not.toBeInTheDocument();
  });
});
