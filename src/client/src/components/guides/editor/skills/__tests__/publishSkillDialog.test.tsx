import { describe, expect, it, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import { PublishSkillDialog } from '../PublishSkillDialog';
import { api } from '../../../../../services/api';
import type { AssistantSkillDto, SkillCatalogDetailDto } from '../../../../../types/guides';

vi.mock('../../../../../services/api', () => ({
  api: {
    skillStore: {
      get: vi.fn(),
      publish: vi.fn(),
    },
  },
}));

vi.mock('react-icons/fa', () => ({
  FaSpinner: () => null,
  FaStore: () => null,
}));

function skill(overrides: Partial<AssistantSkillDto> = {}): AssistantSkillDto {
  return {
    name: 'qa-sample-skill',
    description: 'A sample QA skill.',
    enabled: true,
    displayOrder: 0,
    source: 'Imported',
    files: [
      {
        id: 'file-1',
        folderKind: 'Skill',
        relativePath: 'Skills/qa-sample-skill/SKILL.md',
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

function detail(overrides: Partial<SkillCatalogDetailDto> = {}): SkillCatalogDetailDto {
  return {
    id: 'catalog-1',
    name: 'qa-sample-skill',
    description: 'A sample QA skill.',
    currentVersion: 4,
    contentHash: 'abc',
    requiresToolsets: [],
    requiresTools: [],
    fallbackForToolsets: [],
    fallbackForTools: [],
    platforms: [],
    files: [],
    versions: [1, 2, 3, 4],
    updated: '2026-11-27T00:00:00Z',
    ...overrides,
  };
}

function renderDialog(skillArg: AssistantSkillDto) {
  return render(
    <PublishSkillDialog
      isOpen
      assistantId="assistant-1"
      skill={skillArg}
      onClose={vi.fn()}
      onPublished={vi.fn()}
    />,
  );
}

describe('PublishSkillDialog catalog entry label', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('shows the concrete next version for an existing store entry, even when the local skill is unpinned', async () => {
    // The defect case: locally unpinned (no catalogSkillId) but the store already holds the name.
    vi.mocked(api.skillStore.get).mockResolvedValue(detail());
    renderDialog(skill({ catalogSkillId: null, catalogVersion: null }));

    expect(api.skillStore.get).toHaveBeenCalledWith('qa-sample-skill');
    expect(await screen.findByText('Existing entry, next version (v5)')).toBeInTheDocument();
    expect(screen.queryByText('New entry at v1')).not.toBeInTheDocument();
  });

  it('shows a new v1 entry only when the store lookup returns 404', async () => {
    const notFound = new Error('Not Found');
    (notFound as { status?: number }).status = 404;
    vi.mocked(api.skillStore.get).mockRejectedValue(notFound);
    renderDialog(skill({ catalogSkillId: null, catalogVersion: null }));

    expect(await screen.findByText('New entry at v1')).toBeInTheDocument();
  });

  it('falls back to the conservative label when the store lookup fails for an unknown reason', async () => {
    vi.mocked(api.skillStore.get).mockRejectedValue(new Error('store unavailable'));
    renderDialog(skill({ catalogSkillId: null, catalogVersion: null }));

    expect(
      await screen.findByText('Store check failed \u2014 this may create a new version of an existing entry'),
    ).toBeInTheDocument();
  });

  it('computes the next version from the current version when no version list is present', async () => {
    vi.mocked(api.skillStore.get).mockResolvedValue(detail({ versions: [], currentVersion: 3 }));
    renderDialog(skill());

    expect(await screen.findByText('Existing entry, next version (v4)')).toBeInTheDocument();
  });

  it('renders a checking state until the store lookup resolves', () => {
    // A promise that never settles keeps the component in the loading branch.
    vi.mocked(api.skillStore.get).mockImplementation(() => new Promise(() => {}));
    renderDialog(skill());

    expect(screen.getByText('Checking the store\u2026')).toBeInTheDocument();
  });
});
