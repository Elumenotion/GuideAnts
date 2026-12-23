import { useEffect, useState } from 'react';
import { api } from '../../../services/api';
import type { SandboxWireApiConfigDto, SandboxWireTargetMode } from '../../../types/guides';

interface TargetAssistantOption {
  id: string;
  name: string;
}

interface SandboxWireApiPanelProps {
  projectId?: string;
  teamId?: string;
  guideId?: string;
  crewMemberIds: string[];
  config: SandboxWireApiConfigDto;
  onChange: (config: SandboxWireApiConfigDto) => void;
  onDirtyChange?: () => void;
}

export function SandboxWireApiPanel({
  projectId,
  teamId,
  guideId,
  crewMemberIds,
  config,
  onChange,
  onDirtyChange,
}: SandboxWireApiPanelProps) {
  const [targetAssistants, setTargetAssistants] = useState<TargetAssistantOption[]>([]);
  const [loadingAssistants, setLoadingAssistants] = useState(false);
  const [hasProjectPublishedApi, setHasProjectPublishedApi] = useState(false);

  useEffect(() => {
    if (!projectId) {
      setHasProjectPublishedApi(false);
      return;
    }

    let cancelled = false;
    void (async () => {
      try {
        const publishedApi = await api.guides.guides.getProjectPublishedApi(projectId);
        if (!cancelled) {
          setHasProjectPublishedApi(publishedApi != null);
        }
      } catch {
        if (!cancelled) {
          setHasProjectPublishedApi(false);
        }
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [projectId]);

  useEffect(() => {
    if (!projectId && !teamId) {
      setTargetAssistants([]);
      return;
    }

    let cancelled = false;
    setLoadingAssistants(true);

    const loadAssistants = async () => {
      try {
        if (teamId) {
          // Team context: there is no project scope for the notebook-templates
          // endpoint, so resolve the crew from the team/global catalogs instead.
          const [teamAssistants, globalAssistants] = await Promise.all([
            api.teamGuides.assistants.list(teamId),
            api.guides.catalogs.globalAssistants(),
          ]);
          if (!cancelled) {
            const crewSet = new Set(crewMemberIds);
            const byId = new Map<string, TargetAssistantOption>();
            for (const assistant of [...teamAssistants, ...globalAssistants]) {
              if (!assistant.id || assistant.id === guideId || !crewSet.has(assistant.id)) {
                continue;
              }
              byId.set(assistant.id, { id: assistant.id, name: assistant.name });
            }
            setTargetAssistants([...byId.values()]);
          }
          return;
        }

        if (projectId && guideId) {
          const assistants = await api.projects.notebookTemplates.getAssistants(guideId, projectId);
          if (!cancelled) {
            setTargetAssistants(
              assistants
                .filter((assistant: { id: string }) => assistant.id && assistant.id !== guideId)
                .map((assistant: { id: string; name: string }) => ({
                  id: assistant.id,
                  name: assistant.name,
                })),
            );
          }
          return;
        }

        const globalAssistants = await api.guides.catalogs.globalAssistants();
        if (!cancelled) {
          const crewSet = new Set(crewMemberIds);
          setTargetAssistants(
            globalAssistants
              .filter((assistant: { id: string }) => crewSet.has(assistant.id))
              .map((assistant: { id: string; name: string }) => ({
                id: assistant.id,
                name: assistant.name,
              })),
          );
        }
      } catch {
        if (!cancelled) {
          setTargetAssistants([]);
        }
      } finally {
        if (!cancelled) {
          setLoadingAssistants(false);
        }
      }
    };

    void loadAssistants();
    return () => {
      cancelled = true;
    };
  }, [projectId, teamId, guideId, crewMemberIds]);

  const patchConfig = (patch: Partial<SandboxWireApiConfigDto>) => {
    onChange({ ...config, ...patch });
    onDirtyChange?.();
  };

  const targetMode: SandboxWireTargetMode = config.targetMode === 'projectApi' ? 'projectApi' : 'assistant';
  const selectTargetMode = (mode: SandboxWireTargetMode) => {
    if (mode === 'projectApi') {
      // Mutually exclusive: project mode drops any assistant target.
      patchConfig({ targetMode: 'projectApi', targetAssistantId: undefined });
      return;
    }
    patchConfig({ targetMode: 'assistant' });
  };

  return (
    <div className="mt-6 border-t border-gray-200 pt-6 space-y-5" data-tour-id="guide.tools.sandbox-wire">
      <div>
        <h3 className="text-sm font-medium text-gray-900">AI model access for Python tools</h3>
        <p className="text-xs text-gray-500 mt-1">
          When enabled, this guide's Python tool and sandbox-module runs receive{' '}
          <code className="text-xs bg-gray-100 px-1 rounded">OPENAI_BASE_URL</code> and{' '}
          <code className="text-xs bg-gray-100 px-1 rounded">OPENAI_API_KEY</code> so scripts can call
          an OpenAI-compatible API with the standard OpenAI or Anthropic SDKs. Requests run a selected
          target assistant and are metered against this project. The key is scoped to a single run.
        </p>
      </div>

      <label className="inline-flex items-center gap-2 text-sm">
        <input
          type="checkbox"
          checked={config.enabled ?? false}
          onChange={(e) => patchConfig({ enabled: e.target.checked })}
          className="rounded border-gray-300 text-blue-600 focus:ring-blue-500"
        />
        Give this guide's Python tools AI model access
      </label>

      {config.enabled && (
        <div className="space-y-5 pl-1">
          {hasProjectPublishedApi && (
            <div>
              <h4 className="block text-sm font-medium text-gray-700 mb-2">Target</h4>
              <div className="space-y-2">
                <label className="flex items-center gap-2 text-sm">
                  <input
                    type="radio"
                    name="sandbox-wire-target-mode"
                    checked={targetMode === 'assistant'}
                    onChange={() => selectTargetMode('assistant')}
                    className="border-gray-300 text-blue-600 focus:ring-blue-500"
                  />
                  A crew member (assistant)
                </label>
                <label className="flex items-center gap-2 text-sm">
                  <input
                    type="radio"
                    name="sandbox-wire-target-mode"
                    checked={targetMode === 'projectApi'}
                    onChange={() => selectTargetMode('projectApi')}
                    className="border-gray-300 text-blue-600 focus:ring-blue-500"
                  />
                  This project's published API
                </label>
              </div>
            </div>
          )}
          {targetMode === 'assistant' && (
          <div>
            <label htmlFor="sandbox-wire-target" className="block text-sm font-medium text-gray-700 mb-1">
              Target assistant
            </label>
            {loadingAssistants ? (
              <p className="text-sm text-gray-500">Loading assistants…</p>
            ) : targetAssistants.length === 0 ? (
              <p className="text-sm text-amber-700">
                Add crew members to this guide to select a target assistant. The owning guide cannot target itself.
              </p>
            ) : (
              <select
                id="sandbox-wire-target"
                value={config.targetAssistantId ?? ''}
                onChange={(e) => patchConfig({
                  targetAssistantId: e.target.value || undefined,
                })}
                className="w-full max-w-md border border-gray-300 rounded-md px-3 py-2 text-sm focus:ring-blue-500 focus:border-blue-500"
                required
              >
                <option value="">Select target assistant</option>
                {targetAssistants.map((assistant) => (
                  <option key={assistant.id} value={assistant.id}>{assistant.name}</option>
                ))}
              </select>
            )}
          </div>
          )}

          <div>
            <h4 className="text-xs font-medium text-gray-500 uppercase tracking-wide mb-2">Cost limits (USD)</h4>
            <div className="grid grid-cols-1 md:grid-cols-2 gap-3 max-w-lg">
              <div>
                <label className="block text-xs text-gray-600 mb-1">Daily limit</label>
                <input
                  type="number"
                  min={0}
                  step={0.01}
                  value={config.dailyLimitUsd ?? ''}
                  onChange={(e) => patchConfig({
                    dailyLimitUsd: e.target.value === '' ? null : Number(e.target.value),
                  })}
                  className="w-full border border-gray-300 rounded-md px-3 py-2 text-sm focus:ring-blue-500 focus:border-blue-500"
                />
              </div>
              <div>
                <label className="block text-xs text-gray-600 mb-1">Monthly limit</label>
                <input
                  type="number"
                  min={0}
                  step={0.01}
                  value={config.monthlyLimitUsd ?? ''}
                  onChange={(e) => patchConfig({
                    monthlyLimitUsd: e.target.value === '' ? null : Number(e.target.value),
                  })}
                  className="w-full border border-gray-300 rounded-md px-3 py-2 text-sm focus:ring-blue-500 focus:border-blue-500"
                />
              </div>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
