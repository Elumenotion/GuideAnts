import { useCallback } from 'react';
import { useToast } from '../../components/common/Toast';

export function errorMessage(error: unknown, fallback?: string): string {
  if (error instanceof Error && error.message) return error.message;
  if (typeof error === 'string' && error) return error;
  return fallback ?? 'Something went wrong';
}

export function useActionErrorToast(): (title: string, error: unknown) => void {
  const { showToast } = useToast();
  return useCallback(
    (title: string, error: unknown) => {
      showToast({ type: 'error', title, message: errorMessage(error) });
    },
    [showToast],
  );
}

const shownLoadErrorKeys = new Set<string>();

export function useLoadErrorToast(): (key: string, title: string, error: unknown) => void {
  const { showToast } = useToast();
  return useCallback(
    (key: string, title: string, error: unknown) => {
      if (shownLoadErrorKeys.has(key)) return;
      shownLoadErrorKeys.add(key);
      showToast({ type: 'error', title, message: errorMessage(error) });
    },
    [showToast],
  );
}

export function resetLoadErrorKeysForTests(): void {
  shownLoadErrorKeys.clear();
}
