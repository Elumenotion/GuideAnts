import { MarkdownExtractionStatus } from '../../types/api';

/**
 * Returns the indexing error for a markdown shadow whose extraction completed
 * but which never became searchable. Null in every other case.
 */
export function getIndexingError(
  shadow: { status: MarkdownExtractionStatus; errorMessage?: string | null; isIndexed: boolean } | null | undefined
): string | null {
  if (!shadow) return null;
  if (shadow.status !== MarkdownExtractionStatus.Completed) return null;
  if (shadow.isIndexed) return null;
  return shadow.errorMessage ? shadow.errorMessage : null;
}
