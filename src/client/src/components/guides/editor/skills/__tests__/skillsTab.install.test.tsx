import { describe, expect, it, vi, beforeEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SkillsTab } from '../SkillsTab';
import { api } from '../../../../../services/api';
import type { AssistantSkillDto, SkillCatalogEntryDto } from '../../../../../types/guides';

vi.mock('../../../../../services/api', () => ({
  api: {
    guides: {
      assistants: {
        installSkill: vi.fn(),
        updateSkillFromStore: vi.fn(),
        pushSkillToNotebooks: vi.fn(),
      },
    },
    skillStore: {
      list: vi.fn(),
      package: vi.fn(),
      publish: vi.fn(),
    },
  },
}));

const mockShowToast = vi.hoisted(() => vi.fn());

vi.mock('../../../../common/Toast', () => ({
  useToast: () => ({ showToast: mockShowToast, removeToast: vi.fn() }),
}));

vi.mock('react-router', () => ({ useNavigate: () => vi.fn() }));

function skill(overrides: Partial<AssistantSkillDto> = {}): AssistantSkillDto {
  return {
    name: 'html-craft',
    description: 'Build and verify single-file HTML pages.',
    enabled: true,
    displayOrder: 0,
    source: 'Imported',
    files: [
      {
        id: 'file-1',
        folderKind: 'Skill',
        relativePath: 'Skills/html-craft/scripts/build.sh',
        created: '2026-11-27T00:00:00Z',
      },
    ],
    requiresToolsets: [],
    requiresTools: [],
    fallbackForToolsets: [],
    fallbackForTools: [],
    ...overrides,
  };
}

function entry(overrides: Partial<SkillCatalogEntryDto> = {}): SkillCatalogEntryDto {
  return {
    id: 'catalog-1',
    name: 'host-ssh',
    description: 'Run commands on remote hosts.',
    currentVersion: 2,
    fileCount: 3,
    updated: '2026-11-27T00:00:00Z',
    ...overrides,
  };
}

function renderTab(assistantId?: string, skills: AssistantSkillDto[] = []) {
  return render(
    <SkillsTab
      projectId="project-1"
      assistantId={assistantId}
      skills={skills}
      pendingSkillUploads={[]}
      selectedToolTypes={[]}
      hasCodeInterpreterFiles={false}
      toolAssignments={[]}
      onSkillsChange={vi.fn()}
      onPendingSkillUploadsChange={vi.fn()}
    />,
  );
}

describe('SkillsTab save gate', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('offers no add controls and asks to save first when the guide has no id', () => {
    renderTab(undefined);

    expect(screen.getByText(/Save the guide to add skills/i)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Import SKILL\.md/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Author skill/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Create assistant from skill/i })).not.toBeInTheDocument();
  });

  it('offers import and authoring once the guide is saved', () => {
    renderTab('assistant-1');

    expect(screen.getByRole('button', { name: /Import SKILL\.md/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Author skill/i })).toBeInTheDocument();
    expect(screen.queryByText(/Save the guide to add skills/i)).not.toBeInTheDocument();
  });
});

describe('SkillsTab store install', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    // The import dialog's store panel loads the catalog on mount.
    vi.mocked(api.skillStore.list).mockResolvedValue([entry()]);
  });

  it('calls the install endpoint, not the package staging path, and merges the returned DTO', async () => {
    const installed = skill({
      name: 'host-ssh',
      catalogSkillId: 'catalog-1',
      catalogVersion: 2,
      catalogCurrentVersion: 2,
    });
    vi.mocked(api.guides.assistants.installSkill).mockResolvedValue(installed);

    const onSkillsChange = vi.fn();
    const onSkillInstalled = vi.fn();
    // A local copy of the same name is what makes the store row offer Overwrite.
    const localCopy = skill({ name: 'host-ssh', catalogSkillId: null, catalogVersion: null });
    render(
      <SkillsTab
        projectId="project-1"
        assistantId="assistant-1"
        skills={[localCopy]}
        pendingSkillUploads={[]}
        selectedToolTypes={[]}
        hasCodeInterpreterFiles={false}
        toolAssignments={[]}
        onSkillsChange={onSkillsChange}
        onPendingSkillUploadsChange={vi.fn()}
        onSkillInstalled={onSkillInstalled}
      />,
    );

    await userEvent.click(screen.getByRole('button', { name: /Import SKILL\.md/i }));
    await waitFor(() => expect(screen.getByText(/From the skill store/i)).toBeInTheDocument());

    await userEvent.click(screen.getByRole('button', { name: 'Search' }));

    const installButton = await screen.findByRole('button', { name: 'Overwrite' });
    await userEvent.click(installButton);

    await waitFor(() =>
      expect(api.guides.assistants.installSkill).toHaveBeenCalledWith(
        'assistant-1',
        'host-ssh',
        undefined,
        true,
      ));
    expect(api.skillStore.package).not.toHaveBeenCalled();
    expect(onSkillInstalled).toHaveBeenCalledTimes(1);
    expect(onSkillInstalled).toHaveBeenCalledWith(installed);
    expect(onSkillsChange).toHaveBeenCalledTimes(1);
    expect(onSkillsChange.mock.calls[0][0]).toEqual([installed]);
  });

  it('reports the conflict when the name exists as a local skill', async () => {
    vi.mocked(api.guides.assistants.installSkill).mockRejectedValue(
      new Error("Skill 'host-ssh' already exists on this assistant."),
    );

    renderTab('assistant-1', [skill({ name: 'host-ssh' })]);
    await userEvent.click(screen.getByRole('button', { name: /Import SKILL\.md/i }));
    await waitFor(() => expect(screen.getByText(/From the skill store/i)).toBeInTheDocument());

    await userEvent.click(screen.getByRole('button', { name: 'Search' }));

    await userEvent.click(await screen.findByRole('button', { name: 'Overwrite' }));

    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('already in this guide');
  });
});

describe('SkillsTab guide-side notebook push', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('pushes the saved skill to this guide’s notebooks and reports the count', async () => {
    vi.mocked(api.guides.assistants.pushSkillToNotebooks).mockResolvedValue({
      name: 'html-craft',
      notebooks: [
        { notebookId: 'nb-1', title: 'Research', filesWritten: 1, filesRemoved: 0 },
      ],
    });

    renderTab('assistant-1', [skill()]);

    await userEvent.click(screen.getByRole('button', { name: /Push html-craft to the notebooks/i }));

    await waitFor(() =>
      expect(api.guides.assistants.pushSkillToNotebooks).toHaveBeenCalledWith(
        'assistant-1',
        'html-craft',
      ));
    expect(mockShowToast).toHaveBeenCalledWith(
      expect.objectContaining({
        title: 'Updated 1 notebook(s) that use this guide',
      }),
    );
  });

  it('says honestly when no notebook uses the guide yet', async () => {
    vi.mocked(api.guides.assistants.pushSkillToNotebooks).mockResolvedValue({
      name: 'html-craft',
      notebooks: [],
    });

    renderTab('assistant-1', [skill()]);

    await userEvent.click(screen.getByRole('button', { name: /Push html-craft to the notebooks/i }));

    expect(mockShowToast).toHaveBeenCalledWith(
      expect.objectContaining({ title: 'No notebooks use this guide yet' }),
    );
  });

  it('hides the action for a skill with no scripts or assets payload', () => {
    const manifestOnly = skill({ files: [] });
    renderTab('assistant-1', [manifestOnly]);

    expect(
      screen.queryByRole('button', { name: /Push html-craft to the notebooks/i }),
    ).not.toBeInTheDocument();
  });
});
