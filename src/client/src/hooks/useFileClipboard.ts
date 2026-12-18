import { useCallback, useEffect, useState } from 'react';

/**
 * In-app file clipboard for the project and notebook folder trees (cut/copy/paste).
 * Deliberately NOT the OS clipboard: the payload is tree-internal (a tree kind,
 * the source relative paths, and cut-vs-copy mode) and never leaves the app.
 * Paste destinations are resolved by the tree that holds the clipboard.
 */
export type FileClipboardKind = 'project' | 'notebook';

export interface FileClipboardPayload {
    kind: FileClipboardKind;
    /** Source relative paths (tree-root-relative), files only - folders are never cut/copied. */
    paths: string[];
    /** 'cut' moves on paste (and the source disappears); 'copy' duplicates. */
    mode: 'cut' | 'copy';
}

let currentClipboard: FileClipboardPayload | null = null;
const listeners = new Set<() => void>();

function notify() {
    listeners.forEach((listener) => listener());
}

export function useFileClipboard() {
    const [clipboard, setClipboardState] = useState<FileClipboardPayload | null>(currentClipboard);

    // Subscribe so menus re-render (enabled/disabled) when the clipboard changes.
    useEffect(() => {
        const listener = () => setClipboardState(currentClipboard);
        listeners.add(listener);
        return () => {
            listeners.delete(listener);
        };
    }, []);

    const setClipboard = useCallback((payload: FileClipboardPayload | null) => {
        currentClipboard = payload;
        notify();
    }, []);

    return { clipboard, setClipboard };
}
