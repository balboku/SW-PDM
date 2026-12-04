export type WorkflowFileCheck = { documentId: number; fileName: string; state: string; nextStep: string };
export type WorkflowOutcome = { documentId: number; versionNo: number; outcome: string };

export function blockingWorkflowChecks(files: WorkflowFileCheck[]): WorkflowFileCheck[] {
  return files.filter(file => file.state === 'ChangedWithoutCheckout' || file.state === 'NotProvided');
}

// Only CreatedVersion releases the checked-in document's lock; Reused leaves it alone.
export function allSelectedLocksReleased(selectedDocumentIds: number[], outcomes: WorkflowOutcome[]): boolean {
  return selectedDocumentIds.length > 0 && selectedDocumentIds.every(id =>
    outcomes.some(row => row.documentId === id && row.outcome === 'CreatedVersion'));
}
