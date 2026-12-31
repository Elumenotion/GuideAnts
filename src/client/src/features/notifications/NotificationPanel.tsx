import { useState } from 'react';
import { FiAlertCircle, FiAlertTriangle, FiCheckCircle } from 'react-icons/fi';
import { formatRelativeTime } from './formatRelativeTime';
import { getRouterType } from '../../utils/environment';
import { linkToPath } from './notificationLinks';
import type { BellEntry, NotificationLink, ServerNotification } from './types';

/** True when this entry's row should open in a new tab instead of navigating in place. */
function opensInNewTab(link: NotificationLink | null | undefined): boolean {
  return link?.kind === 'conversation';
}

/** HashRouter (Electron) needs the route behind '#'; BrowserRouter serves the plain path. */
function newTabHref(path: string): string {
  return getRouterType() === 'hash' ? `#${path}` : path;
}

export interface NotificationPanelProps {
  entries: BellEntry[];
  canRetry: boolean;
  /** Set when the latest list call failed; entries may still hold the last good list plus in-app errors. */
  loadError?: string | null;
  onRefresh?(): void;
  onRetry(id: string): void;
  onClearAll(): void;
  onNavigate(path: string): void;
}

function ServerRow({ n, canRetry, onRetry, onNavigate }: {
  n: ServerNotification; canRetry: boolean; onRetry(id: string): void; onNavigate(path: string): void;
}) {
  const [showItems, setShowItems] = useState(false);
  const isGroup = n.itemCount > 1;
  const Icon = n.category === 'completion' ? FiCheckCircle : FiAlertTriangle;
  const iconClass = n.category === 'completion' ? 'text-green-600' : 'text-amber-600';
  const rowLink = n.link ?? (!isGroup && n.category === 'fileFailure' ? n.items[0]?.link : null);
  const path = linkToPath(rowLink);
  const newTab = opensInNewTab(rowLink);
  const fixed = n.fixedCount > 0 && n.fixedCount >= n.itemCount;
  const partlyFixed = n.fixedCount > 0 && n.fixedCount < n.itemCount;
  const message = n.errorText;

  const body = (
    <>
      <div className="text-sm font-medium text-gray-900">{n.title}</div>
      {message ? <div className="text-xs text-gray-600 break-words">{message}</div> : null}
    </>
  );

  return (
    <li className="flex gap-2 border-b border-gray-100 px-3 py-2 last:border-b-0">
      <Icon className={`mt-1 h-4 w-4 shrink-0 ${iconClass}`} aria-hidden="true" />
      <div className="min-w-0 flex-1">
        {path && newTab ? (
          <a
            className="block w-full text-left"
            href={newTabHref(path)}
            target="_blank"
            rel="noreferrer"
          >
            {body}
          </a>
        ) : path ? (
          <button type="button" className="block w-full text-left" onClick={() => onNavigate(path)}>{body}</button>
        ) : (
          <div>{body}</div>
        )}
        <div className="mt-1 flex flex-wrap items-center gap-2 text-xs text-gray-500">
          <span>{formatRelativeTime(n.lastActivityUtc)}</span>
          {fixed ? (
            <span className="rounded bg-green-100 px-1.5 py-0.5 text-green-800">
              {`Fixed ${formatRelativeTime(n.fixedUtc ?? n.lastActivityUtc)}`}
            </span>
          ) : null}
          {partlyFixed ? (
            <span className="rounded bg-amber-100 px-1.5 py-0.5 text-amber-800">{`${n.fixedCount} of ${n.itemCount} fixed`}</span>
          ) : null}
        </div>
        {n.foundAtUpgrade ? (
          <div className="mt-1 text-xs italic text-gray-500">Found when notifications were turned on</div>
        ) : null}
        <div className="mt-1 flex gap-3 text-xs">
          {isGroup ? (
            <button type="button" className="text-blue-700 hover:underline" aria-expanded={showItems}
              onClick={() => setShowItems((v) => !v)}>
              {showItems ? 'Hide files' : 'Show files'}
            </button>
          ) : null}
          {canRetry && n.canRetry ? (
            <button type="button" className="text-blue-700 hover:underline" onClick={() => onRetry(n.id)}>
              {isGroup ? 'Retry all' : 'Retry'}
            </button>
          ) : null}
        </div>
        {isGroup && showItems ? (
          <ul className="mt-1 space-y-0.5">
            {n.items.map((item) => {
              const itemPath = linkToPath(item.link);
              const label = (
                <span className={item.fixedUtc ? 'text-gray-400 line-through' : ''}>{item.displayName}</span>
              );
              return (
                <li key={item.id} className="flex items-center gap-1 text-xs">
                  {itemPath ? (
                    <button type="button" className="text-left text-blue-700 hover:underline" onClick={() => onNavigate(itemPath)}>
                      {label}
                    </button>
                  ) : label}
                  {item.fixedUtc ? <span className="text-green-700">(fixed)</span> : null}
                </li>
              );
            })}
            {n.itemCount > n.items.length ? (
              <li className="text-xs text-gray-500">{`and ${n.itemCount - n.items.length} more`}</li>
            ) : null}
          </ul>
        ) : null}
      </div>
    </li>
  );
}

export function NotificationPanel({ entries, canRetry, loadError, onRefresh, onRetry, onClearAll, onNavigate }: NotificationPanelProps) {
  const tryAgain = onRefresh ? (
    <button type="button" className="font-medium text-blue-700 hover:underline" onClick={onRefresh}>
      Try again
    </button>
  ) : null;

  return (
    <div className="flex max-h-[28rem] w-96 max-w-[calc(100vw-1rem)] flex-col rounded border border-gray-200 bg-white shadow-lg">
      <div className="flex items-center justify-between border-b border-gray-200 px-3 py-2">
        <h2 className="text-sm font-semibold text-gray-900">Notifications</h2>
        <button type="button" className="text-xs text-blue-700 hover:underline disabled:cursor-not-allowed disabled:text-gray-400 disabled:no-underline"
          disabled={entries.length === 0} onClick={onClearAll}>
          Clear all
        </button>
      </div>
      {loadError && entries.length > 0 ? (
        <div role="alert" className="flex items-center justify-between gap-2 border-b border-red-100 bg-red-50 px-3 py-1.5 text-xs text-red-800">
          <span>Couldn&apos;t refresh notifications.</span>
          {tryAgain}
        </div>
      ) : null}
      {entries.length === 0 && loadError ? (
        <div role="alert" className="px-3 py-6 text-center text-sm">
          <p className="font-medium text-red-800">Couldn&apos;t load notifications.</p>
          <p className="mt-1 break-words text-xs text-gray-600">{loadError}</p>
          {tryAgain ? <div className="mt-2 text-xs">{tryAgain}</div> : null}
        </div>
      ) : entries.length === 0 ? (
        <p className="px-3 py-6 text-center text-sm text-gray-600">
          No notifications yet. Failures and finished work will show up here.
        </p>
      ) : (
        <ul className="overflow-y-auto">
          {entries.map((entry) =>
            entry.source === 'server' ? (
              <ServerRow key={entry.key} n={entry.notification} canRetry={canRetry} onRetry={onRetry} onNavigate={onNavigate} />
            ) : (
              <li key={entry.key} className="flex gap-2 border-b border-gray-100 px-3 py-2 last:border-b-0">
                <FiAlertCircle className="mt-1 h-4 w-4 shrink-0 text-red-600" aria-hidden="true" />
                <div className="min-w-0 flex-1">
                  <div className="text-sm font-medium text-gray-900">{entry.error.title}</div>
                  {entry.error.message ? <div className="text-xs text-gray-600 break-words">{entry.error.message}</div> : null}
                  <div className="mt-1 flex flex-wrap gap-2 text-xs text-gray-500">
                    <span>{formatRelativeTime(entry.error.occurredAt)}</span>
                    <span className="break-all">{entry.error.path}</span>
                  </div>
                </div>
              </li>
            ),
          )}
        </ul>
      )}
    </div>
  );
}
