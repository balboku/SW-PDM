import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { readFileSync } from 'node:fs';

const require = createRequire(new URL('../src/SWPdm.Web/package.json', import.meta.url));
const ts = require('typescript');
function model(name) {
  const source = readFileSync(new URL('../src/SWPdm.Web/src/lib/' + name + '.ts', import.meta.url), 'utf8');
  const exports = {};
  new Function('exports', ts.transpileModule(source, {compilerOptions: {
    module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2020
  }}).outputText)(exports);
  return exports;
}
const {cadFileError, cadRequestError} = model('cad-input');
const {rootReceipt} = model('ingest-outcome');
const root = {documentId: 2, versionId: 20, partNumber: 'ROOT'};
const child = {documentId: 1, versionId: 10, partNumber: 'CHILD'};
const receipt = {rootDocumentId: 2, rootVersionId: 20, files: [child, root], rootOutcome: 'Reused'};

test('CAD selection rejects empty files and misleading extensions, including drag/drop', () => {
  for (const name of ['a.SldDrw','b.sldasm','C.SLDPRT']) assert.equal(cadFileError({name, size: 1}), '');
  assert.match(cadFileError({name: 'a.sldprt.txt', size: 1}), /重新選擇/);
  assert.match(cadFileError({name: 'a.sldprt', size: 0}), /空的/);
});
test('field feedback wins over HTTP text; network errors get next steps', () => {
  for (const key of ['file','Files']) assert.match(cadRequestError({response: {data: {errors: {[key]: ['未支援']}, detail:'400'}}}), /未支援.*重新選擇/);
  assert.equal(cadRequestError({message:'Request failed'}, '請檢查連線'), '請檢查連線');
});
test('receipt follows the root version, not first row', () => {
  assert.deepEqual(rootReceipt(receipt), {partNumber:'ROOT',outcome:'Reused'});
  assert.deepEqual(rootReceipt({...receipt,rootOutcome:'CreatedVersion'}), {partNumber:'ROOT',outcome:'CreatedVersion'});
});
test('missing, ambiguous or conflicting receipt never reports success', () => {
  for (const row of [null, {}, {...receipt,rootVersionId: 10}, {...receipt,files:[root,root]},
    {...receipt, files:[{...root, outcome:'CreatedVersion'}]}, {...receipt,rootOutcome:'Unexpected'}])
    assert.equal(rootReceipt(row).outcome,'Unknown');
});
test('checkout scope excludes parent, empty and version-only entries', () => {
  const {checkoutTargets} = model('vault-model');
  assert.deepEqual(checkoutTargets(1, {whereUsed:[{documentId:7}],references:[],drawings:[]}), []);
  assert.deepEqual(checkoutTargets(1, {whereUsed:[],references:[{versionId:2},{documentId:1}],drawings:[]}), []);
});
