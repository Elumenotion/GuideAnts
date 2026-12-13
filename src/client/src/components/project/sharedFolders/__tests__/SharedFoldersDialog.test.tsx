import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom';
import { SharedFoldersDialog } from '../SharedFoldersDialog';
import { sharedWorkingFoldersApi } from '../../../../services/sharedWorkingFolders';
import { render } from '../../../../test/test-utils';
import type { SharedWorkingFolderEntry } from '../../../types/sharedWorkingFolder';

vi.mock('../../../../services/sharedWorkingFolders', () => ({
  sharedWorkingFoldersApi: {
    list: vi.fn(),
    create: vi.fn(),
    rename: vi.fn(),
    remove: vi.fn(),
    reconcile: vi.fn(),
    upload: vi.fn(),
    createFolder: vi.fn(),
    renameEntry: vi.fn(),
    deleteEntry: vi.fn(),
  },
}));

const folder: SharedWorkingFolderEntry = {
  folderId: 'folder-1',
  name: 'TeamShare',
  displayState: 'Linked',
  status: 'Active',
  errorMessage: null,
  links: [],
};

describe('SharedFoldersDialog', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(sharedWorkingFoldersApi.create).mockResolvedValue({} as never);
    vi.mocked(sharedWorkingFoldersApi.rename).mockResolvedValue({} as never);
    vi.mocked(sharedWorkingFoldersApi.remove).mockResolvedValue(undefined);
    vi.mocked(sharedWorkingFoldersApi.reconcile).mockResolvedValue({
      folderId: 'folder-1',
      linkedCount: 2,
      totalCount: 2,
      perNotebook: [],
    });
  });

  it('lists folders with the shared badge and create entry point', () => {
    render(
      <SharedFoldersDialog
        isOpen
        onClose={vi.fn()}
        projectId="proj-1"
        folders={[folder]}
        canEdit
        onChanged={vi.fn()}
      />,
    );

    expect(screen.getByTestId('shared-folders-list')).toBeInTheDocument();
    expect(screen.getByText('TeamShare')).toBeInTheDocument();
    expect(screen.getByTestId('shared-badge-folder-1')).toHaveTextContent('Shared');
    expect(screen.getByTestId('shared-create-open')).toBeInTheDocument();
  });

  it('opens directly in the create form with initialCreateMode and zero folders (R1)', () => {
    render(
      <SharedFoldersDialog
        isOpen
        onClose={vi.fn()}
        projectId="proj-1"
        folders={[]}
        canEdit
        onChanged={vi.fn()}
        initialCreateMode
      />,
    );

    expect(screen.getByTestId('shared-folder-name-input')).toBeInTheDocument();
    expect(screen.getByText('New shared working folder')).toBeInTheDocument();
    expect(screen.queryByTestId('shared-folders-list')).not.toBeInTheDocument();
    expect(screen.queryByTestId('shared-folders-empty')).not.toBeInTheDocument();
  });

  it('shows the empty state when there are no folders', () => {
    render(
      <SharedFoldersDialog
        isOpen
        onClose={vi.fn()}
        projectId="proj-1"
        folders={[]}
        canEdit
        onChanged={vi.fn()}
      />,
    );

    expect(screen.getByTestId('shared-folders-empty')).toBeInTheDocument();
  });

  it('hides mutation controls for readers', () => {
    render(
      <SharedFoldersDialog
        isOpen
        onClose={vi.fn()}
        projectId="proj-1"
        folders={[folder]}
        canEdit={false}
        onChanged={vi.fn()}
      />,
    );

    expect(screen.queryByTestId('shared-create-open')).not.toBeInTheDocument();
    expect(screen.queryByTestId('shared-rename-folder-1')).not.toBeInTheDocument();
    expect(screen.queryByTestId('shared-remove-folder-1')).not.toBeInTheDocument();
  });

  it('creates a folder through the API and dispatches refresh events', async () => {
    const user = userEvent.setup();
    const onChanged = vi.fn().mockResolvedValue(undefined);
    const refreshSpy = vi.fn();
    window.addEventListener('refresh-project-shared', refreshSpy);

    render(
      <SharedFoldersDialog
        isOpen
        onClose={vi.fn()}
        projectId="proj-1"
        folders={[]}
        canEdit
        onChanged={onChanged}
      />,
    );

    await user.click(screen.getByTestId('shared-create-open'));
    await user.type(screen.getByTestId('shared-folder-name-input'), 'TeamShare');
    await user.click(screen.getByTestId('shared-folder-submit'));

    await waitFor(() => {
      expect(sharedWorkingFoldersApi.create).toHaveBeenCalledWith('proj-1', 'TeamShare');
    });
    await waitFor(() => {
      expect(refreshSpy).toHaveBeenCalled();
    });
    expect(onChanged).toHaveBeenCalled();

    window.removeEventListener('refresh-project-shared', refreshSpy);
  });

  it('removes a folder after the standard delete confirmation (D1: delete deletes)', async () => {
    const user = userEvent.setup();
    render(
      <SharedFoldersDialog
        isOpen
        onClose={vi.fn()}
        projectId="proj-1"
        folders={[folder]}
        canEdit
        onChanged={vi.fn().mockResolvedValue(undefined)}
      />,
    );

    await user.click(screen.getByTestId('shared-remove-folder-1'));
    const confirm = await screen.findByTestId('confirm');
    await user.click(confirm);

    await waitFor(() => {
      expect(sharedWorkingFoldersApi.remove).toHaveBeenCalledWith('proj-1', 'folder-1');
    });
  });

  it('opens the rename form from the context-menu entry point', () => {
    render(
      <SharedFoldersDialog
        isOpen
        onClose={vi.fn()}
        projectId="proj-1"
        folders={[folder]}
        canEdit
        onChanged={vi.fn()}
        initialRenameFolderId="folder-1"
      />,
    );

    expect(screen.getByTestId('shared-folder-name-input')).toHaveValue('TeamShare');
  });

  it('reconciles a folder and shows the per-notebook summary', async () => {
    const user = userEvent.setup();
    render(
      <SharedFoldersDialog
        isOpen
        onClose={vi.fn()}
        projectId="proj-1"
        folders={[folder]}
        canEdit
        onChanged={vi.fn().mockResolvedValue(undefined)}
      />,
    );

    await user.click(screen.getByTestId('shared-reconcile-folder-1'));

    await waitFor(() => {
      expect(sharedWorkingFoldersApi.reconcile).toHaveBeenCalledWith('proj-1', 'folder-1');
    });
    await waitFor(() => {
      expect(screen.getByTestId('shared-reconcile-summary')).toHaveTextContent('2/2');
    });
  });
});
