import React from 'react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, fireEvent, act } from '@testing-library/react';
import { ToastProvider, useToast } from '../Toast';
import * as errorLog from '../../../features/notifications/inAppErrorLog';

vi.mock('react-dom', async () => {
  const actual = await vi.importActual('react-dom');
  return {
    ...actual,
    createPortal: (children: React.ReactNode) => children,
  };
});

function ToastHarness({ type = 'warning' as const }: { type?: 'success' | 'error' | 'info' | 'warning' }) {
  const { showToast } = useToast();
  return (
    <button
      type="button"
      onClick={() =>
        showToast({
          type,
          title: `${type} title`,
          message: `${type} message`,
          duration: 100,
        })
      }
    >
      Show {type} toast
    </button>
  );
}

describe('Toast', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('shows and auto-dismisses toasts', () => {
    render(
      <ToastProvider>
        <ToastHarness />
      </ToastProvider>
    );

    fireEvent.click(screen.getByRole('button', { name: 'Show warning toast' }));
    expect(screen.getByText('warning title')).toBeInTheDocument();
    expect(screen.getByText('warning message')).toBeInTheDocument();

    act(() => {
      vi.advanceTimersByTime(150);
    });
    expect(screen.queryByText('warning title')).not.toBeInTheDocument();
  });

  it('removes a toast when the close button is clicked', () => {
    render(
      <ToastProvider>
        <ToastHarness />
      </ToastProvider>
    );

    fireEvent.click(screen.getByRole('button', { name: 'Show warning toast' }));
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    expect(screen.queryByText('warning title')).not.toBeInTheDocument();
  });

  it('renders default styling for an unknown toast type', () => {
    function UnknownTypeHarness() {
      const { showToast } = useToast();
      return (
        <button
          type="button"
          onClick={() =>
            showToast({
              type: 'unknown' as 'info',
              title: 'default title',
            })
          }
        >
          Show default toast
        </button>
      );
    }

    render(
      <ToastProvider>
        <UnknownTypeHarness />
      </ToastProvider>
    );

    fireEvent.click(screen.getByRole('button', { name: 'Show default toast' }));
    expect(screen.getByText('default title')).toBeInTheDocument();
  });

  it.each(['success', 'error', 'info'] as const)('renders %s toast styling', (type) => {
    render(
      <ToastProvider>
        <ToastHarness type={type} />
      </ToastProvider>
    );

    fireEvent.click(screen.getByRole('button', { name: `Show ${type} toast` }));
    expect(screen.getByText(`${type} title`)).toBeInTheDocument();
    expect(screen.getByText(`${type} message`)).toBeInTheDocument();
  });

  it('throws when useToast is used outside the provider', () => {
    const BrokenConsumer = () => {
      useToast();
      return null;
    };

    expect(() => render(<BrokenConsumer />)).toThrow('useToast must be used within a ToastProvider');
  });

  describe('in-app error recording', () => {
    function RecordHarness({ type, record }: { type: 'success' | 'error' | 'info' | 'warning'; record?: boolean }) {
      const { showToast } = useToast();
      return (
        <button type="button" onClick={() => showToast({ type, title: 'T', message: 'M', record })}>go</button>
      );
    }

    it('records error and warning toasts with title, message and path', () => {
      const spy = vi.spyOn(errorLog, 'recordInAppError').mockImplementation(() => {});
      for (const type of ['error', 'warning'] as const) {
        const { unmount } = render(<ToastProvider><RecordHarness type={type} /></ToastProvider>);
        fireEvent.click(screen.getByRole('button', { name: 'go' }));
        expect(spy).toHaveBeenLastCalledWith({ type, title: 'T', message: 'M' });
        unmount();
      }
      expect(spy).toHaveBeenCalledTimes(2);
      spy.mockRestore();
    });

    it('stores path via the real log', () => {
      localStorage.clear();
      errorLog.setInAppErrorUser('u1');
      render(<ToastProvider><RecordHarness type="error" /></ToastProvider>);
      fireEvent.click(screen.getByRole('button', { name: 'go' }));
      const [e] = errorLog.getInAppErrors();
      expect(e).toMatchObject({ type: 'error', title: 'T', message: 'M', path: window.location.pathname + window.location.hash });
      errorLog.setInAppErrorUser(null);
    });

    it('does not record success or info toasts', () => {
      const spy = vi.spyOn(errorLog, 'recordInAppError').mockImplementation(() => {});
      for (const type of ['success', 'info'] as const) {
        const { unmount } = render(<ToastProvider><RecordHarness type={type} /></ToastProvider>);
        fireEvent.click(screen.getByRole('button', { name: 'go' }));
        unmount();
      }
      expect(spy).not.toHaveBeenCalled();
      spy.mockRestore();
    });

    it('does not record when record is false', () => {
      const spy = vi.spyOn(errorLog, 'recordInAppError').mockImplementation(() => {});
      render(<ToastProvider><RecordHarness type="error" record={false} /></ToastProvider>);
      fireEvent.click(screen.getByRole('button', { name: 'go' }));
      expect(spy).not.toHaveBeenCalled();
      spy.mockRestore();
    });
  });
});
