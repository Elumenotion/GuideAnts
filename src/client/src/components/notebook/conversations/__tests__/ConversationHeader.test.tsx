import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render as rtlRender } from '@testing-library/react';
import type { RenderOptions } from '@testing-library/react';
import path from 'path';

// The header is imported after vi.resetModules(), so the provider has to come from the same fresh module graph.
const render = async (ui: React.ReactElement, options?: RenderOptions) => {
  const { ToastProvider } = await import('../../../common/Toast');
  return rtlRender(ui, { wrapper: ToastProvider, ...options });
};

// Stub AssistantSelector (hoisted ok)
vi.mock('../AssistantSelector', () => ({
  __esModule: true,
  default: ({ selectedName }: { selectedName: string }) => (
    <div data-testid="selector">{selectedName}</div>
  ),
}));

vi.mock('../../../../contexts/NotebookContext', () => ({
  useNotebook: () => ({
    createConversation: vi.fn(),
  }),
}));

const assistants = [
  { name: 'Alpha', model: '' },
  { name: 'Beta', model: '' },
];

beforeEach(() => {
  vi.resetModules();
});

describe('ConversationHeader', () => {
  it('shows current assistant when selected', async () => {
    const ctxPath = path.resolve(__dirname, '../../../../contexts/ConversationContext.tsx');
    vi.doMock(ctxPath, () => ({
      useConversation: () => ({
        selectedAssistant: 'Beta',
        setSelectedAssistant: vi.fn(),
        assistants,
        isStreaming: false,
        isCancelling: false,
        cancelStream: vi.fn(),
      }),
    }));

    const { default: ConversationHeader } = await import('../ConversationHeader');
    const { getByTestId } = await render(<ConversationHeader onUndo={() => {}} />);
    expect(getByTestId('selector')).toHaveTextContent('Beta');
  });

  it('falls back to first assistant when none selected', async () => {
    const ctxPath = path.resolve(__dirname, '../../../../contexts/ConversationContext.tsx');
    vi.doMock(ctxPath, () => ({
      useConversation: () => ({
        selectedAssistant: null,
        setSelectedAssistant: vi.fn(),
        assistants,
        isStreaming: false,
        isCancelling: false,
        cancelStream: vi.fn(),
      }),
    }));

    const { default: ConversationHeader } = await import('../ConversationHeader');
    const { getByTestId } = await render(<ConversationHeader onUndo={() => {}} />);
    expect(getByTestId('selector')).toHaveTextContent('Alpha');
  });
}); 