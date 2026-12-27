export interface BatchPreview {
  scope: 'CheckoutBatch'; rootDocumentId: number; batchId: string; actor: string;
  rootLockAcquired?: boolean; restorableCount: number; canRestore: boolean;
  items: {documentId: number; versionId: number; lockTime: string; canRestore: boolean; reason: string; fileName: string}[];
}

export interface CheckoutFile {
  documentId: number; versionId: number; originalFileName: string; documentType: string; checkedOutBy?: string;
}
export type CheckoutScope = {references: CheckoutFile[]; drawings: CheckoutFile[]; whereUsed: unknown[]};

const counters = ['checkedOutCount', 'missingReferenceDocumentCount', 'newerReferenceDocumentCount'] as const;
const integers = ['page', 'pageSize', 'totalCount', 'totalPages', ...counters] as const;
type VaultPage = Record<typeof integers[number], number> & {items: {documentId: number}[]};
export const isVaultPage = (value: VaultPage): boolean => {
  if (!value || !Array.isArray(value.items)) return false;
  if (!integers.every(key => Number.isSafeInteger(value[key]) && value[key] >= 0)) return false;
  return value.page >= 1 && value.pageSize >= 1 && value.pageSize <= 100 &&
    value.totalPages === Math.max(1, Math.ceil(value.totalCount / value.pageSize)) && value.page <= value.totalPages &&
    value.items.length === Math.min(value.pageSize, Math.max(0, value.totalCount - (value.page - 1) * value.pageSize)) &&
    counters.every(key => value[key] <= value.totalCount) &&
    value.items.every((item) => Number.isSafeInteger(item?.documentId) && item.documentId > 0) &&
    new Set(value.items.map((item) => item.documentId)).size === value.items.length;
};

export const isBatchId = (id: unknown): id is string => typeof id === 'string' && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id);
export const isBatchPreview = (value: BatchPreview, root: number, batchId: string, actor: string): boolean => {
  if (!Number.isSafeInteger(root) || root <= 0 || !actor.trim() || !value || value.scope !== 'CheckoutBatch' || value.rootDocumentId !== root || value.batchId !== batchId ||
      value.actor !== actor.trim() || !isBatchId(batchId) || !Array.isArray(value.items) ||
      (value.rootLockAcquired !== undefined && typeof value.rootLockAcquired !== 'boolean')) return false;
  const ids = value.items.map((item) => item?.documentId);
  return new Set(ids).size === ids.length && ids.includes(root) === (value.rootLockAcquired ?? true) && value.items.every((item) =>
    Number.isSafeInteger(item?.documentId) && item.documentId > 0 && Number.isSafeInteger(item.versionId) && item.versionId > 0 &&
    typeof item.lockTime === 'string' && Number.isFinite(Date.parse(item.lockTime)) && typeof item.canRestore === 'boolean' &&
    typeof item.reason === 'string' && typeof item.fileName === 'string') &&
    value.restorableCount === value.items.filter((item) => item.canRestore).length &&
    value.canRestore === (value.restorableCount > 0);
};

// where-used parents are informational, never checkout/restore targets (ADR-003).
export const checkoutTargets = (root: number, value: CheckoutScope): CheckoutFile[] => Array.from(new Map(
  [...value.references, ...value.drawings].filter(item => Number.isSafeInteger(item.documentId) && item.documentId > 0 && item.documentId !== root)
    .map((item) => [item.documentId, item])).values());

export const changedOverrides = (selections: Record<string, number>): string[] => Object.entries(selections)
  .filter(([source, selected]) => Number(source) !== selected).map(([source, selected]) => `${source}:${selected}`);

export const referenceLabel = (node: { isVirtual?: boolean; isSuppressed?: boolean; referenceStatus?: string }): string =>
  node.isVirtual === true ? '虛擬件（內嵌）' : node.referenceStatus === 'Virtual' ? '虛擬旗標待確認' :
    node.isSuppressed ? '抑制／待確認' : node.referenceStatus === 'Broken' ? '關聯待確認' : '缺少參照';
