import { describe, expect, it, vi, beforeEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SkillStoreDetailPanel } from '../SkillStoreDetailPanel';
import { api } from '../../../../services/api';
import type { SkillCatalogDetailDto } from '../../../../types/guides';

vi.mock('../../../../services/api', () => ({
  api: { skillStore: { get: vi.fn() } },
}));

function detail(overrides: Partial<SkillCatalogDetailDto> = {}): SkillCatalogDetailDto {
  return {
    id: 'catalog-1',
    name: 'html-craft',
    description: 'Build and verify single-file HTML pages.',
    currentVersion: 3,
    contentHash: 'abc123',
    requiresToolsets: ['bash'],
    requiresTools: ['run_bash'],
    fallbackForToolsets: [],
    fallbackForTools: [],
    platforms: ['linux'],
    files: [
      { relativePath: 'SKILL.md', contentType: 'text/markdown', sizeBytes: 320 },
      { relativePath: 'scripts/build.sh', contentType: null, sizeBytes: 42 },
    ],
    versions: [3, 2, 1],
    updated: '2026-11-27T00:00:00Z',
    ...overrides,
  };
}

describe('SkillStoreDetailPanel', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(api.skillStore.get).mockResolvedValue(detail());
  });

  it('renders gating fields, content hash and the file list', async () => {
    render(<SkillStoreDetailPanel skillName="html-craft" onClose={vi.fn()} />);

    await waitFor(() => expect(api.skillStore.get).toHaveBeenCalledWith('html-craft', undefined));
    expect(await screen.findByText('Build and verify single-file HTML pages.')).toBeInTheDocument();
    expect(screen.getByText('bash')).toBeInTheDocument();
    expect(screen.getByText('run_bash')).toBeInTheDocument();
    expect(screen.getByText('linux')).toBeInTheDocument();
    expect(screen.getByText('abc123')).toBeInTheDocument();
    expect(screen.getByText('scripts/build.sh')).toBeInTheDocument();
    expect(screen.getByText('42 B')).toBeInTheDocument();
    // fallbackForToolsets and fallbackForTools are both empty in the fixture.
    expect(screen.getAllByText('—')).toHaveLength(2);
  });

  it('re-fetches the selected version', async () => {
    render(<SkillStoreDetailPanel skillName="html-craft" onClose={vi.fn()} />);
    await waitFor(() => expect(api.skillStore.get).toHaveBeenCalled());

    await userEvent.selectOptions(screen.getByLabelText('Version'), '2');

    await waitFor(() => expect(api.skillStore.get).toHaveBeenLastCalledWith('html-craft', 2));
  });

  it('closes on request', async () => {
    const onClose = vi.fn();
    render(<SkillStoreDetailPanel skillName="html-craft" onClose={onClose} />);
    await screen.findByTestId('skill-store-detail');

    await userEvent.click(screen.getByLabelText('Close skill detail'));
    expect(onClose).toHaveBeenCalled();
  });

  it('surfaces a failed read', async () => {
    vi.mocked(api.skillStore.get).mockRejectedValue(new Error('not found'));
    render(<SkillStoreDetailPanel skillName="gone" onClose={vi.fn()} />);
    expect(await screen.findByRole('alert')).toHaveTextContent('not found');
  });
});
