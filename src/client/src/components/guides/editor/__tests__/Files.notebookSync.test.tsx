import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '../../../../test/test-utils';
import { api } from '../../../../services/api';
import { Files } from '../Files';
import type { FileDto } from '../../../../types/guides';

vi.mock('../../../../services/api');

const noop = () => {};

const notebookFile: FileDto = {
  id: 'file-1',
  folderKind: 'CodeInterpreter',
  relativePath: 'data.csv',
  created: '2026-01-01T00:00:00Z',
};

const referenceFile: FileDto = {
  id: 'file-2',
  folderKind: 'VectorStore',
  vectorStoreName: 'default',
  relativePath: 'reference.md',
  created: '2026-01-01T00:00:00Z',
};

const baseProps = {
  existingFiles: [] as FileDto[],
  newFiles: [] as any[],
  onExistingFilesChange: noop,
  onNewFilesChange: noop,
};

describe('Files - Notebook Files sync to notebooks', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('renders the sync button for a saved guide', () => {
    render(
      <Files
        {...baseProps}
        existingFiles={[notebookFile]}
        guideId="guide-1"
      />
    );
    expect(
      screen.getByRole('button', { name: /sync this guide's or assistant's notebook files to the notebooks that use it/i })
    ).toBeTruthy();
  });

  it('does not render the sync button when the guide is unsaved', () => {
    render(<Files {...baseProps} existingFiles={[notebookFile]} />);
    expect(
      screen.queryByRole('button', { name: /sync this guide's or assistant's notebook files to the notebooks that use it/i })
    ).toBeNull();
  });

  it('renders the sync button for a saved guide even with zero saved notebook files', () => {
    // An unconfigured guide still needs the button to clear stale files from notebooks.
    render(<Files {...baseProps} guideId="guide-1" />);
    expect(
      screen.getByRole('button', { name: /sync this guide's or assistant's notebook files to the notebooks that use it/i })
    ).toBeTruthy();
  });

  it('calls the sync endpoint and reports the notebook count on success', async () => {
    const syncNotebookFiles = vi.mocked(api.guides.assistants.syncNotebookFiles);
    syncNotebookFiles.mockResolvedValue({
      name: 'Notebook Files',
      notebooks: [
        {
          notebookId: 'nb-1',
          title: 'My notebook',
          filesWritten: 2,
          filesRemoved: 1,
        },
      ],
    });

    render(
      <Files {...baseProps} existingFiles={[notebookFile, referenceFile]} guideId="guide-1" />
    );

    const button = await screen.findByRole('button', { name: /sync this guide's or assistant's notebook files to the notebooks that use it/i });
    button.click();

    expect(syncNotebookFiles).toHaveBeenCalledWith('guide-1');
    expect(
      await screen.findByText(/Updated 1 notebook\(s\) that use this guide/i)
    ).toBeTruthy();
  });

  it('reports a plain message when the guide has no notebooks yet', async () => {
    vi.mocked(api.guides.assistants.syncNotebookFiles).mockResolvedValue({
      name: 'Notebook Files',
      notebooks: [],
    });

    render(<Files {...baseProps} existingFiles={[notebookFile]} guideId="guide-1" />);

    const button = await screen.findByRole('button', { name: /sync this guide's or assistant's notebook files to the notebooks that use it/i });
    button.click();

    expect(
      await screen.findByText(/No notebooks use this guide yet/i)
    ).toBeTruthy();
  });

  it('shows an error toast when the request fails', async () => {
    vi.mocked(api.guides.assistants.syncNotebookFiles).mockRejectedValue(
      new Error('boom')
    );

    render(<Files {...baseProps} existingFiles={[notebookFile]} guideId="guide-1" />);

    const button = await screen.findByRole('button', { name: /sync this guide's or assistant's notebook files to the notebooks that use it/i });
    button.click();

    expect(
      await screen.findByText(/Sync to notebooks failed/i)
    ).toBeTruthy();
  });
});

describe('Files - indexing status badge', () => {
  it('shows a "Not indexed" badge for a completed but unindexed reference file', () => {
    const file: FileDto = {
      ...referenceFile,
      markdownShadow: {
        id: 's1',
        originalAssistantFileId: 'file-2',
        contentHash: 'h',
        fileSize: 1,
        status: 'Completed' as any,
        errorMessage: 'Embedding service down',
        isIndexed: false,
        created: '2026-01-01T00:00:00Z',
      },
    };
    render(<Files {...baseProps} existingFiles={[file]} />);
    const badge = screen.getByText('Not indexed');
    expect(badge).toBeInTheDocument();
    expect(badge.closest('[title]')).toHaveAttribute('title', 'Embedding service down');
  });
});
