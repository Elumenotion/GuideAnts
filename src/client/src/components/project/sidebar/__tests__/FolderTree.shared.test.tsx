import React from 'react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { screen, fireEvent, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom';
import { FolderTree } from '../FolderTree';
import type { FolderTreeDto, ProjectFolderDto } from '../../../../types/project';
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
  default: ({ onSave, onCancel }: { onSave: (c: string) => void; onCancel: () => void }) => (
    <div data-testid="fullscreen-editor">
      <button type="button" onClick={() => onSave('# saved')}>Save MD</button>
      <button type="button" onClick={onCancel}>Cancel MD</button>
    </div>
  ),
}));

vi.mock('../../../../services/api', () => ({
  api: {
    projects: {
      uploadFiles: vi.fn().mockResolvedValue([]),
      getContentFileContent: vi.fn(),
      getMountedContentByPath: vi.fn(),
      saveMountedByPath: vi.fn().mockResolvedValue(undefined),
      renameMountedByPath: vi.fn().mockResolvedValue(undefined),
      folders: {
        listHostMountLevel: vi.fn(),
      },
      notebooks: {},
    },
  },
}));

const sharedTree: FolderTreeDto = {
  name: 'Project',
  relativePath: '',
  subFolders: [
    {
      name: 'TeamShare',
      relativePath: 'TeamShare',
      isShared: true,
      sharedFolderId: 'shared-1',
      sharedStatus: 'Active',
      subFolders: [
        {
          name: 'inner',
          relativePath: 'TeamShare/inner',
          subFolders: [],
          files: [
            {
              id: 'shared-file-1',
              fileName: 'notes.md',
              path: 'TeamShare/inner/notes.md',
              relativePath: 'TeamShare/inner/notes.md',
              contentType: 'text/markdown',
              index: false,
              documentId: '',
              created: '2024-01-01T00:00:00Z',
              fileSize: 10,
            },
          ],
        },
      ],
      files: [
        {
          id: 'shared-file-2',
          fileName: 'root.md',
          path: 'TeamShare/root.md',
          relativePath: 'TeamShare/root.md',
          contentType: 'text/markdown',
          index: false,
          documentId: '',
          created: '2024-01-01T00:00:00Z',
          fileSize: 5,
        },
      ],
    },
  ],
  files: [],
};

const folders: ProjectFolderDto[] = [];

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
    folderTree: sharedTree,
    folders,
    projectId: 'proj-1',
    canEditShared: true,
    onOpenSharedFolders: vi.fn(),
    onNewSharedFolder: vi.fn(),
    onRenameSharedFolder: vi.fn(),
    onRemoveSharedFolder: vi.fn(),
    onCheckSharedFolders: vi.fn(),
    onUploadSharedToPath: vi.fn(),
    onUploadToFolder: vi.fn(),
    onDeleteFolder: vi.fn().mockResolvedValue(undefined),
    onDeleteFile: vi.fn().mockResolvedValue(undefined),
    onRenameFile: vi.fn().mockResolvedValue(undefined),
    onFileSelect: vi.fn(),
    onFolderSelect: vi.fn(),
    activeSection: 'contentFiles' as const,
    onSectionActivate: vi.fn(),
    ...overrides,
  };
  return { ...render(<FolderTree {...props} />), props };
};

describe('FolderTree shared working folders', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('renders the shared root with the shared badge (E2 mapper)', () => {
    renderTree();

    expect(screen.getByTestId('shared-badge-shared-1')).toHaveTextContent('Shared');
  });

  it('shared root context menu shows project-level lifecycle items only (R-C)', async () => {
    const user = userEvent.setup();
    const { props } = renderTree();

    fireEvent.contextMenu(screen.getByText('TeamShare'));

    const rename = await findPortalButton('Rename shared folder');
    expect(screen.getByTestId('shared-menu-remove')).toBeInTheDocument();
    expect(screen.getByTestId('shared-menu-check')).toBeInTheDocument();
    // No plain Rename / Delete / Map-host-folder on the shared root
    expect(screen.queryByTestId('host-mount-menu-map')).not.toBeInTheDocument();

    await user.click(rename);
    expect(props.onRenameSharedFolder).toHaveBeenCalledWith('shared-1');
  });

  it('offers New shared working folder on the project root menu (R1 create entry point)', async () => {
    const user = userEvent.setup();
    const { props } = renderTree();

    // Right-click the project root node itself.
    const rootRow = document.querySelector('[data-tour-id="sidebar.folder.root"]');
    expect(rootRow).not.toBeNull();
    fireEvent.contextMenu(rootRow as Element);

    const item = await findPortalButton('New shared working folder');
    expect(screen.getByTestId('shared-menu-new')).toBeInTheDocument();
    await user.click(item);
    expect(props.onNewSharedFolder).toHaveBeenCalledTimes(1);
  });

  it('DEF-2 (C1-01): Edit on a shared markdown child opens the editor via the mounted-content path', async () => {
    const user = userEvent.setup();
    vi.mocked(api.projects.getMountedContentByPath).mockResolvedValue({
      // jsdom Blob has no .text(); the component reads the blob via .text().
      blob: { text: async () => '# shared notes' } as never,
      contentType: 'text/markdown',
      fileName: 'root.md',
    } as never);
    renderTree();

    // Open the context menu on a shared child file directly under the shared root.
    fireEvent.contextMenu(screen.getByText('root.md'));
    const edit = await findPortalButton('Edit');
    await user.click(edit);

    await waitFor(() => {
      expect(api.projects.getMountedContentByPath).toHaveBeenCalledWith('proj-1', 'TeamShare/root.md');
    });
    expect(screen.getByTestId('fullscreen-editor')).toBeInTheDocument();
    expect(screen.queryByTestId('md-editor-error')).not.toBeInTheDocument();
  });

  it('DEF-2 (C1-01): a failed shared markdown load shows a visible error, never silence', async () => {
    const user = userEvent.setup();
    vi.mocked(api.projects.getMountedContentByPath).mockRejectedValue(new Error('Failed to fetch mounted file content'));
    renderTree();

    fireEvent.contextMenu(screen.getByText('root.md'));
    const edit = await findPortalButton('Edit');
    await user.click(edit);

    await waitFor(() => {
      expect(screen.getByTestId('md-editor-error')).toHaveTextContent('Failed to fetch mounted file content');
    });
    expect(screen.queryByTestId('fullscreen-editor')).not.toBeInTheDocument();
  });

  it('hides lifecycle items from readers on the shared root', async () => {
    renderTree({ canEditShared: false });

    fireEvent.contextMenu(screen.getByText('TeamShare'));

    await waitFor(() => {
      expect(screen.getByTestId('shared-menu-manage')).toBeInTheDocument();
    });
    expect(screen.queryByTestId('shared-menu-rename')).not.toBeInTheDocument();
    expect(screen.queryByTestId('shared-menu-remove')).not.toBeInTheDocument();
    expect(screen.queryByTestId('shared-menu-check')).not.toBeInTheDocument();
  });

  it('routes child delete through the shared delete endpoint (R-B)', async () => {
    const user = userEvent.setup();
    renderTree();

    fireEvent.contextMenu(screen.getByText('root.md'));
    const deleteButton = await findPortalButton(/^Delete$/);
    await user.click(deleteButton);
    // The file menu's Delete opens the per-file confirmation dialog.
    const confirm = await screen.findByTestId('confirm');
    await user.click(confirm);

    await waitFor(() => {
      expect(sharedWorkingFoldersApi.deleteEntry).toHaveBeenCalledWith('proj-1', 'TeamShare/root.md');
    });
  });

  describe('failed actions show a toast', () => {
    beforeEach(() => {
      vi.spyOn(console, 'error').mockImplementation(() => {});
    });
    afterEach(() => {
      vi.mocked(console.error).mockRestore();
      vi.mocked(sharedWorkingFoldersApi.deleteEntry).mockResolvedValue(undefined);
    });

    it('shows a toast when deleting a shared file fails', async () => {
      const user = userEvent.setup();
      vi.mocked(sharedWorkingFoldersApi.deleteEntry).mockRejectedValue(new Error('read-only share'));
      renderTree();

      fireEvent.contextMenu(screen.getByText('root.md'));
      await user.click(await findPortalButton(/^Delete$/));
      await user.click(await screen.findByTestId('confirm'));

      expect(await screen.findByText("Couldn't delete file")).toBeInTheDocument();
    });

    it('shows a toast when bulk-deleting shared entries fails', async () => {
      const user = userEvent.setup();
      vi.mocked(sharedWorkingFoldersApi.deleteEntry).mockRejectedValue(new Error('read-only share'));
      renderTree();

      fireEvent.keyDown(window, { key: 'a', ctrlKey: true });
      fireEvent.contextMenu(screen.getByText('root.md'));
      await user.click(await findPortalButton(/Delete \d+ Items/));
      await user.click(await screen.findByTestId('confirm'));

      expect(await screen.findByText(/^Couldn't delete \d+ of \d+ shared (entry|entries)$/)).toBeInTheDocument();
    });

    it('shows a toast when downloading the shared folder fails', async () => {
      const user = userEvent.setup();
      vi.mocked(api.projects.getMountedContentByPath).mockRejectedValue(new Error('share offline'));
      renderTree();

      fireEvent.contextMenu(screen.getByText('TeamShare'));
      await user.click(await screen.findByTestId('shared-root-menu-download'));

      expect(await screen.findByText(/^Couldn't download \d+ of \d+ (file|files)$/)).toBeInTheDocument();
    });

    it('shows a toast when downloading a multi-selection fails', async () => {
      const user = userEvent.setup();
      vi.mocked(api.projects.getMountedContentByPath).mockRejectedValue(new Error('share offline'));
      renderTree();

      fireEvent.keyDown(window, { key: 'a', ctrlKey: true });
      fireEvent.contextMenu(screen.getByText('root.md'));
      await user.click(await findPortalButton(/Download \d+ Items/));

      expect(await screen.findByText(/^Couldn't download \d+ of \d+ (file|files)$/)).toBeInTheDocument();
    });
  });

  it('routes Upload Files inside the shared folder to the shared path picker', async () => {
    const user = userEvent.setup();
    const { props } = renderTree();

    // A child folder inside the shared root gets Upload Files routed to the
    // shared path picker, never the DB-row upload dialog.
    fireEvent.contextMenu(screen.getByText('inner'));
    const upload = await findPortalButton('Upload Files');
    await user.click(upload);

    expect(props.onUploadSharedToPath).toHaveBeenCalledWith('TeamShare/inner');
    expect(props.onUploadToFolder).not.toHaveBeenCalled();
  });

  it('shared root hover shows the shared upload button, not the DB upload', () => {
    const { props } = renderTree();

    // The root's own menu has no Upload Files (R-C lifecycle-only menu); the
    // hover upload button on the shared root routes to the shared picker.
    const hoverButtons = screen.getAllByTitle('Upload to this shared folder');
    expect(hoverButtons.length).toBeGreaterThan(0);
    // BUG-3(b) regression: the DB-row hover button ("Upload to this folder")
    // must NOT render on the shared ROOT — clicking it used to open the
    // UploadFilesDialog and write project content rows R3 forbids. Scoped to
    // the root row: ordinary folders inside the share keep their own hover
    // buttons (the share contains no DB-row folders in this fixture's
    // sibling folders, so a document-wide assertion would be wrong).
    const rootRow = screen.getByText('TeamShare').closest('.group') as HTMLElement;
    expect(rootRow).not.toBeNull();
    expect(rootRow.querySelector('[title="Upload to this folder"]')).toBeNull();
    expect(rootRow.querySelector('[title="Upload to this shared folder"]')).not.toBeNull();
    expect(props.onUploadToFolder).not.toHaveBeenCalled();
  });

  it('batch delete excludes the shared root (C1)', async () => {
    const user = userEvent.setup();
    const onDeleteFolder = vi.fn().mockResolvedValue(undefined);
    renderTree({ onDeleteFolder });

    // Select-all then open the file context menu (multi-select branch)
    fireEvent.keyDown(window, { key: 'a', ctrlKey: true });
    fireEvent.contextMenu(screen.getByText('root.md'));

    const deleteButton = await findPortalButton(/Delete \d+ Items/);
    await user.click(deleteButton);

    const confirm = await screen.findByTestId('confirm');
    await user.click(confirm);

    await waitFor(() => {
      // The shared root virtual id is never deleted via onDeleteFolder
      const deletedIds = onDeleteFolder.mock.calls.map((c) => c[0]);
      expect(deletedIds.some((id: string) => String(id).includes('shared-1'))).toBe(false);
    });
  });

  it('does not offer Create Notebook from files for shared children (R3)', async () => {
    renderTree();

    // Multi-select including a shared child
    fireEvent.keyDown(window, { key: 'a', ctrlKey: true });
    fireEvent.contextMenu(screen.getByText('root.md'));

    await waitFor(() => {
      expect(screen.queryByText(/Create Notebook from \d+ Files/)).not.toBeInTheDocument();
    });
  });

  it('New Markdown inside the shared folder uploads through the shared endpoint', async () => {
    const user = userEvent.setup();
    renderTree();

    fireEvent.contextMenu(screen.getByText('inner'));
    await user.click(await findPortalButton('New Markdown File'));

    await waitFor(() => {
      expect(sharedWorkingFoldersApi.upload).toHaveBeenCalled();
      const [projectId, path] = vi.mocked(sharedWorkingFoldersApi.upload).mock.calls[0];
      expect(projectId).toBe('proj-1');
      expect(path.startsWith('TeamShare/')).toBe(true);
    });
  });
});
