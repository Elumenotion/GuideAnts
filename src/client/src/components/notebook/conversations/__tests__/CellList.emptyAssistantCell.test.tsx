import React from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import { describe, it, expect, vi } from 'vitest';
import CellList from '../CellList';
import { MessageDto } from '../../../../types/conversation';
import { NotebookProvider } from '../../../../contexts/NotebookContext';
import { ConversationProvider } from '../../../../contexts/ConversationContext';
import { BrowserRouter } from 'react-router';
import { ToastProvider } from '../../../common/Toast';

vi.mock('../../../../services/userService', () => ({
  userService: {
    getCurrentUser: () => Promise.resolve({ id: 'user-1', name: 'Test User' }),
    isCurrentUser: () => Promise.resolve(true),
    getUserById: () => Promise.resolve({ id: 'user-1', name: 'Test User' })
  }
}));

vi.mock('../../../../services/authService', () => ({
  authService: {
    getActiveAccount: () => ({ homeAccountId: 'test-account' })
  }
}));

vi.mock('../../../../store/conversationStore', () => ({
  useConversationStore: () => ({
    actions: {
      enableTurnBasedMode: vi.fn(),
      groupMessagesByTurns: vi.fn()
    }
  })
}));

vi.mock('../WorkflowSection', () => ({
  default: ({ messages }: { messages: MessageDto[] }) => (
    <div data-testid="workflow-section">
      <div data-testid="workflow-messages">{JSON.stringify(messages.map(m => ({ id: m.id, role: m.role, toolCalls: m.toolCalls, toolCallId: m.toolCallId })))}</div>
    </div>
  )
}));

const TestWrapper = ({ children }: { children: React.ReactNode }) => (
  <ToastProvider>
    <BrowserRouter>
      <NotebookProvider notebookId="test-notebook" projectId="test-project">
        <ConversationProvider
          projectId="test-project"
          notebookId="test-notebook"
          conversationId="test-conversation"
          notebookTemplateId="test-template"
        >
          {children}
        </ConversationProvider>
      </NotebookProvider>
    </BrowserRouter>
  </ToastProvider>
);

const baseProps = {
  isStreaming: false,
  draftUserContent: '',
  selectedAssistant: 'Test Guide',
  assistants: [{ name: 'Test Guide', avatarUrl: undefined }],
  conversationStarters: [],
  onDraftChange: vi.fn(),
  onSendMessage: vi.fn(),
  onEditAssistant: vi.fn(),
  onSaveAssistant: vi.fn(),
  onCancelEdit: vi.fn(),
  onUndo: vi.fn(),
  turnBasedMode: true
};

// Shape observed on cancelled turns: the final assistant row carries only
// tool calls with empty content (the tool-call carrier row). Its tool calls
// are already displayed in the workflow section, so it must not also render
// as an empty assistant bubble.
const cancelledTurnMessages: MessageDto[] = [
  {
    id: 'user-1',
    role: 'user',
    content: 'run the thing',
    userId: 'user-1',
    assistantName: 'user',
    isEdited: false,
    created: '2026-12-15T16:58:36Z'
  },
  {
    id: 'assistant-toolonly',
    role: 'assistant',
    content: '',
    assistantName: 'Test Guide',
    isEdited: false,
    created: '2026-12-15T17:00:55Z',
    toolCalls: [
      {
        id: 'call_1',
        type: 'function',
        function: { name: 'run_bash', arguments: '{"arguments":"echo hi"}' }
      }
    ]
  },
  {
    id: 'tool-1',
    role: 'tool',
    content: 'ERROR: Operation was cancelled',
    isEdited: false,
    created: '2026-12-15T17:00:56Z',
    toolCallId: 'call_1',
    functionName: 'run_bash'
  }
];

describe('CellList empty assistant bubble suppression', () => {
  it('does not render an assistant cell for a tool-call-only final assistant message', async () => {
    render(
      <TestWrapper>
        <CellList {...baseProps} messages={cancelledTurnMessages} />
      </TestWrapper>
    );

    await waitFor(() => {
      expect(screen.getByTestId('workflow-section')).toBeInTheDocument();
    });

    // The tool calls are still surfaced in the workflow section...
    const workflowMessages = JSON.parse(screen.getByTestId('workflow-messages').textContent || '[]');
    expect(workflowMessages.find((m: any) => m.id === 'assistant-toolonly')).toBeDefined();

    // ...but no empty assistant bubble is rendered for them (the user cell
    // shares the 'message' testid, so filter on data-role).
    const assistantBubbles = screen
      .queryAllByTestId('message')
      .filter(el => el.getAttribute('data-role') === 'assistant');
    expect(assistantBubbles).toHaveLength(0);
  });

  it('still renders the assistant cell when the final assistant message has content', async () => {
    const withContent: MessageDto[] = [
      ...cancelledTurnMessages,
      {
        id: 'assistant-final',
        role: 'assistant',
        content: 'Done - here is the summary.',
        assistantName: 'Test Guide',
        isEdited: false,
        created: '2026-12-15T17:01:10Z'
      }
    ];

    render(
      <TestWrapper>
        <CellList {...baseProps} messages={withContent} />
      </TestWrapper>
    );

    await waitFor(() => {
      expect(screen.getByText('Done - here is the summary.')).toBeInTheDocument();
    });
    expect(screen.getAllByTestId('message').length).toBeGreaterThan(0);
  });

  it('still renders the assistant cell when the tool-call-only message carries turn files', async () => {
    const withTurnFiles: MessageDto[] = [
      {
        id: 'user-2',
        role: 'user',
        content: 'make a file',
        userId: 'user-1',
        assistantName: 'user',
        isEdited: false,
        created: '2026-12-15T17:02:00Z'
      },
      {
        id: 'assistant-files',
        role: 'assistant',
        content: '',
        assistantName: 'Test Guide',
        isEdited: false,
        created: '2026-12-15T17:02:30Z',
        toolCalls: [
          {
            id: 'call_2',
            type: 'function',
            function: { name: 'run_python', arguments: '{}' }
          }
        ],
        turnFilesCreated: ['Output/report.md']
      }
    ];

    render(
      <TestWrapper>
        <CellList {...baseProps} messages={withTurnFiles} />
      </TestWrapper>
    );

    await waitFor(() => {
      expect(screen.getAllByTestId('message').length).toBeGreaterThan(0);
    });
  });
});
