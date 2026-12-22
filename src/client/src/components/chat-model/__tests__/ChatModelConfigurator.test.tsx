import { describe, it, expect, vi, beforeEach } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { ChatModelConfigurator } from '../ChatModelConfigurator';
import { api } from '../../../services/api';
import { resetLoadErrorKeysForTests } from '../../../features/notifications/errorToasts';

const showToast = vi.fn();
vi.mock('../../common/Toast', () => ({
  useToast: () => ({ showToast, removeToast: vi.fn() }),
}));

vi.mock('../../../services/api', () => ({
  api: {
    guides: {
      catalogs: {
        models: vi.fn().mockResolvedValue([
          {
            modelId: 'm-active',
            displayName: 'Active One',
            provider: 'openai-chat',
            isActive: true,
          },
        ]),
      },
    },
  },
}));

describe('ChatModelConfigurator', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    resetLoadErrorKeysForTests();
    vi.mocked(api.guides.catalogs.models).mockResolvedValue([
      {
        modelId: 'm-active',
        displayName: 'Active One',
        provider: 'openai-chat',
        isActive: true,
      },
    ]);
  });

  it('entity mode lists Use Default Model first', async () => {
    const onChange = vi.fn();
    render(
      <ChatModelConfigurator
        mode="entity"
        modelId=""
        temperature={1}
        topP={1}
        onChange={onChange}
      />
    );

    const select = await screen.findByRole('combobox', { name: /ai model/i });
    const options = within(select).getAllByRole('option');
    expect(options[0]).toHaveTextContent(/use default model/i);
  });

  it('default mode uses catalog placeholder, not Use Default', async () => {
    const onChange = vi.fn();
    render(
      <ChatModelConfigurator
        mode="default"
        modelId=""
        temperature={1}
        topP={1}
        onChange={onChange}
      />
    );

    const select = await screen.findByRole('combobox', { name: /ai model/i });
    const options = within(select).getAllByRole('option');
    expect(options[0]).toHaveTextContent(/select a catalog model/i);
  });

  it('does not render undeclared sampling controls', async () => {
    const onChange = vi.fn();
    render(
      <ChatModelConfigurator
        mode="entity"
        modelId="m-active"
        temperature={1}
        topP={1}
        onChange={onChange}
      />
    );

    await screen.findByRole('combobox', { name: /ai model/i });
    expect(screen.queryByRole('heading', { name: /configuration parameters/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('slider', { name: /temperature/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('slider', { name: /top p/i })).not.toBeInTheDocument();
  });

  it('preserves guide tour id on model select', async () => {
    const onChange = vi.fn();
    const { container } = render(
      <ChatModelConfigurator mode="entity" modelId="" temperature={1} topP={1} onChange={onChange} />
    );

    await screen.findByRole('combobox', { name: /ai model/i });
    const tour = container.querySelector('[data-tour-id="guide.config.model.select"]');
    expect(tour).not.toBeNull();
  });

  it('clears stale reasoning effort when the selected model has no reasoning choices', async () => {
    vi.mocked(api.guides.catalogs.models).mockResolvedValueOnce([
      {
        modelId: 'gemini-2.5-flash',
        displayName: 'Gemini 2.5 Flash',
        provider: 'google-gemini-chat',
        isActive: true,
      },
    ]);

    const onChange = vi.fn();
    render(
      <ChatModelConfigurator
        mode="default"
        modelId="gemini-2.5-flash"
        temperature={0.7}
        topP={0.9}
        reasoningEffort="enabled"
        onChange={onChange}
      />
    );

    await screen.findByRole('combobox', { name: /ai model/i });

    await waitFor(() =>
      expect(onChange).toHaveBeenCalledWith({
        modelId: 'gemini-2.5-flash',
        temperature: null,
        topP: null,
        reasoningEffort: undefined,
        samplingOverrides: {},
      })
    );
  });

  it('drops stale reasoning effort when switching to a model without reasoning support', async () => {
    vi.mocked(api.guides.catalogs.models).mockResolvedValueOnce([
      {
        modelId: 'gpt-5-mini',
        displayName: 'GPT-5 mini',
        provider: 'openai-chat',
        isActive: true,
        reasoningChoices: ['minimal', 'low', 'medium', 'high'],
      },
      {
        modelId: 'gemini-2.5-flash',
        displayName: 'Gemini 2.5 Flash',
        provider: 'google-gemini-chat',
        isActive: true,
      },
    ]);

    const onChange = vi.fn();
    render(
      <ChatModelConfigurator
        mode="default"
        modelId="gpt-5-mini"
        temperature={0.7}
        topP={0.9}
        reasoningEffort="high"
        onChange={onChange}
      />
    );

    const select = await screen.findByRole('combobox', { name: /ai model/i });
    const option = within(select).getByRole('option', { name: /gemini 2.5 flash/i });

    expect(option).toBeInTheDocument();
    fireEvent.change(select, { target: { value: 'gemini-2.5-flash' } });

    expect(onChange).toHaveBeenCalledWith({
      modelId: 'gemini-2.5-flash',
      temperature: null,
      topP: null,
      reasoningEffort: undefined,
      samplingOverrides: {},
    });
  });

  it('uses reasoningChoicesJson to show reasoning controls without undeclared sampling controls', async () => {
    vi.mocked(api.guides.catalogs.models).mockResolvedValueOnce([
      {
        modelId: 'claude-haiku-4-5-20251001',
        displayName: 'Claude Haiku 4.5',
        provider: 'anthropic',
        isActive: true,
        reasoningChoicesJson: '["minimal","low","medium","high"]',
      },
    ]);

    const onChange = vi.fn();
    render(
      <ChatModelConfigurator
        mode="entity"
        modelId="claude-haiku-4-5-20251001"
        temperature={1}
        topP={1}
        reasoningEffort="medium"
        onChange={onChange}
      />
    );

    const reasoning = await screen.findByRole('combobox', { name: /reasoning effort/i });
    expect(reasoning).toHaveValue('medium');
    expect(within(reasoning).getByRole('option', { name: 'Medium' })).toHaveValue('medium');
    expect(screen.queryByRole('slider', { name: /temperature/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('slider', { name: /top p/i })).not.toBeInTheDocument();
    // The normalization onChange fires from an effect that runs after the async
    // catalog fetch resolves, so it can land after this assertion under load - wait
    // for it instead of asserting synchronously (matches the pattern used above for
    // the equivalent "clears stale reasoning effort" case).
    await waitFor(() =>
      expect(onChange).toHaveBeenCalledWith({
        modelId: 'claude-haiku-4-5-20251001',
        temperature: null,
        topP: null,
        reasoningEffort: 'medium',
        samplingOverrides: {},
      })
    );
  });

  it('locks reasoning controls when the catalog exposes only one reasoning choice', async () => {
    vi.mocked(api.guides.catalogs.models).mockResolvedValueOnce([
      {
        modelId: 'single-choice-model',
        displayName: 'Single Choice Model',
        provider: 'openai-chat',
        isActive: true,
        reasoningChoices: ['high'],
      },
    ]);

    render(
      <ChatModelConfigurator
        mode="entity"
        modelId="single-choice-model"
        reasoningEffort="high"
        onChange={vi.fn()}
      />
    );

    const reasoning = await screen.findByRole('combobox', { name: /reasoning effort/i });
    expect(reasoning).toBeDisabled();
  });

  it('does not hard-lock gpt-5-pro when the catalog exposes multiple reasoning choices', async () => {
    vi.mocked(api.guides.catalogs.models).mockResolvedValueOnce([
      {
        modelId: 'gpt-5-pro',
        displayName: 'GPT-5 Pro',
        provider: 'openai-responses',
        isActive: true,
        reasoningChoices: ['minimal', 'high'],
      },
    ]);

    render(
      <ChatModelConfigurator
        mode="entity"
        modelId="gpt-5-pro"
        reasoningEffort="high"
        onChange={vi.fn()}
      />
    );

    const reasoning = await screen.findByRole('combobox', { name: /reasoning effort/i });
    expect(reasoning).not.toBeDisabled();
  });
  it('shows a toast once when loading models fails', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    vi.mocked(api.guides.catalogs.models).mockRejectedValue(new Error('models down'));
    const { rerender } = render(
      <ChatModelConfigurator mode="entity" modelId="" temperature={1} topP={1} onChange={vi.fn()} />
    );
    await waitFor(() =>
      expect(showToast).toHaveBeenCalledWith(
        expect.objectContaining({ type: 'error', title: "Couldn't load models", message: 'models down' })
      )
    );
    rerender(<ChatModelConfigurator mode="entity" modelId="" temperature={1} topP={1} onChange={vi.fn()} />);
    expect(showToast).toHaveBeenCalledTimes(1);
  });
});
