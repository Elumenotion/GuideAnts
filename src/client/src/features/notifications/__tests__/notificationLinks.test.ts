import { describe, it, expect } from 'vitest';
import { linkToPath } from '../notificationLinks';

describe('linkToPath', () => {
  it('contentFile', () => {
    expect(linkToPath({ kind: 'contentFile', projectId: 'p1', fileId: 'f1' })).toBe('/projects/p1?section=contentFiles&item=f1');
  });
  it('notebookFile', () => {
    expect(linkToPath({ kind: 'notebookFile', projectId: 'p1', notebookId: 'n1', relativePath: 'a b/c.txt' }))
      .toBe('/projects/p1/notebooks/n1/files/preview?path=a%20b%2Fc.txt');
  });
  it('assistantFile', () => {
    expect(linkToPath({ kind: 'assistantFile', assistantId: 'a1' })).toBe('/guides/assistant/a1?tab=files');
  });
  it('guideFile', () => {
    expect(linkToPath({ kind: 'guideFile', assistantId: 'a1' })).toBe('/guides/guide/a1?tab=files');
  });
  it('notebook', () => {
    expect(linkToPath({ kind: 'notebook', projectId: 'p1', notebookId: 'n1' })).toBe('/projects/p1/notebooks/n1');
  });
  it('scheduledJob', () => {
    expect(linkToPath({ kind: 'scheduledJob', projectId: 'p1', scheduledJobId: 's1' })).toBe('/projects/p1?section=jobSchedule&item=s1');
  });
  it('settings', () => {
    expect(linkToPath({ kind: 'settings', settingsTab: 'services' })).toBe('/settings?tab=services');
  });
  it('conversation', () => {
    expect(linkToPath({ kind: 'conversation', projectId: 'p1', notebookId: 'n1', conversationId: 'c1' }))
      .toBe('/projects/p1/notebooks/n1?c=c1');
  });
  it('returns null for missing ids', () => {
    expect(linkToPath({ kind: 'contentFile', projectId: 'p1' })).toBeNull();
    expect(linkToPath({ kind: 'notebookFile', projectId: 'p1', notebookId: 'n1' })).toBeNull();
    expect(linkToPath({ kind: 'settings' })).toBeNull();
    expect(linkToPath({ kind: 'conversation', projectId: 'p1', notebookId: 'n1' })).toBeNull();
    expect(linkToPath({ kind: 'conversation', projectId: 'p1', conversationId: 'c1' })).toBeNull();
    expect(linkToPath(null)).toBeNull();
    expect(linkToPath(undefined)).toBeNull();
    expect(linkToPath({ kind: 'bogus' } as never)).toBeNull();
  });
});
