import { useCallback, useEffect, useMemo, useState } from 'react';
import { api } from '../../../services/api';
import { resolveExternalApiUrl } from '../../../config/apiConfig';
import type {
  GuideDto,
  ProjectPublishedApiDto,
  ProjectPublishedApiModelDto,
} from '../../../types/guides';

interface ProjectApiEndpointsTabProps {
  projectId: string;
}

type ExampleTabId = 'models' | 'chat' | 'messages';

export function ProjectApiEndpointsTab({ projectId }: ProjectApiEndpointsTabProps) {
  const [config, setConfig] = useState<ProjectPublishedApiDto | null>(null);
  const [guides, setGuides] = useState<GuideDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [isBusy, setIsBusy] = useState(false);

  // Add-model picker state
  const [showAddModel, setShowAddModel] = useState(false);
  const [selectedGuideId, setSelectedGuideId] = useState('');
  const [modelNameOverride, setModelNameOverride] = useState('');

  // Per-row model name editing
  const [editingModelId, setEditingModelId] = useState<string | null>(null);
  const [editingModelName, setEditingModelName] = useState('');

  // API key show-once state
  const [sessionApiKey, setSessionApiKey] = useState<string | null>(null);
  const [showRegenerateConfirm, setShowRegenerateConfirm] = useState(false);
  const [showRemoveKeyConfirm, setShowRemoveKeyConfirm] = useState(false);
  const [copied, setCopied] = useState(false);

  const [activeExampleTab, setActiveExampleTab] = useState<ExampleTabId>('chat');

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const [configResult, guidesResult] = await Promise.all([
        api.guides.guides.getProjectPublishedApi(projectId),
        // FR-11: offer global guides plus the project's team guides.
        api.guides.projectGuides.list(projectId, (await api.projects.getProject(projectId).catch(() => null))?.teamId ?? null),
      ]);
      setConfig(configResult ?? null);
      setGuides(Array.isArray(guidesResult) ? (guidesResult as GuideDto[]) : []);
    } catch (err: unknown) {
      const message = err instanceof Error ? err.message : 'Failed to load project API endpoints';
      setError(message);
    } finally {
      setLoading(false);
    }
  }, [projectId]);

  useEffect(() => {
    void load();
  }, [load]);

  const models = useMemo(() => config?.models ?? [], [config]);

  const guidesNotConfigured = useMemo(() => {
    const configured = new Set(models.map((m) => m.guideId));
    return guides.filter((g) => !configured.has(g.id));
  }, [guides, models]);

  const openAiBaseUrl = useMemo(
    () => resolveExternalApiUrl(`/published/project/${projectId}/v1`),
    [projectId]
  );
  const anthropicBaseUrl = useMemo(
    () => resolveExternalApiUrl(`/published/project/${projectId}/v1`),
    [projectId]
  );

  const runBusy = useCallback(async (action: () => Promise<unknown>) => {
    setIsBusy(true);
    setError(null);
    try {
      await action();
    } catch (err: unknown) {
      const message = err instanceof Error ? err.message : 'Action failed';
      setError(message);
    } finally {
      setIsBusy(false);
    }
  }, []);

  const handleToggleActive = (active: boolean) =>
    runBusy(async () => {
      const updated = await api.guides.guides.updateProjectPublishedApi(projectId, { active });
      setConfig(updated);
    });

  const handleAddModel = () =>
    runBusy(async () => {
      if (!selectedGuideId) return;
      const updated = await api.guides.guides.addProjectPublishedApiModel(projectId, {
        guideId: selectedGuideId,
        modelName: modelNameOverride.trim() ? modelNameOverride.trim() : null,
        enabled: true,
      });
      setConfig(updated);
      setShowAddModel(false);
      setSelectedGuideId('');
      setModelNameOverride('');
    });

  const handleToggleModelEnabled = (model: ProjectPublishedApiModelDto, enabled: boolean) =>
    runBusy(async () => {
      const updated = await api.guides.guides.updateProjectPublishedApiModel(projectId, model.id, {
        guideId: model.guideId,
        modelName: model.modelName ?? null,
        enabled,
      });
      setConfig(updated);
    });

  const handleSaveModelName = (model: ProjectPublishedApiModelDto) =>
    runBusy(async () => {
      const updated = await api.guides.guides.updateProjectPublishedApiModel(projectId, model.id, {
        guideId: model.guideId,
        modelName: editingModelName.trim() ? editingModelName.trim() : null,
        enabled: model.enabled,
      });
      setConfig(updated);
      setEditingModelId(null);
    });

  const handleRemoveModel = (modelId: string) =>
    runBusy(async () => {
      await api.guides.guides.removeProjectPublishedApiModel(projectId, modelId);
      await load();
    });

  const handleGenerateApiKey = () =>
    runBusy(async () => {
      const result = await api.guides.guides.generateProjectPublishedApiKey(projectId);
      setSessionApiKey(result.apiKey);
      setShowRegenerateConfirm(false);
      const updated = await api.guides.guides.getProjectPublishedApi(projectId);
      setConfig(updated ?? null);
    });

  const handleRemoveApiKey = () =>
    runBusy(async () => {
      await api.guides.guides.removeProjectPublishedApiKey(projectId);
      setSessionApiKey(null);
      setShowRemoveKeyConfirm(false);
      const updated = await api.guides.guides.getProjectPublishedApi(projectId);
      setConfig(updated ?? null);
    });

  const copyBaseUrl = async () => {
    await navigator.clipboard.writeText(openAiBaseUrl);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };

  const copyApiKey = async () => {
    if (!sessionApiKey) return;
    await navigator.clipboard.writeText(sessionApiKey);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };

  const firstModelName = models.find((m) => m.enabled)?.effectiveModelName
    ?? models[0]?.effectiveModelName
    ?? 'my-guide';

  const example = useMemo(() => {
    if (activeExampleTab === 'models') {
      return {
        label: 'List models',
        route: 'GET /models',
        url: `${openAiBaseUrl}/models`,
        curl: `curl "${openAiBaseUrl}/models" \\\n  -H "Authorization: Bearer <api-key>"`,
      };
    }
    if (activeExampleTab === 'messages') {
      const url = `${anthropicBaseUrl}/messages`;
      return {
        label: 'Messages (Anthropic)',
        route: 'POST /messages',
        url,
        curl: `curl -X POST "${url}" \\\n  -H "Content-Type: application/json" \\\n  -H "x-api-key: <api-key>" \\\n  -d '{\n    "model": "${firstModelName}",\n    "max_tokens": 1024,\n    "messages": [{"role":"user","content":"Hello"}]\n  }'`,
      };
    }
    const url = `${openAiBaseUrl}/chat/completions`;
    return {
      label: 'Chat completions',
      route: 'POST /chat/completions',
      url,
      curl: `curl -X POST "${url}" \\\n  -H "Content-Type: application/json" \\\n  -H "Authorization: Bearer <api-key>" \\\n  -d '{\n    "model": "${firstModelName}",\n    "messages": [{"role":"user","content":"Hello"}]\n  }'`,
    };
  }, [activeExampleTab, anthropicBaseUrl, firstModelName, openAiBaseUrl]);

  if (loading) {
    return (
      <div className="flex items-center justify-center h-full">
        <p className="text-sm text-gray-500">Loading API endpoints...</p>
      </div>
    );
  }

  return (
    <div className="space-y-6" data-tour-id="project-api-endpoints.tab">
      <div>
        <h3 className="text-lg font-medium text-gray-900">Project API Endpoints</h3>
        <p className="text-xs text-gray-500 mt-1">
          A project-scoped OpenAI/Anthropic-compatible API where the models are the names of your
          guides. Configure the model set and API key here; notebooks are created on first use.
        </p>
      </div>

      {error && (
        <div className="p-3 bg-red-50 border border-red-200 rounded-md text-sm text-red-800" role="alert">
          {error}
        </div>
      )}

      {/* Enable / no-config state */}
      {config === null ? (
        <div className="border border-gray-200 rounded-lg p-6 text-center space-y-3" data-tour-id="project-api-endpoints.empty">
          <p className="text-sm font-medium text-gray-900">No endpoints</p>
          <p className="text-xs text-gray-500">
            This project has no published API configuration yet. Enable the API to configure models
            and an API key.
          </p>
          <button
            type="button"
            onClick={() => handleToggleActive(true)}
            disabled={isBusy}
            className="px-4 py-2 text-sm font-medium text-white bg-blue-600 rounded hover:bg-blue-700 disabled:opacity-50"
          >
            {isBusy ? 'Working...' : 'Enable API'}
          </button>
        </div>
      ) : (
        <>
          {/* Master enable */}
          <div className="border border-gray-200 rounded-lg p-4">
            <label className="flex items-center justify-between">
              <div className="pr-4">
                <p className="text-sm font-medium text-gray-900">Enable Project API Endpoints</p>
                <p className="text-xs text-gray-500 mt-1">
                  Master switch for the OpenAI-compatible and Anthropic-compatible wire API of this project.
                </p>
              </div>
              <input
                id="projectApiEnabled"
                aria-label="Enable Project API Endpoints"
                type="checkbox"
                checked={config.active}
                onChange={(e) => handleToggleActive(e.target.checked)}
                disabled={isBusy}
                className="h-4 w-4 text-blue-600 rounded border-gray-300"
              />
            </label>
            {!config.active && (
              <p className="mt-2 text-xs text-amber-700">
                The API is currently disabled: all wire requests are rejected until it is enabled.
              </p>
            )}
          </div>

          {/* Models */}
          <div className="border border-gray-200 rounded-lg p-4 space-y-4" data-tour-id="project-api-endpoints.models">
            <div className="flex items-center justify-between">
              <div>
                <h4 className="text-sm font-medium text-gray-900">Models</h4>
                <p className="text-xs text-gray-500 mt-0.5">
                  Each guide is a model. Requests must use the effective model name.
                </p>
              </div>
              <button
                type="button"
                onClick={() => setShowAddModel((v) => !v)}
                className="px-3 py-1.5 text-sm font-medium text-blue-700 bg-blue-50 border border-blue-200 rounded hover:bg-blue-100"
              >
                {showAddModel ? 'Cancel' : 'Add guide'}
              </button>
            </div>

            {showAddModel && (
              <div className="p-3 bg-gray-50 border border-gray-200 rounded-md space-y-3">
                <div>
                  <label htmlFor="addModelGuide" className="block text-xs font-medium text-gray-700 mb-1">
                    Guide
                  </label>
                  <select
                    id="addModelGuide"
                    value={selectedGuideId}
                    onChange={(e) => setSelectedGuideId(e.target.value)}
                    className="w-full px-3 py-2 border border-gray-300 rounded-md text-sm focus:outline-none focus:ring-2 focus:ring-blue-500"
                  >
                    <option value="">Select a guide...</option>
                    {guidesNotConfigured.map((guide) => (
                      <option key={guide.id} value={guide.id}>
                        {guide.name}
                      </option>
                    ))}
                  </select>
                  {guidesNotConfigured.length === 0 && (
                    <p className="mt-1 text-xs text-gray-500">All guides are already configured as models.</p>
                  )}
                </div>
                <div>
                  <label htmlFor="addModelName" className="block text-xs font-medium text-gray-700 mb-1">
                    Model name override (optional)
                  </label>
                  <input
                    id="addModelName"
                    value={modelNameOverride}
                    onChange={(e) => setModelNameOverride(e.target.value)}
                    placeholder={
                      guidesNotConfigured.find((g) => g.id === selectedGuideId)?.name ??
                      'Uses the guide name'
                    }
                    className="w-full px-3 py-2 border border-gray-300 rounded-md font-mono text-sm focus:outline-none focus:ring-2 focus:ring-blue-500"
                  />
                </div>
                <button
                  type="button"
                  onClick={handleAddModel}
                  disabled={!selectedGuideId || isBusy}
                  className="px-3 py-1.5 text-sm font-medium text-white bg-blue-600 rounded hover:bg-blue-700 disabled:opacity-50"
                >
                  {isBusy ? 'Adding...' : 'Add model'}
                </button>
              </div>
            )}

            {models.length === 0 ? (
              <p className="text-sm text-gray-500">No models configured. Add a guide to expose it as a model.</p>
            ) : (
              <ul className="divide-y divide-gray-200">
                {models.map((model) => (
                  <li key={model.id} className="py-3 flex items-center justify-between gap-3">
                    <div className="min-w-0">
                      <p className="text-sm text-gray-900 truncate">{model.guideName}</p>
                      {editingModelId === model.id ? (
                        <div className="mt-1 flex items-center gap-2">
                          <input
                            aria-label={`Model name for ${model.guideName}`}
                            value={editingModelName}
                            onChange={(e) => setEditingModelName(e.target.value)}
                            className="px-2 py-1 border border-gray-300 rounded font-mono text-xs focus:outline-none focus:ring-2 focus:ring-blue-500"
                            placeholder="Uses the guide name"
                          />
                          <button
                            type="button"
                            onClick={() => handleSaveModelName(model)}
                            disabled={isBusy}
                            className="px-2 py-1 text-xs font-medium text-white bg-blue-600 rounded hover:bg-blue-700 disabled:opacity-50"
                          >
                            Save
                          </button>
                          <button
                            type="button"
                            onClick={() => setEditingModelId(null)}
                            className="px-2 py-1 text-xs font-medium text-gray-700 bg-white border border-gray-300 rounded hover:bg-gray-50"
                          >
                            Cancel
                          </button>
                        </div>
                      ) : (
                        <button
                          type="button"
                          onClick={() => {
                            setEditingModelId(model.id);
                            setEditingModelName(model.modelName ?? '');
                          }}
                          className="mt-0.5 text-xs font-mono text-blue-700 hover:underline"
                          title="Edit model name override"
                        >
                          {model.effectiveModelName}
                          {model.modelName ? ' (override)' : ''}
                        </button>
                      )}
                      {model.notebookId && (
                        <p className="mt-0.5 text-xs text-gray-400">Notebook created on first use</p>
                      )}
                    </div>
                    <div className="flex items-center gap-3 flex-shrink-0">
                      <label className="flex items-center gap-1.5">
                        <input
                          aria-label={`${model.guideName} enabled`}
                          type="checkbox"
                          checked={model.enabled}
                          onChange={(e) => handleToggleModelEnabled(model, e.target.checked)}
                          disabled={isBusy}
                          className="h-4 w-4 text-blue-600 rounded border-gray-300"
                        />
                        <span className="text-xs text-gray-600">Enabled</span>
                      </label>
                      <button
                        type="button"
                        onClick={() => handleRemoveModel(model.id)}
                        disabled={isBusy}
                        className="px-2 py-1 text-xs font-medium text-red-700 bg-red-50 border border-red-200 rounded hover:bg-red-100 disabled:opacity-50"
                      >
                        Remove
                      </button>
                    </div>
                  </li>
                ))}
              </ul>
            )}
          </div>

          {/* API key */}
          <div className="border border-gray-200 rounded-lg p-4 space-y-3" data-tour-id="project-api-endpoints.apikey">
            <div className="flex items-center justify-between">
              <div>
                <h4 className="text-sm font-medium text-gray-900">API Key</h4>
                <p className="text-xs text-gray-500 mt-0.5">
                  Required. Every wire request must carry it via <code className="bg-gray-100 px-1 rounded">Authorization: Bearer</code>,{' '}
                  <code className="bg-gray-100 px-1 rounded">x-guideants-apikey</code>, or <code className="bg-gray-100 px-1 rounded">x-api-key</code>.
                </p>
              </div>
              {config.hasApiKey && !sessionApiKey && (
                <span className="inline-flex items-center px-2 py-0.5 rounded text-xs font-medium bg-green-100 text-green-800">
                  Configured
                </span>
              )}
            </div>

            {sessionApiKey && (
              <div className="p-4 bg-green-50 border border-green-200 rounded-md">
                <div className="flex items-center gap-2 mb-2">
                  <span className="text-sm font-medium text-green-800">API Key Generated</span>
                </div>
                <div className="flex items-center gap-2 mb-3">
                  <code className="flex-1 px-3 py-2 bg-white border border-green-300 rounded font-mono text-sm text-gray-900 select-all break-all">
                    {sessionApiKey}
                  </code>
                  <button
                    type="button"
                    onClick={copyApiKey}
                    className="px-3 py-2 text-sm font-medium text-green-700 bg-white border border-green-300 rounded hover:bg-green-50 flex-shrink-0"
                  >
                    {copied ? 'Copied!' : 'Copy'}
                  </button>
                </div>
                <div className="p-3 bg-amber-50 border border-amber-200 rounded text-xs text-amber-800">
                  <p className="font-medium">Save this key now</p>
                  <p className="mt-1">
                    The plaintext key is shown only once after generate or regenerate. Store it securely before
                    leaving this page.
                  </p>
                </div>
              </div>
            )}

            <div className="flex flex-wrap gap-2">
              {!config.hasApiKey && !sessionApiKey && (
                <button
                  type="button"
                  onClick={handleGenerateApiKey}
                  disabled={isBusy}
                  className="px-4 py-2 text-sm font-medium text-white bg-blue-600 rounded hover:bg-blue-700 disabled:opacity-50"
                >
                  {isBusy ? 'Generating...' : 'Generate API Key'}
                </button>
              )}

              {(config.hasApiKey || sessionApiKey) && !showRegenerateConfirm && !showRemoveKeyConfirm && (
                <>
                  <button
                    type="button"
                    onClick={() => setShowRegenerateConfirm(true)}
                    className="px-4 py-2 text-sm font-medium text-amber-700 bg-amber-50 border border-amber-200 rounded hover:bg-amber-100"
                  >
                    Regenerate Key
                  </button>
                  <button
                    type="button"
                    onClick={() => setShowRemoveKeyConfirm(true)}
                    className="px-4 py-2 text-sm font-medium text-red-700 bg-red-50 border border-red-200 rounded hover:bg-red-100"
                  >
                    Remove Key
                  </button>
                </>
              )}

              {showRegenerateConfirm && (
                <div className="w-full p-3 bg-amber-50 border border-amber-200 rounded-md">
                  <p className="text-sm text-amber-800 mb-2">
                    <strong>Warning:</strong> Regenerating invalidates the current key. All clients using the old
                    key will stop working until updated.
                  </p>
                  <div className="flex gap-2">
                    <button
                      type="button"
                      onClick={handleGenerateApiKey}
                      disabled={isBusy}
                      className="px-3 py-1.5 text-sm font-medium text-white bg-amber-600 rounded hover:bg-amber-700 disabled:opacity-50"
                    >
                      {isBusy ? 'Regenerating...' : 'Confirm Regenerate'}
                    </button>
                    <button
                      type="button"
                      onClick={() => setShowRegenerateConfirm(false)}
                      className="px-3 py-1.5 text-sm font-medium text-gray-700 bg-white border border-gray-300 rounded hover:bg-gray-50"
                    >
                      Cancel
                    </button>
                  </div>
                </div>
              )}

              {showRemoveKeyConfirm && (
                <div className="w-full p-3 bg-red-50 border border-red-200 rounded-md">
                  <p className="text-sm text-red-800 mb-2">
                    <strong>Warning:</strong> Removing the key makes every wire request fail with 401 until a new
                    key is generated.
                  </p>
                  <div className="flex gap-2">
                    <button
                      type="button"
                      onClick={handleRemoveApiKey}
                      disabled={isBusy}
                      className="px-3 py-1.5 text-sm font-medium text-white bg-red-600 rounded hover:bg-red-700 disabled:opacity-50"
                    >
                      {isBusy ? 'Removing...' : 'Confirm Remove'}
                    </button>
                    <button
                      type="button"
                      onClick={() => setShowRemoveKeyConfirm(false)}
                      className="px-3 py-1.5 text-sm font-medium text-gray-700 bg-white border border-gray-300 rounded hover:bg-gray-50"
                    >
                      Cancel
                    </button>
                  </div>
                </div>
              )}
            </div>

            {!config.hasApiKey && !sessionApiKey && (
              <p className="text-xs text-gray-500 italic">
                No API key configured. All wire requests are rejected with 401 until one is generated.
              </p>
            )}
          </div>

          {/* Base URL */}
          <div className="border border-gray-200 rounded-lg p-4 space-y-3" data-tour-id="project-api-endpoints.baseurl">
            <h4 className="text-sm font-medium text-gray-900">Base URL</h4>
            <div className="flex items-center gap-2">
              <span className="text-xs text-gray-600 w-28">OpenAI Base URL</span>
              <code className="flex-1 px-3 py-2 bg-gray-50 border border-gray-200 rounded text-xs font-mono text-gray-900 break-all">
                {openAiBaseUrl}
              </code>
              <button
                type="button"
                onClick={copyBaseUrl}
                className="px-3 py-2 text-xs font-medium text-blue-700 bg-blue-50 border border-blue-200 rounded hover:bg-blue-100"
              >
                {copied ? 'Copied!' : 'Copy'}
              </button>
            </div>
            <div className="flex items-center gap-2">
              <span className="text-xs text-gray-600 w-28">Anthropic Base URL</span>
              <code className="flex-1 px-3 py-2 bg-gray-50 border border-gray-200 rounded text-xs font-mono text-gray-900 break-all">
                {anthropicBaseUrl}
              </code>
            </div>
          </div>

          {/* Example calls */}
          <div className="border border-gray-200 rounded-lg p-4 space-y-4" data-tour-id="project-api-endpoints.examples">
            <h4 className="text-sm font-medium text-gray-900">Example Calls</h4>
            <div className="flex flex-wrap gap-2">
              {(
                [
                  { id: 'models' as const, label: 'Models' },
                  { id: 'chat' as const, label: 'Chat' },
                  { id: 'messages' as const, label: 'Messages' },
                ]
              ).map((tab) => (
                <button
                  key={tab.id}
                  type="button"
                  onClick={() => setActiveExampleTab(tab.id)}
                  className={`px-3 py-1.5 rounded border text-xs font-medium ${
                    activeExampleTab === tab.id
                      ? 'bg-blue-600 text-white border-blue-600'
                      : 'bg-white text-gray-700 border-gray-300 hover:bg-gray-50'
                  }`}
                >
                  {tab.label}
                </button>
              ))}
            </div>
            <div className="space-y-1">
              <p className="text-xs text-gray-700 font-medium">{example.route}</p>
              <code className="block px-3 py-2 bg-gray-50 border border-gray-200 rounded text-xs font-mono text-gray-900 break-all">
                {example.url}
              </code>
            </div>
            <div>
              <p className="text-xs font-medium text-gray-700 mb-1">curl</p>
              <pre className="p-3 bg-gray-50 border border-gray-200 rounded text-xs font-mono overflow-x-auto">{example.curl}</pre>
            </div>
          </div>
        </>
      )}
    </div>
  );
}
