import { useCallback, useEffect, useState } from 'react';
import { FaSpinner, FaTimes } from 'react-icons/fa';
import { api } from '../../../services/api';
import type { SkillCatalogDetailDto } from '../../../types/guides';

interface SkillStoreDetailPanelProps {
  skillName: string;
  onClose: () => void;
}

/**
 * Read-only view of one catalog entry: description, gating fields, content hash and the file list
 * of the selected snapshot. The version selector re-reads a published snapshot for viewing only -
 * installing an older version is not offered.
 */
export function SkillStoreDetailPanel({ skillName, onClose }: SkillStoreDetailPanelProps) {
  const [detail, setDetail] = useState<SkillCatalogDetailDto | null>(null);
  const [version, setVersion] = useState<number | undefined>(undefined);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async (selected?: number) => {
    setLoading(true);
    setError(null);
    try {
      setDetail(await api.skillStore.get(skillName, selected));
    } catch (loadError) {
      setError(loadError instanceof Error ? loadError.message : 'Failed to load the skill detail.');
    } finally {
      setLoading(false);
    }
  }, [skillName]);

  useEffect(() => {
    void load(version);
  }, [load, version]);

  return (
    <div
      className="fixed inset-0 z-40 flex items-start justify-center bg-black/30 p-6"
      role="dialog"
      aria-modal="true"
      aria-label={`Skill detail ${skillName}`}
      data-testid="skill-store-detail"
    >
      <div className="w-full max-w-2xl rounded-lg bg-white shadow-lg">
        <div className="flex items-center justify-between border-b px-4 py-3">
          <h3 className="text-base font-semibold text-gray-900">{skillName}</h3>
          <button
            type="button"
            onClick={onClose}
            className="rounded p-1 text-gray-500 hover:bg-gray-100"
            aria-label="Close skill detail"
          >
            <FaTimes className="h-4 w-4" />
          </button>
        </div>

        <div className="max-h-[70vh] overflow-auto px-4 py-3">
          {loading && (
            <div className="flex items-center gap-2 text-sm text-gray-600">
              <FaSpinner className="h-4 w-4 animate-spin" />
              Loading…
            </div>
          )}

          {!loading && error && (
            <div
              className="rounded-md border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700"
              role="alert"
            >
              {error}
            </div>
          )}

          {!loading && !error && detail && (
            <div className="space-y-4">
              <p className="text-sm text-gray-700">{detail.description}</p>

              <div className="flex flex-wrap items-center gap-3 text-sm">
                <label className="flex items-center gap-2 text-gray-700" htmlFor="skill-store-version">
                  Version
                  <select
                    id="skill-store-version"
                    className="rounded-md border border-gray-300 px-2 py-1 text-sm"
                    value={version ?? detail.currentVersion}
                    onChange={(event) => setVersion(Number(event.target.value))}
                  >
                    {detail.versions.map((value) => (
                      <option key={value} value={value}>
                        v{value}
                      </option>
                    ))}
                  </select>
                </label>
                <span className="text-xs text-gray-500">Updated {new Date(detail.updated).toLocaleString()}</span>
              </div>

              <dl className="grid grid-cols-1 gap-2 text-sm sm:grid-cols-2">
                <DetailList label="Requires toolsets" values={detail.requiresToolsets} />
                <DetailList label="Requires tools" values={detail.requiresTools} />
                <DetailList label="Fallback for toolsets" values={detail.fallbackForToolsets} />
                <DetailList label="Fallback for tools" values={detail.fallbackForTools} />
                <DetailList label="Platforms" values={detail.platforms} />
                <div>
                  <dt className="text-xs font-medium uppercase tracking-wide text-gray-500">Content hash</dt>
                  <dd className="mt-0.5 break-all font-mono text-xs text-gray-700">{detail.contentHash}</dd>
                </div>
              </dl>

              <table className="w-full text-left text-sm">
                <thead>
                  <tr className="border-b text-xs uppercase tracking-wide text-gray-500">
                    <th className="py-1">File</th>
                    <th className="py-1 text-right">Size</th>
                  </tr>
                </thead>
                <tbody>
                  {detail.files.map((file) => (
                    <tr key={file.relativePath} className="border-b last:border-0">
                      <td className="py-1 font-mono text-xs text-gray-800">{file.relativePath}</td>
                      <td className="py-1 text-right text-xs text-gray-600">{file.sizeBytes} B</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

function DetailList({ label, values }: { label: string; values: string[] }) {
  return (
    <div>
      <dt className="text-xs font-medium uppercase tracking-wide text-gray-500">{label}</dt>
      <dd className="mt-0.5 text-gray-700">{values.length > 0 ? values.join(', ') : '—'}</dd>
    </div>
  );
}
