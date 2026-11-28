import { describe, expect, it } from 'vitest';
import {
  catalogBadgeClassName,
  catalogBadgeLabel,
  catalogBadgeState,
  canUpdateFromCatalog,
  isLocalSkillConflict,
} from '../skillStoreHelpers';
import type { AssistantSkillDto, SkillCatalogEntryDto } from '../../../../../types/guides';

function skill(overrides: Partial<AssistantSkillDto> = {}): AssistantSkillDto {
  return {
    name: 'html-craft',
    description: 'Build and verify HTML pages.',
    enabled: true,
    displayOrder: 0,
    source: 'Imported',
    files: [],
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
    name: 'html-craft',
    description: 'Build and verify HTML pages.',
    currentVersion: 3,
    fileCount: 2,
    updated: '2026-11-27T00:00:00Z',
    ...overrides,
  };
}

describe('catalogBadgeState', () => {
  it('reports local when there is no pin', () => {
    expect(catalogBadgeState(skill())).toBe('local');
    expect(catalogBadgeState(skill({ catalogSkillId: 'x', catalogVersion: null }))).toBe('local');
  });

  it('reports installed when pinned to the newest version', () => {
    const pinned = skill({ catalogSkillId: 'catalog-1', catalogVersion: 3, catalogCurrentVersion: 3 });
    expect(catalogBadgeState(pinned)).toBe('installed');
    expect(catalogBadgeLabel('installed', pinned)).toBe('Store v3');
    expect(canUpdateFromCatalog(pinned)).toBe(false);
  });

  it('offers an update only when the catalog is newer', () => {
    const stale = skill({ catalogSkillId: 'catalog-1', catalogVersion: 1, catalogCurrentVersion: 3 });
    expect(catalogBadgeState(stale)).toBe('update-available');
    expect(canUpdateFromCatalog(stale)).toBe(true);
  });

  it('reports modified when the entry has gone from the catalog', () => {
    const orphan = skill({ catalogSkillId: 'catalog-1', catalogVersion: 1, catalogCurrentVersion: null });
    expect(catalogBadgeState(orphan)).toBe('modified');
    expect(catalogBadgeLabel('modified', orphan)).toBe('Store (modified locally)');
  });

  it('gives every state its own badge class', () => {
    const classes = (['local', 'installed', 'update-available', 'modified'] as const)
      .map((state) => catalogBadgeClassName(state));
    expect(new Set(classes).size).toBe(4);
  });
});

describe('isLocalSkillConflict', () => {
  it('is false when the skill is not present', () => {
    expect(isLocalSkillConflict(entry(), [])).toBe(false);
  });

  it('is true for a same-named local skill', () => {
    expect(isLocalSkillConflict(entry(), [skill()])).toBe(true);
  });

  it('is false for a pinned install of the same catalog entry', () => {
    const pinned = skill({ catalogSkillId: 'catalog-1', catalogVersion: 1, catalogCurrentVersion: 3 });
    expect(isLocalSkillConflict(entry(), [pinned])).toBe(false);
  });

  it('is true when the same name points at a different catalog entry', () => {
    const pinned = skill({ catalogSkillId: 'other', catalogVersion: 1, catalogCurrentVersion: 1 });
    expect(isLocalSkillConflict(entry(), [pinned])).toBe(true);
  });
});
