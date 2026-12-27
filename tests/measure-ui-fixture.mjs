// Run only against a fresh SWPdm.UiFixture. Preview creates in-memory tickets.
import assert from 'node:assert/strict';
import { performance } from 'node:perf_hooks';

const base = 'http://127.0.0.1:5010';
async function request(path, body) {
  const res = await fetch(base + path, {
    redirect: 'error', signal: AbortSignal.timeout(30000),
    ...(body ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) } : {})
  });
  assert.equal(res.status, 200, path + ' HTTP ' + res.status);
  return res.arrayBuffer();
}
const read = async path => JSON.parse(new TextDecoder().decode(await request(path)));
const health = await read('/health');
assert.ok(health.fixture && health.syntheticWorkflow && health.scenario === 'normal', 'Expected a normal UI fixture');
const list = '/api/documents/search?paged=true&pageSize=50&page=1';
const page = await read(list);
assert.equal(page.totalCount, 65, 'Expected 65 synthetic documents');
const find = part => page.items.find(d => d.partNumber === part);
const root = find('WORK-C');
const part = find('WORK-A');
assert.ok(root && part && root.currentVersionNo === 1 && part.currentVersionNo === 1, 'Restart the synthetic fixture');
const doc = '/api/documents/' + root.documentId;
const version = root.currentVersionId;
const operations = [
  ['list', list], ['search', list + '&query=TEST'], ['detail', doc],
  ['integrity', doc + '/integrity'], ['relations', doc + '/relations'],
  ['updates', doc + '/reference-updates'], ['impact', '/api/documents/' + part.documentId + '/impact'],
  ['children', '/api/versions/' + version + '/children'],
  ['pack', '/api/assemblies/' + version + '/download-zip'],
  ['preview', '/api/workflows/preview', { rootVersionId: version }]
];

const samples = new Map(operations.map(([name]) => [name, []]));
// Rotate the starting endpoint; include response transfer, not JSON parsing or UI rendering.
for (let round = 0; round < 17; round++) {
  for (let i = 0; i < operations.length; i++) {
    const [name, path, body] = operations[(round + i) % operations.length];
    const start = performance.now();
    const bytes = await request(path, body);
    const elapsed = performance.now() - start;
    assert.ok(bytes.byteLength, name + ' returned an empty response');
    if (round >= 2) samples.get(name).push(elapsed);
  }
}
console.table([...samples].map(([name, ms]) => {
  ms.sort((a, b) => a - b);
  return { name, count: ms.length, medianMs: ms[7].toFixed(2), maxMs: ms.at(-1).toFixed(2) };
}));
