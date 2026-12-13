import React, { useEffect, useRef } from 'react';
import { sharedWorkingFoldersApi } from '../../../services/sharedWorkingFolders';

interface SharedUploadPickerProps {
  projectId: string;
  targetPath: string;
  onUploaded: () => void | Promise<void>;
  onCancel: () => void;
}

/**
 * Hidden file input that uploads the chosen files into the shared working
 * folder at `targetPath` (plan §9.5 — Upload Files for shared nodes routes
 * here, never through the DB-row notebook/project upload path).
 */
export function SharedUploadPicker({ projectId, targetPath, onUploaded, onCancel }: SharedUploadPickerProps) {
  const inputRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    inputRef.current?.click();
  }, []);

  const handleChange = async (event: React.ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(event.target.files ?? []);
    if (files.length === 0) {
      onCancel();
      return;
    }
    try {
      for (const file of files) {
        await sharedWorkingFoldersApi.upload(projectId, `${targetPath}/${file.name}`, file);
      }
      await onUploaded();
    } catch {
      onCancel();
    }
  };

  return (
    <input
      ref={inputRef}
      type="file"
      multiple
      data-testid="shared-upload-picker"
      style={{ display: 'none' }}
      onChange={handleChange}
    />
  );
}
