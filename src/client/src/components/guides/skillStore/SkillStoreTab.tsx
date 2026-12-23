import { useCallback, useEffect, useState } from 'react';
import { FaSearch, FaSpinner, FaStore } from 'react-icons/fa';
import { api } from '../../../services/api';
import type {
  SkillCatalogEntryDto,
  SkillPushEverywhereResultDto,
  SkillPushToGuidesResultDto,
  SkillPushToNotebooksResultDto,
} from '../../../types/guides';
import { useToast } from '../../common/Toast';
import { ConfirmationDialog } from '../../common/ConfirmationDialog';
import { SkillStoreDetailPanel } from './SkillStoreDetailPanel';

/** Wording of the push scope (R7a). Shown statically and repeated on every push control. */
const PUSH_SCOPE_COPY =
  'Pushes only to guides that already have this skill, and to the notebooks that use those guides. '
  + 'It never installs the skill into a guide that doesn’t have it.';

type PushKind = 'guides' | 'notebooks' | 'everywhere';

interface PushSummary {
  name: string;
  kind: PushKind;
  guides: SkillPushToGuidesResultDto | null;
  notebooks: SkillPushToNotebooksResultDto | null;
}

function guidesSummary(result: SkillPushToGuidesResultDto): string {
  const overwritten = result.updated.filter((g) => g.overwroteLocalEdits).length;
  return `Updated ${result.updated.length} guide(s) that have this skill`
    + ` (${overwritten} with local edits overwritten)`;
}

function notebooksSummary(result: SkillPushToNotebooksResultDto): string {
  return `and ${result.notebooks.length} notebook(s) that use them`;
}

function summaryText(summary: PushSummary): string {
  if (summary.kind === 'guides' && summary.guides) {
    return summary.guides.updated.length === 0
      ? 'No guides have this skill yet.'
      : guidesSummary(summary.guides);
  }
  if (summary.kind === 'notebooks' && summary.notebooks) {
    return summary.notebooks.notebooks.length === 0
      ? 'No notebooks use a guide that has this skill yet.'
      : `Updated ${summary.notebooks.notebooks.length} notebook(s) that use a guide with this skill.`;
  }
  if (summary.kind === 'everywhere' && summary.guides && summary.notebooks) {
    if (summary.guides.updated.length === 0 && summary.notebooks.notebooks.length === 0) {
      return 'No guides have this skill yet, so no notebooks were updated.';
    }
    return `${guidesSummary(summary.guides)} ${notebooksSummary(summary.notebooks)}.`;
  }
  return '';
}

/**
 * The global skill store: browse and search the catalog, view an entry, delete an entry, and run
 * the three push actions. Every push is an explicit click and is existence-scoped - it updates the
 * places that already have the skill and installs nothing anywhere new.
 *
 * teamId: when set (team surfaces) the push actions are scoped to that team's guides - their
 * notebooks included - so a team admin never pushes into another team's or a global guide.
 */
export function SkillStoreTab({ teamId }: { teamId?: string } = {}) {
  const { showToast } = useToast();
  const [search, setSearch] = useState('');
  const [entries, setEntries] = useState<SkillCatalogEntryDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<{ name: string; kind: PushKind | 'delete' | 'list' } | null>(null);
  const [summary, setSummary] = useState<PushSummary | null>(null);
  const [detailName, setDetailName] = useState<string | null>(null);
  const [deleteTarget, setDeleteTarget] = useState<SkillCatalogEntryDto | null>(null);

  const load = useCallback(async (term: string) => {
    setLoading(true);
    setError(null);
    try {
      setEntries(await api.skillStore.list(term || undefined));
    } catch (loadError) {
      setError(loadError instanceof Error ? loadError.message : 'Failed to load the skill store.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load('');
  }, [load]);

  const runPush = async (entry: SkillCatalogEntryDto, kind: PushKind) => {
    setBusy({ name: entry.name, kind });
    setSummary(null);
    setError(null);
    try {
      if (kind === 'guides') {
        const guides = await api.skillStore.pushToGuides(entry.name, teamId);
        setSummary({ name: entry.name, kind, guides, notebooks: null });
      } else if (kind === 'notebooks') {
        const notebooks = await api.skillStore.pushToNotebooks(entry.name, teamId);
        setSummary({ name: entry.name, kind, guides: null, notebooks });
      } else {
        const result: SkillPushEverywhereResultDto = await api.skillStore.pushEverywhere(entry.name, teamId);
        setSummary({ name: entry.name, kind, guides: result.guides, notebooks: result.notebooks });
      }
    } catch (pushError) {
      setError(pushError instanceof Error ? pushError.message : 'Push failed.');
    } finally {
      setBusy(null);
    }
  };

  const confirmDelete = async () => {
    if (!deleteTarget) return;
    setBusy({ name: deleteTarget.name, kind: 'delete' });
    try {
      const result = await api.skillStore.delete(deleteTarget.name);
      showToast({
        type: 'success',
        title: `Deleted "${deleteTarget.name}" from the skill store`,
        message: `${result.orphanedInstalls} install(s) keep working as local skills.`,
      });
      setDeleteTarget(null);
      await load(search);
    } catch (deleteError) {
      setError(deleteError instanceof Error ? deleteError.message : 'Delete failed.');
      setDeleteTarget(null);
    } finally {
      setBusy(null);
    }
  };

  const isBusy = (name: string) => busy?.name === name;

  return (
    <div className="space-y-4" data-tour-id="skillstore.section">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h2 className="text-lg font-semibold text-gray-900">Skill store</h2>
          <p className="text-sm text-gray-600">
            Skills published from guides. Pushes update the places that already have the skill.
          </p>
        </div>
        <div className="flex w-full gap-2 sm:w-auto">
          <input
            type="search"
            value={search}
            placeholder="Search skills"
            onChange={(event) => setSearch(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter') {
                event.preventDefault();
                void load(search);
              }
            }}
            className="w-full rounded-md border border-gray-300 px-3 py-2 text-sm sm:w-72"
            aria-label="Search the skill store"
          />
          <button
            type="button"
            onClick={() => void load(search)}
            disabled={loading}
            className="inline-flex items-center gap-2 rounded-md border border-gray-300 px-3 py-2 text-sm text-gray-700 hover:bg-gray-50 disabled:opacity-50"
          >
            {loading ? <FaSpinner className="h-3 w-3 animate-spin" /> : <FaSearch className="h-3 w-3" />}
            Search
          </button>
        </div>
      </div>

      {error && (
        <div
          className="rounded-md border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700"
          role="alert"
        >
          {error}
        </div>
      )}

      {summary && (
        <div
          className="rounded-md border border-blue-200 bg-blue-50 px-3 py-2 text-sm text-blue-900"
          data-testid="push-summary"
        >
          <p className="font-medium">{summaryText(summary)}</p>
          {summary.guides && summary.guides.updated.length > 0 && (
            <ul className="mt-2 space-y-1">
              {summary.guides.updated.map((guide) => (
                <li key={guide.assistantId} className="text-xs">
                  {guide.guideName}: v{guide.fromVersion ?? 'local'} → v{guide.toVersion}
                  {guide.overwroteLocalEdits ? ' (local edits replaced)' : ''}
                  {guide.error ? ` — failed: ${guide.error}` : ''}
                </li>
              ))}
            </ul>
          )}
          {summary.notebooks && summary.notebooks.notebooks.length > 0 && (
            <ul className="mt-2 space-y-1">
              {summary.notebooks.notebooks.map((notebook) => (
                <li key={notebook.notebookId} className="text-xs">
                  {notebook.title}: {notebook.filesWritten} written, {notebook.filesRemoved} removed
                </li>
              ))}
            </ul>
          )}
        </div>
      )}

      {loading ? (
        <div className="flex items-center justify-center py-10">
          <LoadingSpinnerLabel />
        </div>
      ) : entries.length === 0 ? (
        <div className="rounded-lg border border-dashed border-gray-300 bg-white p-8 text-center">
          <FaStore className="mx-auto h-6 w-6 text-gray-400" />
          <p className="mt-2 text-sm text-gray-600">
            No published skills yet — publish from a guide’s Skills tab
          </p>
        </div>
      ) : (
        <ul className="space-y-3">
          {entries.map((entry) => (
            <li
              key={entry.id}
              className="rounded-lg border border-gray-200 bg-white p-4"
              data-testid={`skillstore-row-${entry.name}`}
            >
              <div className="flex items-start justify-between gap-4">
                <div className="min-w-0">
                  <p className="truncate text-sm font-medium text-gray-900">
                    {entry.name}
                    <span className="ml-2 rounded bg-gray-100 px-1.5 py-0.5 text-xs text-gray-600">
                      v{entry.currentVersion}
                    </span>
                  </p>
                  <p className="mt-0.5 line-clamp-2 text-sm text-gray-600">{entry.description}</p>
                  <p className="mt-1 text-xs text-gray-500">
                    {entry.fileCount} file(s) · updated {new Date(entry.updated).toLocaleDateString()}
                  </p>
                </div>
                <button
                  type="button"
                  onClick={() => setDetailName(entry.name)}
                  className="shrink-0 rounded-md border border-gray-300 px-3 py-1.5 text-sm text-gray-700 hover:bg-gray-50"
                >
                  Detail
                </button>
              </div>

              <div className="mt-3 flex flex-wrap items-center gap-2">
                <button
                  type="button"
                  onClick={() => void runPush(entry, 'guides')}
                  disabled={isBusy(entry.name)}
                  className="rounded-md border border-blue-200 bg-white px-3 py-1.5 text-sm text-blue-700 hover:bg-blue-50 disabled:opacity-50"
                  title={PUSH_SCOPE_COPY}
                  aria-label={`Push to guides — ${entry.name}. ${PUSH_SCOPE_COPY}`}
                >
                  Push to guides
                </button>
                <button
                  type="button"
                  onClick={() => void runPush(entry, 'notebooks')}
                  disabled={isBusy(entry.name)}
                  className="rounded-md border border-blue-200 bg-white px-3 py-1.5 text-sm text-blue-700 hover:bg-blue-50 disabled:opacity-50"
                  title={PUSH_SCOPE_COPY}
                  aria-label={`Push to notebooks — ${entry.name}. ${PUSH_SCOPE_COPY}`}
                >
                  Push to notebooks
                </button>
                <button
                  type="button"
                  onClick={() => void runPush(entry, 'everywhere')}
                  disabled={isBusy(entry.name)}
                  className="rounded-md bg-blue-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-blue-700 disabled:opacity-50"
                  title={PUSH_SCOPE_COPY}
                  aria-label={`Push everywhere installed — ${entry.name}. ${PUSH_SCOPE_COPY}`}
                >
                  Push everywhere installed
                </button>
                <button
                  type="button"
                  onClick={() => setDeleteTarget(entry)}
                  disabled={isBusy(entry.name)}
                  className="ml-auto rounded-md border border-red-200 bg-white px-3 py-1.5 text-sm text-red-600 hover:bg-red-50 disabled:opacity-50"
                >
                  Delete
                </button>
              </div>

              <p className="mt-2 text-xs text-gray-500">{PUSH_SCOPE_COPY}</p>
            </li>
          ))}
        </ul>
      )}

      {detailName && (
        <SkillStoreDetailPanel skillName={detailName} onClose={() => setDetailName(null)} />
      )}

      <ConfirmationDialog
        isOpen={!!deleteTarget}
        onClose={() => setDeleteTarget(null)}
        onConfirm={() => void confirmDelete()}
        title="Delete from the skill store"
        message={deleteTarget
          ? `"${deleteTarget.name}" is removed from the store. Guides that have it installed keep working: their installs become local skills.`
          : ''}
        confirmText="Delete"
        isLoading={busy?.kind === 'delete'}
      />
    </div>
  );
}

function LoadingSpinnerLabel() {
  return (
    <div className="flex items-center gap-2 text-sm text-gray-600">
      <FaSpinner className="h-4 w-4 animate-spin" />
      Loading the skill store…
    </div>
  );
}
