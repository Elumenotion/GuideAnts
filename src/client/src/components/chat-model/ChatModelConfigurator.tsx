import { useEffect, useMemo, useState } from 'react';
import { api } from '../../services/api';
import { useLoadErrorToast } from '../../features/notifications/errorToasts';
import { ModelDto } from '../../types/guides';
import { ModelSelector } from '../guides/editor/ModelSelector';
import { ConfigParams } from '../guides/editor/ConfigParams';
import {
  ChatModelConfigValue,
  buildChatModelConfigFromModelDefaults,
  normalizeChatModelConfigForModel,
} from './chatDefaults';

export type { ChatModelConfigValue } from './chatDefaults';

export interface ChatModelConfiguratorProps {
  mode: 'entity' | 'default';
  modelId?: string;
  temperature?: number | null;
  topP?: number | null;
  reasoningEffort?: string;
  samplingOverrides?: Record<string, number>;
  onChange: (next: ChatModelConfigValue) => void;
  /**
   * Change this value to force a refetch of the catalog model list. Lets callers
   * invalidate the dropdown after an Add Model wizard install completes (so the
   * newly-downloaded llama-cpp model is immediately selectable as the default).
   */
  refreshKey?: number;
}

export function ChatModelConfigurator({
  mode,
  modelId,
  temperature,
  topP,
  reasoningEffort,
  samplingOverrides,
  onChange,
  refreshKey,
}: ChatModelConfiguratorProps) {
  const [models, setModels] = useState<ModelDto[]>([]);
  const [loading, setLoading] = useState(true);
  const showLoadError = useLoadErrorToast();

  useEffect(() => {
    let cancelled = false;
    const loadModels = async () => {
      setLoading(true);
      try {
        const data = await api.guides.catalogs.models();
        if (!cancelled) {
          setModels(data);
        }
      } catch (error) {
        console.error('Failed to load models:', error);
        showLoadError('ChatModelConfigurator:models', "Couldn't load models", error);
      } finally {
        if (!cancelled) {
          setLoading(false);
        }
      }
    };
    void loadModels();
    return () => {
      cancelled = true;
    };
  }, [refreshKey, showLoadError]);

  const overrides = samplingOverrides ?? {};

  const selectedModel = useMemo(() => {
    if (!modelId) {
      return undefined;
    }
    return models.find((m) => m.modelId === modelId);
  }, [models, modelId]);

  const pushChange = (
    partial: Partial<ChatModelConfigValue>,
    modelForNext: ModelDto | undefined = selectedModel
  ) => {
    const nextReasoningEffort = Object.prototype.hasOwnProperty.call(partial, 'reasoningEffort')
      ? partial.reasoningEffort
      : reasoningEffort;
    const nextTemperature = Object.prototype.hasOwnProperty.call(partial, 'temperature')
      ? partial.temperature
      : temperature;
    const nextTopP = Object.prototype.hasOwnProperty.call(partial, 'topP')
      ? partial.topP
      : topP;

    onChange(normalizeChatModelConfigForModel({
      modelId: partial.modelId ?? modelId ?? '',
      temperature: nextTemperature,
      topP: nextTopP,
      reasoningEffort: nextReasoningEffort,
      samplingOverrides: partial.samplingOverrides ?? overrides,
    }, modelForNext));
  };

  useEffect(() => {
    if (loading) {
      return;
    }

    const normalized = normalizeChatModelConfigForModel({
      modelId: modelId ?? '',
      temperature,
      topP,
      reasoningEffort,
      samplingOverrides: overrides,
    }, selectedModel);

    const overridesChanged = Object.keys(normalized.samplingOverrides ?? {}).length !== Object.keys(overrides).length
      || Object.entries(normalized.samplingOverrides ?? {}).some(
        ([key, value]) => overrides[key] !== value
      );

    if (
      normalized.reasoningEffort !== reasoningEffort
      || normalized.temperature !== temperature
      || normalized.topP !== topP
      || overridesChanged
    ) {
      onChange(normalized);
    }
  }, [loading, selectedModel, modelId, temperature, topP, reasoningEffort, overrides]);

  return (
    <div className="space-y-4">
      <ModelSelector
        models={models}
        loading={loading}
        selectionMode={mode}
        selectedModelId={modelId}
        onChange={(id) => {
          const nextModelId = id ?? '';
          const nextModel = models.find((model) => model.modelId === nextModelId);
          onChange(normalizeChatModelConfigForModel(
            buildChatModelConfigFromModelDefaults(nextModelId, nextModel),
            nextModel
          ));
        }}
      />

      <ConfigParams
        model={selectedModel}
        temperature={temperature}
        topP={topP}
        reasoningEffort={reasoningEffort}
        samplingOverrides={overrides}
        onTemperatureChange={(v) => pushChange({ temperature: v })}
        onTopPChange={(v) => pushChange({ topP: v })}
        onReasoningEffortChange={(v) => pushChange({ reasoningEffort: v })}
        onSamplingParameterChange={(key, value) =>
          pushChange({ samplingOverrides: { ...overrides, [key]: value } })
        }
      />
    </div>
  );
}
