import type {
  AssistantSkillDto,
  SkillCatalogEntryDto,
} from '../../../../types/guides';

export type CatalogBadgeState = 'local' | 'installed' | 'update-available' | 'modified';

/**
 * Badge for a skill card. The server clears a pin as soon as local bytes drift from the pinned
 * snapshot, so 'modified' only appears transiently between an edit and the next save.
 */
export function catalogBadgeState(skill: {
  catalogSkillId?: string | null;
  catalogVersion?: number | null;
  catalogCurrentVersion?: number | null;
}): CatalogBadgeState {
  if (!skill.catalogSkillId || skill.catalogVersion == null) {
    return 'local';
  }
  const current = skill.catalogCurrentVersion;
  if (current == null) {
    return 'modified';
  }
  return current > skill.catalogVersion ? 'update-available' : 'installed';
}

export function catalogBadgeLabel(state: CatalogBadgeState, skill: {
  catalogVersion?: number | null;
}): string {
  switch (state) {
    case 'installed':
      return `Store v${skill.catalogVersion}`;
    case 'update-available':
      return `Store v${skill.catalogVersion} (update available)`;
    case 'modified':
      return 'Store (modified locally)';
    default:
      return 'Local';
  }
}

export function catalogBadgeClassName(state: CatalogBadgeState): string {
  switch (state) {
    case 'installed':
      return 'bg-emerald-100 text-emerald-800';
    case 'update-available':
      return 'bg-amber-100 text-amber-900';
    case 'modified':
      return 'bg-violet-100 text-violet-800';
    default:
      return 'bg-gray-100 text-gray-700';
  }
}

export function canUpdateFromCatalog(skill: AssistantSkillDto): boolean {
  return catalogBadgeState(skill) === 'update-available';
}

export function isLocalSkillConflict(
  entry: SkillCatalogEntryDto,
  skills: AssistantSkillDto[],
): boolean {
  const existing = skills.find((skill) => skill.name === entry.name);
  if (!existing) {
    return false;
  }
  // A pinned install of the same entry is a reinstall, not a conflict.
  return existing.catalogSkillId !== entry.id;
}
