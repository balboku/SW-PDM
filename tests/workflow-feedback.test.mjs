import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { readFileSync } from 'node:fs';

const require = createRequire(new URL('../src/SWPdm.Web/package.json', import.meta.url));
const ts = require('typescript');
const source = readFileSync(new URL('../src/SWPdm.Web/src/lib/workflow-feedback.ts', import.meta.url), 'utf8');
const compiled = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2020 } });
const feedback = {};
new Function('exports', compiled.outputText)(feedback);
const { allSelectedLocksReleased, blockingWorkflowChecks } = feedback;

test('blocked review lists the actual file reasons and preserves their recovery instructions', () => {
  const files = [
    { documentId: 1, state: 'CreateVersion', fileName: 'drawing.slddrw', nextStep: 'Run engineering validation' },
    { documentId: 2, state: 'ChangedWithoutCheckout', fileName: 'reference.sldprt', nextStep: 'Restore the read-only copy' },
    { documentId: 3, state: 'NotProvided', fileName: 'missing.sldasm', nextStep: 'Include the missing file' },
    { documentId: 4, state: 'Reused', fileName: 'unchanged.sldprt', nextStep: 'Leave as-is' },
  ];
  assert.deepEqual(blockingWorkflowChecks(files), [files[1], files[2]]);
});

const results = [
  { documentId: 1, outcome: 'CreatedVersion', versionNo: 2 },
  { documentId: 2, outcome: 'Reused', versionNo: 1 },
];
test('read-only reference reuse does not block the released state', () => {
  assert.equal(allSelectedLocksReleased([1], results), true);
});
test('a selected unchanged file may retain its lock after a successful check-in', () => {
  assert.equal(allSelectedLocksReleased([1, 2], results), false);
});
test('missing outcomes or a missing selection do not prove lock release', () => {
  assert.equal(allSelectedLocksReleased([1, 3], results), false);
  assert.equal(allSelectedLocksReleased([], results), false);
});
test('all selected files may release locks even if the root is not selected', () => {
  assert.equal(allSelectedLocksReleased([1, 3], [...results, { documentId: 3, outcome: 'CreatedVersion', versionNo: 2 }]), true);
});
