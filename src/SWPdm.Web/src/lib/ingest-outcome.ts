export type RootIngestOutcome = 'CreatedVersion' | 'Reused' | 'Unknown';

export type IngestResult = {
  rootDocumentId: number; rootVersionId: number; rootOutcome?: string;
  files: {documentId: number; versionId: number; partNumber: string; outcome?: string}[];
  partNumberChange?: {oldPartNumber: string; newPartNumber: string; targetDocumentId: number};
};

export const rootReceipt = (result: IngestResult | null) => {
  const unknown = { outcome: 'Unknown' as const, partNumber: '' };
  if (!result || !Number.isSafeInteger(result.rootDocumentId) || result.rootDocumentId <= 0 ||
      !Number.isSafeInteger(result.rootVersionId) || result.rootVersionId <= 0 || !Array.isArray(result.files)) return unknown;
  const roots = result.files.filter(file => file?.documentId === result.rootDocumentId && file?.versionId === result.rootVersionId);
  if (roots.length !== 1 || typeof roots[0].partNumber !== 'string' || !roots[0].partNumber.trim() ||
      (result.rootOutcome !== undefined && roots[0].outcome !== undefined && roots[0].outcome !== result.rootOutcome)) return unknown;
  return { outcome: getRootIngestOutcome(result), partNumber: roots[0].partNumber };
};

// Root outcome wins; a reused child must never turn a newly-created root into a no-op.
export const getRootIngestOutcome = (result: IngestResult | null): RootIngestOutcome => {
  const root = result?.files?.find(file => file?.documentId === result.rootDocumentId && file.versionId === result.rootVersionId);
  const outcome = result?.rootOutcome ?? root?.outcome;
  if (outcome === undefined) return 'CreatedVersion'; // Published legacy API always creates a version.
  return outcome === 'CreatedVersion' || outcome === 'Reused' ? outcome : 'Unknown';
};
