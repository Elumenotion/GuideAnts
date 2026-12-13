import { API_BASE_URL } from '../config/apiConfig';
import { withAuthFetchInit, withAuthHeaders } from './authService';
import { broadcastAuthExpired } from './authEvents';
import type {
  SharedWorkingFolderDetailDto,
  SharedWorkingFolderReconcileResult,
  SharedWorkingFolderSummaryDto,
} from '../types/sharedWorkingFolder';

/**
 * Thin fetch wrapper for shared working folders (plan §9.1). Mirrors
 * services/hostFolderMounts.ts; path-keyed mutation calls (AD5). Never returns
 * or sends server-internal paths (R13).
 */
async function callSharedWorkingFolderApi<T>(endpoint: string, options: RequestInit = {}): Promise<T> {
  const headers = withAuthHeaders(options.headers);
  if (!(typeof FormData !== 'undefined' && options.body instanceof FormData) && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  const response = await fetch(`${API_BASE_URL}${endpoint}`, withAuthFetchInit({
    ...options,
    headers,
  }));

  if (!response.ok) {
    if (response.status === 401) {
      broadcastAuthExpired('Authentication expired.');
    }
    let message = response.statusText;
    try {
      const body = await response.json() as { message?: string; error?: string };
      if (body.message) {
        message = body.message;
      } else if (body.error) {
        message = body.error;
      }
    } catch {
      // keep status text
    }
    throw new Error(message || `Request failed (${response.status})`);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return response.json() as Promise<T>;
}

const base = (projectId: string) => `/projects/${projectId}/shared-working-folders`;

export const sharedWorkingFoldersApi = {
  list: (projectId: string) =>
    callSharedWorkingFolderApi<SharedWorkingFolderSummaryDto[]>(base(projectId)),

  create: (projectId: string, name: string) =>
    callSharedWorkingFolderApi<SharedWorkingFolderDetailDto>(base(projectId), {
      method: 'POST',
      body: JSON.stringify({ name }),
    }),

  rename: (projectId: string, folderId: string, newName: string) =>
    callSharedWorkingFolderApi<SharedWorkingFolderDetailDto>(`${base(projectId)}/${folderId}`, {
      method: 'PATCH',
      body: JSON.stringify({ newName }),
    }),

  remove: (projectId: string, folderId: string) =>
    callSharedWorkingFolderApi<void>(`${base(projectId)}/${folderId}`, {
      method: 'DELETE',
    }),

  reconcile: (projectId: string, folderId: string) =>
    callSharedWorkingFolderApi<SharedWorkingFolderReconcileResult>(
      `${base(projectId)}/${folderId}/reconcile`,
      { method: 'POST' },
    ),

  // ---- Path-keyed content and mutation operations (AD5) ----

  upload: (projectId: string, path: string, file: File) => {
    const form = new FormData();
    form.append('file', file, file.name);
    return callSharedWorkingFolderApi<void>(`${base(projectId)}/upload?path=${encodeURIComponent(path)}`, {
      method: 'POST',
      body: form,
    });
  },

  createFolder: (projectId: string, path: string) =>
    callSharedWorkingFolderApi<void>(`${base(projectId)}/create-folder`, {
      method: 'POST',
      body: JSON.stringify({ path }),
    }),

  renameEntry: (projectId: string, path: string, newName: string) =>
    callSharedWorkingFolderApi<void>(`${base(projectId)}/rename`, {
      method: 'PATCH',
      body: JSON.stringify({ path, newName }),
    }),

  deleteEntry: (projectId: string, path: string) =>
    callSharedWorkingFolderApi<void>(`${base(projectId)}/delete`, {
      method: 'DELETE',
      body: JSON.stringify({ path }),
    }),
};

// ---- Path-keyed read helper (P7 notebook side) ----
// Notebook-side downloads/preview of shared children go through the notebook
// content endpoint, whose server-side union (includeShared) already resolves
// shared children. This helper is a thin fetch used when the notebook cache
// path is not appropriate (e.g. forcing a network read).

export async function fetchSharedFileBlob(projectId: string, notebookId: string, relativePath: string): Promise<Blob> {
  const headers = withAuthHeaders();
  const response = await fetch(
    `${API_BASE_URL}/projects/${projectId}/notebooks/${notebookId}/files/content?path=${encodeURIComponent(relativePath)}`,
    withAuthFetchInit({ headers }),
  );
  if (!response.ok) {
    if (response.status === 401) {
      broadcastAuthExpired('Authentication expired.');
    }
    throw new Error(`Failed to read shared file (${response.status})`);
  }
  return response.blob();
}
