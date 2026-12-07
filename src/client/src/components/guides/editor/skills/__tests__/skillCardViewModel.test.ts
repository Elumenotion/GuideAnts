import { describe, expect, it } from 'vitest';
import { computeSkillGating } from '../skillGating';
import {
  buildSkillCardViewModel,
  countNotebookPayloadFiles,
  countSkillPayloadFiles,
  gatingBadgeClassName,
  isNotebookMaterializablePath,
  sourceBadgeClassName,
} from '../skillCardViewModel';

describe('skillCardViewModel', () => {
  const satisfiedGating = computeSkillGating(
    {
      requiresToolsets: [],
      requiresTools: [],
      fallbackForToolsets: [],
      fallbackForTools: [],
    },
    new Set<string>(),
    false,
  );

  it('maps source and gating states to badge classes', () => {
    expect(sourceBadgeClassName('Authored')).toContain('blue');
    expect(sourceBadgeClassName('Bootstrap')).toContain('sky');
    expect(sourceBadgeClassName('Imported')).toContain('gray');
    expect(gatingBadgeClassName(satisfiedGating)).toContain('green');
    expect(
      gatingBadgeClassName({
        ...satisfiedGating,
        satisfied: false,
      }),
    ).toContain('amber');
  });

  it('counts payload files and builds the card view model', () => {
    // Same shape the guide detail endpoint returns: Skills/<name>/<packagePath>.
    const files = [
      { relativePath: 'Skills/skill/references/guide.md' },
      { relativePath: 'Skills/skill/scripts/run.py' },
      { relativePath: 'Skills/skill/assets/logo.png' },
      { relativePath: 'Skills/skill/SKILL.md' },
    ];

    expect(countSkillPayloadFiles(files)).toBe(3);

    const viewModel = buildSkillCardViewModel('Authored', satisfiedGating, files);
    expect(viewModel).toEqual({
      sourceClassName: sourceBadgeClassName('Authored'),
      gatingClassName: gatingBadgeClassName(satisfiedGating),
      payloadFileCount: 3,
      gatingSummary: satisfiedGating.summary,
      catalogBadge: null,
      canPushToNotebooks: true,
    });
  });

  it('flags notebook materializable paths the way the server does', () => {
    expect(isNotebookMaterializablePath('Skills/arxiv/scripts/search.py')).toBe(true);
    expect(isNotebookMaterializablePath('Skills/arxiv/assets/template.md.tmpl')).toBe(true);
    expect(isNotebookMaterializablePath('Skills/arxiv/SKILL.md')).toBe(false);
    expect(isNotebookMaterializablePath('Skills/arxiv/references/guide.md')).toBe(false);
    expect(isNotebookMaterializablePath('notes.txt')).toBe(false);

    expect(countNotebookPayloadFiles([
      { relativePath: 'Skills/arxiv/scripts/a.py' },
      { relativePath: 'Skills/arxiv/references/guide.md' },
      { relativePath: 'Skills/arxiv/SKILL.md' },
    ])).toBe(1);
  });

  it('offers the notebook push only when there is a scripts/assets payload', () => {
    const withScripts = buildSkillCardViewModel('Imported', satisfiedGating, [
      { relativePath: 'Skills/arxiv/scripts/a.py' },
    ]);
    expect(withScripts.canPushToNotebooks).toBe(true);

    const manifestOnly = buildSkillCardViewModel('Imported', satisfiedGating, [
      { relativePath: 'Skills/arxiv/SKILL.md' },
      { relativePath: 'Skills/arxiv/references/guide.md' },
    ]);
    expect(manifestOnly.canPushToNotebooks).toBe(false);

    expect(buildSkillCardViewModel('Imported', satisfiedGating, []).canPushToNotebooks).toBe(false);
  });

  it('shows a catalog badge only for pinned store installs', () => {
    const local = buildSkillCardViewModel('Imported', satisfiedGating, []);
    expect(local.catalogBadge).toBeNull();

    const pinned = buildSkillCardViewModel(
      'Imported',
      satisfiedGating,
      [],
      { catalogSkillId: 'catalog-1', catalogVersion: 2, catalogCurrentVersion: 2 },
    );
    expect(pinned.catalogBadge).toEqual({ label: 'Store v2', className: expect.stringContaining('emerald') });

    const stale = buildSkillCardViewModel(
      'Imported',
      satisfiedGating,
      [],
      { catalogSkillId: 'catalog-1', catalogVersion: 1, catalogCurrentVersion: 3 },
    );
    expect(stale.catalogBadge?.label).toBe('Store v1 (update available)');
  });
});
