import { FaPlus, FaTrash } from 'react-icons/fa';
import { EnvironmentVariableDto } from '../../../types/guides';
import {
  MASKED_SECRET_VALUE,
  findDuplicateEnvironmentNames,
  validateEnvironmentVariableName,
} from './environmentVariableValidation';

/** Team-context environment scope control (R4): one extra selector on the same tab. */
export interface EnvironmentScopeOption {
  /** '__team__' for the team layer, otherwise a project id. */
  value: string;
  /** Team projects offered as overrides. */
  projects: Array<{ id: string; title: string }>;
  onChange: (value: string) => void;
}

interface EnvironmentConfigProps {
  entityLabel: 'guide' | 'assistant';
  variables: EnvironmentVariableDto[];
  onChange: (variables: EnvironmentVariableDto[]) => void;
  /**
   * 'default' (global route): edits the guide default environment, inherited by
   * every project that does not override a name. 'project' (default): edits the
   * project override; inherited variables are shown read-only below.
   */
  mode?: 'default' | 'project';
  /** Guide default environment variables, shown read-only in project mode. */
  inheritedVariables?: EnvironmentVariableDto[];
  /** Team context only: the Team/Project scope selector (R4). Undefined elsewhere. */
  scope?: EnvironmentScopeOption;
}

export function EnvironmentConfig({
  entityLabel,
  variables,
  onChange,
  mode = 'project',
  inheritedVariables = [],
  scope,
}: EnvironmentConfigProps) {
  const updateVariables = (
    updater: (variables: EnvironmentVariableDto[]) => EnvironmentVariableDto[]
  ) => {
    onChange(updater(variables));
  };

  const duplicates = findDuplicateEnvironmentNames(variables.map((variable) => variable.name));

  const updateVariable = (index: number, updates: Partial<EnvironmentVariableDto>) => {
    updateVariables((variables) =>
      variables.map((variable, i) => (i === index ? { ...variable, ...updates } : variable))
    );
  };

  return (
    <section className="bg-white rounded-lg border border-gray-200 p-6 space-y-4">
      <div>
        <h2 className="text-lg font-semibold text-gray-900">
          {entityLabel === 'guide' ? 'Guide' : 'Assistant'} Environment
          {mode === 'default' && !scope ? ' (Default)' : ''}
        </h2>
        {scope && (
          <div className="mt-3 flex flex-wrap items-center gap-3">
            <label className="text-sm font-medium text-gray-700" htmlFor="environment-scope">
              Scope
            </label>
            <select
              id="environment-scope"
              className="rounded-md border border-gray-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-blue-500"
              value={scope.value}
              onChange={(e) => scope.onChange(e.target.value)}
            >
              <option value="__team__">Team (shared by all projects)</option>
              {scope.projects.map((p) => (
                <option key={p.id} value={p.id}>{`This project (${p.title})`}</option>
              ))}
            </select>
          </div>
        )}
        <p className="text-sm text-gray-600">
          {scope
            ? scope.value === '__team__'
              ? 'Team environment for this guide, shared by every project in the team. Projects can override individual variables; everything else is inherited. Script execution and MCP tool sources resolve secrets from here.'
              : `Project override for this guide. Overrides the team environment on a per-name basis; everything else is inherited.`
            : mode === 'default'
            ? 'Default environment for this guide, inherited by every project that does not override a variable by name. Changing these values applies across all projects at once. Script execution and MCP tool sources resolve secrets from here.'
            : entityLabel === 'guide'
              ? 'Configured for this guide in this project. Overrides the guide default on a per-name basis; everything else is inherited. Script execution hydrates this guide plus its crew member environments. MCP tool sources reference secrets from here for API keys and auth headers.'
              : 'Configured for this assistant in this project. Overrides the guide default on a per-name basis; everything else is inherited. Script execution and MCP tool sources on this assistant can reference these secrets for API keys and auth headers. Secret values are masked after save.'}
        </p>
      </div>

      <div className="space-y-3">
        {variables.length === 0 ? (
          <div className="rounded-md border border-dashed border-gray-300 bg-gray-50 px-4 py-6 text-sm text-gray-600">
            No environment variables configured. Add secrets here to use them in script execution and MCP tool connection headers.
          </div>
        ) : (
          variables.map((variable, index) => {
            const nameError = validateEnvironmentVariableName(variable.name, duplicates);

            return (
              <div key={`guide-${index}`} className="rounded-md border border-gray-200 bg-gray-50 p-4 space-y-3">
                  <div className="flex items-start justify-between gap-3">
                    <div>
                      <div className="text-sm font-medium text-gray-900">
                        {variable.name || 'New variable'}
                      </div>
                    </div>
                    <button
                      type="button"
                      onClick={() => updateVariables((current) => current.filter((_, i) => i !== index))}
                      className="rounded p-1 text-red-600 hover:bg-red-50 hover:text-red-700"
                      title="Remove variable"
                    >
                      <FaTrash className="h-4 w-4" />
                    </button>
                  </div>

                  <div className="grid grid-cols-1 gap-3 md:grid-cols-12">
                    <div className="md:col-span-4">
                      <label className="mb-1 block text-xs font-medium text-gray-700">
                        Name <span className="text-red-500">*</span>
                      </label>
                      <input
                        type="text"
                        value={variable.name}
                        onChange={(e) => updateVariable(index, { name: e.target.value })}
                        placeholder="MY_API_KEY"
                        className={`w-full rounded-md border px-3 py-2 text-sm focus:outline-none focus:ring-2 ${
                          nameError
                            ? 'border-red-400 focus:ring-red-500'
                            : 'border-gray-300 focus:ring-blue-500'
                        }`}
                      />
                      {nameError && <p className="mt-1 text-xs text-red-600">{nameError}</p>}
                    </div>

                    <div className="md:col-span-6">
                      <label className="mb-1 block text-xs font-medium text-gray-700">
                        Value {variable.isSecret && <span className="text-red-500">*</span>}
                      </label>
                      <input
                        type={variable.isSecret ? 'password' : 'text'}
                        value={variable.value || ''}
                        onChange={(e) => updateVariable(index, { value: e.target.value })}
                        placeholder={variable.isSecret ? 'Enter secret value' : 'Value exposed to scripts'}
                        className="w-full rounded-md border border-gray-300 px-3 py-2 text-sm focus:outline-none focus:ring-2 focus:ring-blue-500"
                      />
                      {variable.isSecret && (
                        <p className="mt-1 text-xs text-gray-500">
                          This value is write-only. Leave the masked value unchanged to preserve the existing secret.
                        </p>
                      )}
                    </div>

                    <div className="md:col-span-2 md:self-start md:pt-6">
                      <label className="inline-flex items-center gap-2 text-sm text-gray-700">
                        <input
                          type="checkbox"
                          checked={variable.isSecret}
                          onChange={(e) => {
                            const isSecret = e.target.checked;
                            updateVariable(index, {
                              isSecret,
                              value: !isSecret && variable.value === MASKED_SECRET_VALUE ? '' : variable.value,
                            });
                          }}
                          className="h-4 w-4 rounded border-gray-300 text-blue-600 focus:ring-blue-500"
                        />
                        Secret
                      </label>
                    </div>
                  </div>
                </div>
            );
          })
        )}
      </div>

      <button
        type="button"
        onClick={() => updateVariables((current) => [...current, { name: '', value: '', isSecret: false }])}
        className="flex items-center gap-2 rounded-md border border-blue-300 px-4 py-2 text-sm text-blue-600 hover:bg-blue-50"
      >
        <FaPlus className="h-4 w-4" />
        Add Variable
      </button>

      {mode === 'project' && !scope && (
        <div className="border-t border-gray-200 pt-4">
          <h3 className="text-sm font-semibold text-gray-900">Inherited from default</h3>
          <p className="mt-1 text-xs text-gray-500">
            These come from the guide default environment and apply because this project
            does not set the same name. Set a variable above with the same name to override.
          </p>
          {inheritedVariables.length === 0 ? (
            <div className="mt-3 rounded-md border border-dashed border-gray-300 bg-gray-50 px-4 py-3 text-sm text-gray-600">
              No default environment variables are configured for this {entityLabel}.
            </div>
          ) : (
            <div className="mt-3 space-y-2">
              {inheritedVariables.map((variable, index) => (
                <div
                  key={`inherited-${index}`}
                  className="flex items-center justify-between gap-3 rounded-md border border-gray-200 bg-gray-50 px-4 py-2"
                >
                  <div className="text-sm font-medium text-gray-700">{variable.name}</div>
                  <div className="flex items-center gap-2">
                    {variable.isSecret && (
                      <span className="rounded bg-gray-200 px-1.5 py-0.5 text-xs text-gray-600">secret</span>
                    )}
                    <span className="text-xs text-gray-500">{variable.value || '(empty)'}</span>
                  </div>
                </div>
              ))}
            </div>
          )}
        </div>
      )}
    </section>
  );
}
