import type { SkillSourceKind } from '../../../../types/guides';
import type { SkillGatingResult } from './skillGating';
import { catalogBadgeClassName, catalogBadgeLabel, catalogBadgeState } from './skillStoreHelpers';

export function sourceBadgeClassName(source: SkillSourceKind): string {
  switch (source) {
    case 'Authored':
      return 'bg-blue-100 text-blue-800';
    case 'Bootstrap':
      return 'bg-sky-100 text-sky-800';
    default:
      return 'bg-gray-100 text-gray-700';
  }
}

export function gatingBadgeClassName(gating: SkillGatingResult): string {
  return gating.satisfied ? 'bg-green-100 text-green-800' : 'bg-amber-100 text-amber-900';
}

/** Server-side rule (SkillNotebookMaterializer.IsMaterializablePayloadPath): only scripts/ and
assets/ under Skills/<name>/ are copied into a notebook. SKILL.md and references/ are live-read. */
export function isNotebookMaterializablePath(relativePath: string): boolean {
  const parts = relativePath.replace(/\\/g, '/').split('/');
  const skillsAt = parts.findIndex((part) => part.toLowerCase() === 'skills');
  if (skillsAt < 0 || parts.length < skillsAt + 3) {
    return false;
  }

  const payloadFolder = parts[skillsAt + 2];
  return payloadFolder.toLowerCase() === 'scripts' || payloadFolder.toLowerCase() === 'assets';
}

export function countNotebookPayloadFiles(files: { relativePath: string }[]): number {
  return files.filter((file) => isNotebookMaterializablePath(file.relativePath)).length;
}

export function countSkillPayloadFiles(files: { relativePath: string }[]): number {
  return files.filter((file) => {
    const path = file.relativePath.replace(/\\/g, '/');
    return path.includes('/references/')
      || path.includes('/scripts/')
      || path.includes('/assets/');
  }).length;
}

export interface SkillCardViewModel {
  sourceClassName: string;
  gatingClassName: string;
  payloadFileCount: number;
  gatingSummary: string;
  /** Catalog badge; null when the skill is purely local. */
  catalogBadge: { label: string; className: string } | null;
  /** True when the skill has at least one scripts/ or assets/ file to re-materialize. */
  canPushToNotebooks: boolean;
}

export function buildSkillCardViewModel(
  source: SkillSourceKind,
  gating: SkillGatingResult,
  files: { relativePath: string }[],
  catalog?: {
    catalogSkillId?: string | null;
    catalogVersion?: number | null;
    catalogCurrentVersion?: number | null;
  },
): SkillCardViewModel {
  const state = catalogBadgeState(catalog ?? {});
  return {
    sourceClassName: sourceBadgeClassName(source),
    gatingClassName: gatingBadgeClassName(gating),
    payloadFileCount: countSkillPayloadFiles(files),
    gatingSummary: gating.summary,
    catalogBadge: state === 'local'
      ? null
      : {
          label: catalogBadgeLabel(state, catalog ?? {}),
          className: catalogBadgeClassName(state),
        },
    canPushToNotebooks: countNotebookPayloadFiles(files) > 0,
  };
}
