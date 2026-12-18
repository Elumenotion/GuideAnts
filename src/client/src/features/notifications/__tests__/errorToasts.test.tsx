import { describe, it, expect, vi, beforeEach } from 'vitest';
import { renderHook } from '@testing-library/react';

const showToast = vi.fn();
vi.mock('../../../components/common/Toast', () => ({
  useToast: () => ({ showToast, removeToast: vi.fn() }),
}));

import { errorMessage, resetLoadErrorKeysForTests, useActionErrorToast, useLoadErrorToast } from '../errorToasts';

describe('errorToasts', () => {
  beforeEach(() => {
    showToast.mockClear();
    resetLoadErrorKeysForTests();
  });

  it('useLoadErrorToast shows one toast per key per page load', () => {
    const { result } = renderHook(() => useLoadErrorToast());
    result.current('k1', 'Load failed', new Error('x'));
    result.current('k1', 'Load failed', new Error('x'));
    expect(showToast).toHaveBeenCalledTimes(1);
    result.current('k2', 'Other failed', new Error('y'));
    expect(showToast).toHaveBeenCalledTimes(2);
  });

  it('useActionErrorToast shows the error message', () => {
    const { result } = renderHook(() => useActionErrorToast());
    result.current('Save failed', new Error('nope'));
    expect(showToast).toHaveBeenCalledWith(expect.objectContaining({ type: 'error', title: 'Save failed', message: 'nope' }));
  });

  it('errorMessage handles strings and unknowns', () => {
    expect(errorMessage('boom')).toBe('boom');
    expect(errorMessage(42)).toBe('Something went wrong');
    expect(errorMessage(null, 'fb')).toBe('fb');
  });
});
