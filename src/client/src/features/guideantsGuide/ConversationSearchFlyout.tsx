import { useCallback, useEffect, useRef, useState } from 'react';
import { FiSearch, FiX } from 'react-icons/fi';
import { api } from '../../services/api';
import { formatRelative } from '../../lib/dateTime';
import type {
  ConversationSearchResultDto,
  ConversationSearchScope,
} from '../../types/conversation';

interface ConversationSearchFlyoutProps {
  /** Scope declared by the page hosting the search button; the initial selection. */
  initialScope: ConversationSearchScope;
  /** Route ids the selector may override into (both are usually present). */
  projectId?: string;
  notebookId?: string;
  onClose: () => void;
}

const SCOPE_LABELS: Record<ConversationSearchScope, string> = {
  notebook: 'This notebook',
  project: 'This project',
  global: 'All conversations',
};

const SCOPE_ORDER: ConversationSearchScope[] = ['notebook', 'project', 'global'];

/**
 * Search flyout opened from the header search button. Searches conversation
 * titles and message content through /api/conversations/search with the
 * button's declared scope. Results list conversation titles (navigable) with
 * their last activity, newest first.
 */
export function ConversationSearchFlyout({ initialScope, projectId, notebookId, onClose }: ConversationSearchFlyoutProps) {
  // Effective scope: starts at the declared scope and can be overridden to a
  // broader level (notebook -> project/global, project -> global).
  const [scope, setScope] = useState<ConversationSearchScope>(initialScope);
  const [searchInput, setSearchInput] = useState('');
  const [search, setSearch] = useState('');
  const [results, setResults] = useState<ConversationSearchResultDto[] | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const requestSeq = useRef(0);

  useEffect(() => {
    inputRef.current?.focus();
  }, []);

  // Debounce the input, like the home page conversation search.
  useEffect(() => {
    const timer = setTimeout(() => {
      setSearch(searchInput);
    }, 300);
    return () => clearTimeout(timer);
  }, [searchInput]);

  useEffect(() => {
    const term = search.trim();
    if (!term) {
      setResults(null);
      setLoading(false);
      setError(null);
      return;
    }

    const seq = ++requestSeq.current;
    setLoading(true);
    setError(null);
    api.conversations
      .search({ search: term, scope, projectId, notebookId })
      .then((items) => {
        if (requestSeq.current !== seq) return;
        // Trust the API ordering: LastActivity desc, then weight desc.
        // Re-sorting by date alone here would discard the weight tiebreak
        // the server applies.
        setResults(items);
      })
      .catch((err: unknown) => {
        if (requestSeq.current !== seq) return;
        setError(err instanceof Error ? err.message : 'Search failed');
        setResults(null);
      })
      .finally(() => {
        if (requestSeq.current === seq) {
          setLoading(false);
        }
      });
  }, [search, scope, projectId, notebookId]);

  const handleResultClick = useCallback(
    (result: ConversationSearchResultDto) => {
      // The API url is /projects/{p}/notebooks/{n}?conversation={c}. The
      // notebook page reads the conversation id from the '?c=' query param
      // only at mount (useState initializer, NotebookDetails.tsx), so any
      // client-side navigation is unreliable: same-route navigations do not
      // remount, and router state is consumed once per mount. Always do a
      // full page load to the param URL - the one path guaranteed to apply.
      const match = result.url.match(/\/projects\/([^/]+)\/notebooks\/([^/?]+)/);
      if (!match) return;
      onClose();
      window.location.assign(
        `/projects/${match[1]}/notebooks/${match[2]}?c=${encodeURIComponent(result.conversationId)}`
      );
    },
    [onClose]
  );

  return (
    <>
      <div className="fixed inset-0 z-40 bg-black/20" aria-hidden="true" onClick={onClose} />
      <div
        role="dialog"
        aria-label="Search conversations"
        className="fixed inset-y-0 right-0 z-50 flex w-full max-w-[480px] flex-col border-l border-gray-200 bg-white shadow-xl"
      >
        <div className="flex items-center justify-between border-b border-gray-200 px-4 py-3">
          <h2 className="text-base font-semibold text-gray-900">Search</h2>
          <button
            type="button"
            onClick={onClose}
            aria-label="Close search"
            title="Close search"
            className="flex h-8 w-8 items-center justify-center rounded-md border border-gray-300 text-gray-600 hover:bg-gray-50"
          >
            <FiX className="h-4 w-4" />
          </button>
        </div>

        {/* Scope override + search bar. The selector offers the declared scope
            and any broader level the route ids allow (notebook -> project ->
            global). */}
        <div className="border-b p-3 space-y-2">
          <div className="flex items-center gap-2" role="group" aria-label="Search scope">
            <span className="text-xs text-gray-500">Search in:</span>
            {SCOPE_ORDER.filter(
              (s) =>
                SCOPE_ORDER.indexOf(s) >= SCOPE_ORDER.indexOf(initialScope) &&
                (s === 'global' || (s === 'project' && projectId) || (s === 'notebook' && notebookId))
            ).map((s) => (
              <button
                key={s}
                type="button"
                onClick={() => setScope(s)}
                aria-pressed={scope === s}
                data-search-scope-option={s}
                className={`px-2 py-0.5 text-xs rounded-full border transition-colors ${
                  scope === s
                    ? 'border-blue-400 bg-blue-50 text-blue-700'
                    : 'border-gray-300 text-gray-600 hover:bg-gray-50'
                }`}
              >
                {SCOPE_LABELS[s]}
              </button>
            ))}
          </div>
          <div className="relative flex-1">
            <input
              ref={inputRef}
              type="text"
              placeholder="Search for conversations..."
              value={searchInput}
              onChange={(e) => setSearchInput(e.target.value)}
              className="w-full pl-8 pr-4 py-2 text-sm border border-gray-300 rounded-md focus:outline-none focus:ring-2 focus:ring-blue-500 focus:border-blue-500 disabled:opacity-50 disabled:cursor-not-allowed"
            />
            <FiSearch className="absolute left-2.5 top-2.5 h-4 w-4 text-gray-400" />
          </div>
        </div>

        <div className="min-h-0 flex-1 overflow-auto">
          {loading ? (
            <div className="p-4 text-sm text-gray-500">Searching...</div>
          ) : error ? (
            <div className="p-4 text-sm text-red-600">{error}</div>
          ) : results === null ? (
            <div className="p-4 text-sm text-gray-500">Type to search conversations.</div>
          ) : results.length === 0 ? (
            <div className="p-4 text-sm text-gray-500">No conversations found.</div>
          ) : (
            <ul className="text-sm">
              {results.map((result) => (
                <li key={result.conversationId}>
                  <button
                    type="button"
                    onClick={() => handleResultClick(result)}
                    aria-label={result.title}
                    className="flex w-full items-center gap-3 border-b border-gray-100 px-4 py-2 text-left hover:bg-gray-50"
                  >
                    <span className="min-w-0 flex-1 truncate font-medium text-blue-700">
                      {result.title}
                    </span>
                    <span className="shrink-0 whitespace-nowrap text-gray-500">
                      {formatRelative(result.lastActivity)}
                    </span>
                  </button>
                </li>
              ))}
            </ul>
          )}
        </div>
      </div>
    </>
  );
}
