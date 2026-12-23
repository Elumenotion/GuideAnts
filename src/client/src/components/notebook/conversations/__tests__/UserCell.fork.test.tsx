import React from 'react';
import { render, fireEvent, screen, waitFor } from '../../../../test/test-utils';
import UserCell from '../UserCell';
import { describe, it, expect, vi } from 'vitest';

// Mock portal for ConfirmationDialog
vi.mock('react-dom', async () => {
  const actual = await vi.importActual<typeof import('react-dom')>('react-dom');
  return { ...actual, createPortal: (node: any) => node };
});

describe('UserCell fork', () => {
  it('shows fork on the last cell alongside undo and full screen', () => {
    const { getByLabelText } = render(
      <UserCell content="Hello" isLast={true} onUndo={vi.fn()} onFork={vi.fn()} />
    );
    expect(getByLabelText(/fork conversation/i)).toBeInTheDocument();
    expect(getByLabelText(/undo last turn/i)).toBeInTheDocument();
    expect(getByLabelText(/full screen/i)).toBeInTheDocument();
  });

  it('forks with a [title] (Fork) default name', async () => {
    const onFork = vi.fn();
    const { getByLabelText, getByText, getByLabelText: byLabel } = render(
      <UserCell
        content="Hello"
        isLast={true}
        conversationTitle="User Authority Over Handoff Plan"
        onFork={onFork}
      />
    );
    fireEvent.click(getByLabelText(/fork conversation/i));
    expect(byLabel(/new conversation name/i)).toHaveValue('User Authority Over Handoff Plan (Fork)');
    fireEvent.click(getByText(/^fork$/i));
    await waitFor(() => {
      expect(onFork).toHaveBeenCalledWith('User Authority Over Handoff Plan (Fork)');
    });
  });

  it('keeps fork enabled when actionsDisabled (streaming) is set, but disables it when forkDisabled', () => {
    const { getByLabelText, rerender } = render(
      <UserCell content="Hello" isLast={false} onFork={vi.fn()} onPrune={vi.fn()} actionsDisabled />
    );
    expect(getByLabelText(/fork conversation/i)).not.toBeDisabled();
    expect(getByLabelText(/prune from here/i)).toBeDisabled();

    rerender(<UserCell content="Hello" isLast={false} onFork={vi.fn()} forkDisabled />);
    expect(getByLabelText(/fork conversation/i)).toBeDisabled();
  });
});
