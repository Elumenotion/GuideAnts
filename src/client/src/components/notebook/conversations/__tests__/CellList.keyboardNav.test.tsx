import React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import '@testing-library/jest-dom';
import CellList from '../CellList';
import { MessageDto } from '../../../../types/conversation';
import { ToastProvider } from '../../../common/Toast';

vi.mock('../../../../services/userService', () => ({
  userService: {
    getCurrentUser: vi.fn().mockResolvedValue({ id: 'u1', name: 'User One' }),
    getUserById: vi.fn().mockResolvedValue({ id: 'u1', name: 'User One' }),
    isCurrentUser: vi.fn().mockResolvedValue(true),
  },
}));

vi.mock('../../../../contexts/NotebookContext', () => ({
  useNotebook: () => ({
    notebook: { id: 'nb-1', projectId: 'proj-1', title: 'NB' },
    projectId: 'proj-1',
    notebookId: 'nb-1',
    folderTree: { name: 'root', relativePath: '', files: [], subFolders: [] },
    uploadFiles: vi.fn(),
  }),
}));

vi.mock('../../../../hooks/useNotebookFilesPolling', () => ({
  useNotebookFilesPolling: () => ({
    folderTree: { name: 'root', relativePath: '', files: [], subFolders: [] },
  }),
}));

vi.mock('../../../../contexts/ConversationContext', () => ({
  useConversation: () => ({
    currentTurn: null,
    currentAssistant: { name: 'GPT', avatarUrl: '' },
    userProfiles: {},
    pendingAttachments: [],
    addPendingAttachment: vi.fn(),
    removePendingAttachment: vi.fn(),
  }),
}));

vi.mock('../../../../store/conversationStore', () => ({
  useConversationStore: () => ({
    actions: { enableTurnBasedMode: vi.fn(), groupMessagesByTurns: vi.fn() },
  }),
}));

vi.mock('../WorkflowSection', () => ({
  default: () => <div data-testid="workflow" />,
}));

if (!HTMLElement.prototype.scrollTo) {
  HTMLElement.prototype.scrollTo = vi.fn();
}
if (!HTMLElement.prototype.scrollIntoView) {
  HTMLElement.prototype.scrollIntoView = vi.fn();
}

const BASE = {
  isStreaming: false,
  streamingMode: 'at-rest' as const,
  draftUserContent: '',
  assistants: [{ name: 'GPT' }],
  conversationStarters: [],
  onDraftChange: vi.fn(),
  onSendMessage: vi.fn(),
  onEditAssistant: vi.fn(),
  onSaveAssistant: vi.fn(),
  onCancelEdit: vi.fn(),
  onUndo: vi.fn(),
  onAssistantSelect: vi.fn(),
  canEdit: true,
  conversationId: 'c1',
};

const MSGS: MessageDto[] = [
  {
    id: 'u1',
    role: 'user',
    content: 'First question',
    created: new Date().toISOString(),
    isEdited: false,
    userId: 'u1',
  },
  {
    id: 'a1',
    role: 'assistant',
    content: 'First answer',
    created: new Date().toISOString(),
    isEdited: false,
    assistantName: 'GPT',
  },
  {
    id: 'u2',
    role: 'user',
    content: 'Second question',
    created: new Date().toISOString(),
    isEdited: false,
    userId: 'u1',
  },
];

function setup() {
  render(
    <ToastProvider>
      <CellList {...BASE} messages={MSGS} />
    </ToastProvider>
  );
  const container = document.querySelector('.overflow-y-auto') as HTMLElement;
  return { container };
}

/** Stub geometry for the container and each [data-testid="message"] cell. */
function stubGeometry(
  container: HTMLElement,
  cells: HTMLElement[],
  opts: { scrollTop?: number; clientHeight?: number; scrollHeight?: number; cellTops: number[]; cellHeights?: number[] }
) {
  Object.defineProperty(container, 'scrollTop', { configurable: true, writable: true, value: opts.scrollTop ?? 0 });
  Object.defineProperty(container, 'clientHeight', { configurable: true, value: opts.clientHeight ?? 500 });
  Object.defineProperty(container, 'scrollHeight', { configurable: true, value: opts.scrollHeight ?? 2000 });
  container.getBoundingClientRect = () =>
    ({ top: 0, left: 0, bottom: opts.clientHeight ?? 500, right: 800, width: 800, height: opts.clientHeight ?? 500, x: 0, y: 0, toJSON: () => ({}) }) as DOMRect;
  cells.forEach((cell, i) => {
    const height = opts.cellHeights?.[i] ?? 200;
    cell.getBoundingClientRect = () =>
      ({ top: opts.cellTops[i], left: 0, bottom: opts.cellTops[i] + height, right: 800, width: 800, height, x: 0, y: opts.cellTops[i], toJSON: () => ({}) }) as DOMRect;
  });
}

describe('CellList keyboard navigation (Home / End / PageUp / PageDown)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('container is keyboard focusable', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container).toHaveAttribute('tabindex', '0');
    });
  });

  it('Home scrolls to top and disables auto-follow', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const cells = Array.from(container.querySelectorAll<HTMLElement>('[data-testid="message"]'));
    stubGeometry(container, cells, { scrollTop: 1000, cellTops: [0, 300, 700] });
    const scrollToSpy = vi.spyOn(container, 'scrollTo');

    fireEvent.keyDown(container, { key: 'Home' });

    expect(scrollToSpy).toHaveBeenCalledWith({ top: 0, behavior: 'smooth' });
  });

  it('End on a fitting bottom target scrolls to the bottom and resumes auto-follow', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const cells = Array.from(container.querySelectorAll<HTMLElement>('[data-testid="message"]'));
    // Draft cell (Compose message) is short (fits in the viewport).
    const draft = container.querySelector<HTMLElement>('[aria-label="Compose message"]')!;
    stubGeometry(container, cells, { scrollTop: 0, clientHeight: 500, scrollHeight: 1500, cellTops: [0, 300, 700], cellHeights: [200, 200, 200] });
    draft.getBoundingClientRect = () =>
      ({ top: 1000, left: 0, bottom: 1080, right: 800, width: 800, height: 80, x: 0, y: 1000, toJSON: () => ({}) }) as DOMRect;
    const scrollToSpy = vi.spyOn(container, 'scrollTo');
    const sivSpy = vi.spyOn(draft, 'scrollIntoView');

    fireEvent.keyDown(container, { key: 'End' });

    expect(scrollToSpy).toHaveBeenCalledWith({ top: 1500, behavior: 'smooth' });
    expect(sivSpy).not.toHaveBeenCalled();
  });

  it('End with an oversized bottom target aligns its bottom edge and breaks auto-follow', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const cells = Array.from(container.querySelectorAll<HTMLElement>('[data-testid="message"]'));
    const draft = container.querySelector<HTMLElement>('[aria-label="Compose message"]')!;
    stubGeometry(container, cells, { scrollTop: 0, clientHeight: 500, scrollHeight: 3000, cellTops: [0, 300, 700] });
    draft.getBoundingClientRect = () =>
      ({ top: 800, left: 0, bottom: 2000, right: 800, width: 800, height: 1200, x: 0, y: 800, toJSON: () => ({}) }) as DOMRect;
    const sivSpy = vi.spyOn(draft, 'scrollIntoView');
    const scrollToSpy = vi.spyOn(container, 'scrollTo');
    // Drop the mount-time auto-follow scrollTo call so only key-driven calls are asserted.
    scrollToSpy.mockClear();

    fireEvent.keyDown(container, { key: 'End' });

    expect(sivSpy).toHaveBeenCalledWith({ block: 'end', behavior: 'smooth' });
    expect(scrollToSpy).not.toHaveBeenCalled();
  });

  it('PageDown moves to the next cell top and disables auto-follow', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const cells = Array.from(container.querySelectorAll<HTMLElement>('[data-testid="message"]'));
    // Viewport is showing cell 0 at top; cell 1 top is 300px below container top.
    stubGeometry(container, cells, { scrollTop: 0, clientHeight: 500, scrollHeight: 2000, cellTops: [0, 300, 700] });
    const scrollToSpy = vi.spyOn(container, 'scrollTo');

    fireEvent.keyDown(container, { key: 'PageDown' });

    // current index = 0 (top 0 <= 4), next index = 1, desired = 0 + (300 - 0) = 300
    expect(scrollToSpy).toHaveBeenCalledWith({ top: 300, behavior: 'smooth' });
  });

  it('PageUp moves to the previous cell top', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const cells = Array.from(container.querySelectorAll<HTMLElement>('[data-testid="message"]'));
    // Scrolled so cell 1 is at the top edge; scrollTop = 300.
    stubGeometry(container, cells, { scrollTop: 300, clientHeight: 500, scrollHeight: 2000, cellTops: [-300, 0, 400] });
    const scrollToSpy = vi.spyOn(container, 'scrollTo');

    fireEvent.keyDown(container, { key: 'PageUp' });

    // current index = 1 (top 0 <= 4), prev index = 0, cellTop = -300, desired = max(0, 300 + -300) = 0
    expect(scrollToSpy).toHaveBeenCalledWith({ top: 0, behavior: 'smooth' });
  });

  it('PageDown landing at the very bottom scrolls to bottom', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const cells = Array.from(container.querySelectorAll<HTMLElement>('[data-testid="message"]'));
    // maxScrollTop = 2000 - 500 = 1500. Cell 2 top at viewport bottom minus epsilon.
    stubGeometry(container, cells, { scrollTop: 1200, clientHeight: 500, scrollHeight: 2000, cellTops: [-1200, -900, 1490] });
    const scrollToSpy = vi.spyOn(container, 'scrollTo');

    fireEvent.keyDown(container, { key: 'PageDown' });

    // current index = 1 (top -900 <= 4); next = 2; desired = 1200 + 1490 = 2690 >= 1499 -> bottom
    expect(scrollToSpy).toHaveBeenCalledWith({ top: 2000, behavior: 'smooth' });
  });

  it('PageDown pages forward within a cell taller than the viewport', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const cells = Array.from(container.querySelectorAll<HTMLElement>('[data-testid="message"]'));
    // Cell 0 is 2000px tall (viewport is 500). Current index 0, paging must move
    // one viewport forward inside the tall cell, not jump to a later cell.
    stubGeometry(container, cells, {
      scrollTop: 0,
      clientHeight: 500,
      scrollHeight: 3000,
      cellTops: [0, 2000, 2200],
      cellHeights: [2000, 200, 200],
    });
    const scrollToSpy = vi.spyOn(container, 'scrollTo');
    scrollToSpy.mockClear();

    fireEvent.keyDown(container, { key: 'PageDown' });

    expect(scrollToSpy).toHaveBeenCalledWith({ top: 500, behavior: 'smooth' });
  });

  it('PageDown caps the jump when the next cell is taller than the viewport', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const cells = Array.from(container.querySelectorAll<HTMLElement>('[data-testid="message"]'));
    // Cell 1 is 2000px tall and its top (1000) is beyond what scrollTop can reach
    // cleanly for a top-aligned view: old behavior collapsed to the bottom.
    // New behavior: cap the move at one viewport forward.
    stubGeometry(container, cells, {
      scrollTop: 0,
      clientHeight: 500,
      scrollHeight: 1200,
      cellTops: [0, 1000, 2900],
      cellHeights: [200, 2000, 200],
    });
    const scrollToSpy = vi.spyOn(container, 'scrollTo');
    scrollToSpy.mockClear();

    fireEvent.keyDown(container, { key: 'PageDown' });

    // desired = min(0 + 1000, 0 + 500) = 500 (maxScrollTop = 700, so not at bottom)
    expect(scrollToSpy).toHaveBeenCalledWith({ top: 500, behavior: 'smooth' });
  });

  it('PageUp pages backward within a cell taller than the viewport', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const cells = Array.from(container.querySelectorAll<HTMLElement>('[data-testid="message"]'));
    // Inside tall cell 0, 600px down; PageUp moves one viewport back within it.
    stubGeometry(container, cells, {
      scrollTop: 600,
      clientHeight: 500,
      scrollHeight: 3000,
      cellTops: [-600, 1400, 1600],
      cellHeights: [2000, 200, 200],
    });
    const scrollToSpy = vi.spyOn(container, 'scrollTo');
    scrollToSpy.mockClear();

    fireEvent.keyDown(container, { key: 'PageUp' });

    expect(scrollToSpy).toHaveBeenCalledWith({ top: 100, behavior: 'smooth' });
  });

  it('ignores navigation keys when focus is inside an editable (draft editor)', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const cells = Array.from(container.querySelectorAll<HTMLElement>('[data-testid="message"]'));
    stubGeometry(container, cells, { scrollTop: 1000, cellTops: [0, 300, 700] });
    const scrollToSpy = vi.spyOn(container, 'scrollTo');
    scrollToSpy.mockClear();

    const editable = document.createElement('div');
    container.appendChild(editable);
    editable.setAttribute('contenteditable', 'true');

    fireEvent.keyDown(editable, { key: 'Home', bubbles: true });

    expect(scrollToSpy).not.toHaveBeenCalled();
  });

  it('ignores modified keys (Ctrl+End etc.)', async () => {
    const { container } = setup();
    await waitFor(() => {
      expect(container.querySelectorAll('[data-testid="message"]').length).toBe(3);
    });
    const scrollToSpy = vi.spyOn(container, 'scrollTo');
    scrollToSpy.mockClear();

    fireEvent.keyDown(container, { key: 'End', ctrlKey: true });

    expect(scrollToSpy).not.toHaveBeenCalled();
  });
});
