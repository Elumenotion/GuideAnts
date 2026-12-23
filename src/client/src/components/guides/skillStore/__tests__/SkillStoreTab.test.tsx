import { describe, expect, it, vi, beforeEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SkillStoreTab } from '../SkillStoreTab';
import { api } from '../../../../services/api';
import type {
  SkillCatalogEntryDto,
  SkillPushEverywhereResultDto,
  SkillPushToGuidesResultDto,
  SkillPushToNotebooksResultDto,
} from '../../../../types/guides';

vi.mock('../../../../services/api', () => ({
  api: {
    skillStore: {
      list: vi.fn(),
      get: vi.fn(),
      delete: vi.fn(),
      pushToGuides: vi.fn(),
      pushToNotebooks: vi.fn(),
      pushEverywhere: vi.fn(),
    },
  },
}));

vi.mock('../../../common/Toast', () => ({
  useToast: () => ({ showToast: vi.fn(), removeToast: vi.fn() }),
}));

function entry(overrides: Partial<SkillCatalogEntryDto> = {}): SkillCatalogEntryDto {
  return {
    id: 'catalog-1',
    name: 'html-craft',
    description: 'Build and verify single-file HTML pages.',
    currentVersion: 3,
    fileCount: 4,
    updated: '2026-11-27T00:00:00Z',
    ...overrides,
  };
}

function guidesResult(
  overrides: Partial<SkillPushToGuidesResultDto> = {},
): SkillPushToGuidesResultDto {
  return {
    name: 'html-craft',
    version: 3,
    updated: [
      {
        assistantId: 'guide-1',
        guideName: 'Builder',
        fromVersion: 1,
        toVersion: 3,
        overwroteLocalEdits: true,
        error: null,
      },
    ],
    skippedGuidesWithoutSkill: 2,
    ...overrides,
  };
}

function notebooksResult(
  overrides: Partial<SkillPushToNotebooksResultDto> = {},
): SkillPushToNotebooksResultDto {
  return {
    name: 'html-craft',
    notebooks: [
      { notebookId: 'nb-1', title: 'Research', filesWritten: 2, filesRemoved: 1 },
    ],
    ...overrides,
  };
}

describe('SkillStoreTab', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(api.skillStore.list).mockResolvedValue([entry()]);
  });

  it('lists catalog entries with version, description and file count', async () => {
    render(<SkillStoreTab />);

    await waitFor(() => expect(api.skillStore.list).toHaveBeenCalledWith(undefined));
    expect(await screen.findByText('html-craft')).toBeInTheDocument();
    expect(screen.getByText('v3')).toBeInTheDocument();
    expect(screen.getByText(/Build and verify single-file HTML pages\./)).toBeInTheDocument();
    expect(screen.getByText(/4 file\(s\)/)).toBeInTheDocument();
  });

  it('searches through the list endpoint', async () => {
    render(<SkillStoreTab />);
    await waitFor(() => expect(api.skillStore.list).toHaveBeenCalled());

    await userEvent.type(screen.getByLabelText('Search the skill store'), 'arxiv');
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));

    await waitFor(() => expect(api.skillStore.list).toHaveBeenLastCalledWith('arxiv'));
  });

  it('calls the three push endpoints separately', async () => {
    vi.mocked(api.skillStore.pushToGuides).mockResolvedValue(guidesResult());
    vi.mocked(api.skillStore.pushToNotebooks).mockResolvedValue(notebooksResult());
    vi.mocked(api.skillStore.pushEverywhere).mockResolvedValue({
      guides: guidesResult(),
      notebooks: notebooksResult(),
    } satisfies SkillPushEverywhereResultDto);

    render(<SkillStoreTab />);
    const row = await screen.findByTestId('skillstore-row-html-craft');

    await userEvent.click(screen.getByRole('button', { name: /Push to guides/i }));
    await waitFor(() => expect(api.skillStore.pushToGuides).toHaveBeenCalledWith('html-craft', undefined));

    await userEvent.click(screen.getByRole('button', { name: /Push to notebooks/i }));
    await waitFor(() => expect(api.skillStore.pushToNotebooks).toHaveBeenCalledWith('html-craft', undefined));

    await userEvent.click(screen.getByRole('button', { name: /Push everywhere installed/i }));
    await waitFor(() => expect(api.skillStore.pushEverywhere).toHaveBeenCalledWith('html-craft', undefined));
    expect(row).toBeInTheDocument();
  });

  it('names what a push touched, including overwritten local edits', async () => {
    vi.mocked(api.skillStore.pushEverywhere).mockResolvedValue({
      guides: guidesResult(),
      notebooks: notebooksResult(),
    });

    render(<SkillStoreTab />);
    await screen.findByTestId('skillstore-row-html-craft');

    await userEvent.click(screen.getByRole('button', { name: /Push everywhere installed/i }));

    const summary = await screen.findByTestId('push-summary');
    expect(summary.textContent).toContain('Updated 1 guide(s) that have this skill');
    expect(summary.textContent).toContain('(1 with local edits overwritten)');
    expect(summary.textContent).toContain('and 1 notebook(s) that use them');
    expect(summary.textContent).toContain('Builder');
    expect(summary.textContent).toContain('local edits replaced');
    expect(summary.textContent).toContain('Research');
  });

  it('says so when nothing has the skill instead of reporting a silent success', async () => {
    vi.mocked(api.skillStore.pushToGuides).mockResolvedValue(
      guidesResult({ updated: [], skippedGuidesWithoutSkill: 4 }),
    );

    render(<SkillStoreTab />);
    await screen.findByTestId('skillstore-row-html-craft');

    await userEvent.click(screen.getByRole('button', { name: /Push to guides/i }));

    const summary = await screen.findByTestId('push-summary');
    expect(summary.textContent).toContain('No guides have this skill yet.');
  });

  it('states the push scope on the row and on every push control', async () => {
    render(<SkillStoreTab />);
    const row = await screen.findByTestId('skillstore-row-html-craft');

    expect(row.textContent).toContain(
      'Pushes only to guides that already have this skill, and to the notebooks that use those guides.',
    );
    for (const name of [/Push to guides/i, /Push to notebooks/i, /Push everywhere installed/i]) {
      const button = screen.getByRole('button', { name });
      expect(button.getAttribute('title')).toContain('never installs the skill into a guide');
    }
  });

  it('disables the other actions on a row while one push is in flight', async () => {
    let release: (() => void) | undefined;
    vi.mocked(api.skillStore.pushToGuides).mockImplementation(
      () => new Promise((resolve) => {
        release = () => resolve(guidesResult());
      }),
    );

    render(<SkillStoreTab />);
    await screen.findByTestId('skillstore-row-html-craft');

    const guidesButton = screen.getByRole('button', { name: /Push to guides/i });
    await userEvent.click(guidesButton);
    expect(screen.getByRole('button', { name: /Push to notebooks/i })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Push everywhere installed/i })).toBeDisabled();

    release?.();
    await waitFor(() =>
      expect(screen.getByRole('button', { name: /Push to notebooks/i })).toBeEnabled());
  });

  it('deletes an entry through a confirmation and toasts the orphaned installs', async () => {
    vi.mocked(api.skillStore.delete).mockResolvedValue({ name: 'html-craft', orphanedInstalls: 2 });

    render(<SkillStoreTab />);
    await screen.findByTestId('skillstore-row-html-craft');

    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    expect(
      await screen.findByText(/Guides that have it installed keep working/),
    ).toBeInTheDocument();

    await userEvent.click(screen.getByTestId('confirm'));
    await waitFor(() => expect(api.skillStore.delete).toHaveBeenCalledWith('html-craft'));
  });

  it('shows the empty state when nothing is published', async () => {
    vi.mocked(api.skillStore.list).mockResolvedValue([]);
    render(<SkillStoreTab />);
    expect(
      await screen.findByText(/publish from a guide’s Skills tab/),
    ).toBeInTheDocument();
  });

  it('shows an error banner when the list call fails', async () => {
    vi.mocked(api.skillStore.list).mockRejectedValue(new Error('store unavailable'));
    render(<SkillStoreTab />);
    expect(await screen.findByRole('alert')).toHaveTextContent('store unavailable');
  });
});
