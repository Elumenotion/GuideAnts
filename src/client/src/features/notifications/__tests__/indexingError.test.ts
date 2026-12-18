import { describe, it, expect } from 'vitest';
import { getIndexingError } from '../indexingError';
import { MarkdownExtractionStatus } from '../../../types/api';

describe('getIndexingError', () => {
  it('returns the error for a completed, unindexed shadow with an error', () => {
    expect(
      getIndexingError({ status: MarkdownExtractionStatus.Completed, isIndexed: false, errorMessage: 'embed failed' })
    ).toBe('embed failed');
  });

  it('returns null when indexed', () => {
    expect(
      getIndexingError({ status: MarkdownExtractionStatus.Completed, isIndexed: true, errorMessage: 'x' })
    ).toBeNull();
  });

  it('returns null when not completed', () => {
    expect(
      getIndexingError({ status: MarkdownExtractionStatus.Failed, isIndexed: false, errorMessage: 'x' })
    ).toBeNull();
  });

  it('returns null without an error message or shadow', () => {
    expect(getIndexingError({ status: MarkdownExtractionStatus.Completed, isIndexed: false })).toBeNull();
    expect(getIndexingError({ status: MarkdownExtractionStatus.Completed, isIndexed: false, errorMessage: '' })).toBeNull();
    expect(getIndexingError(null)).toBeNull();
    expect(getIndexingError(undefined)).toBeNull();
  });
});
