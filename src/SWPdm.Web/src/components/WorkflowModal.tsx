import { useEffect, useState } from 'react';
import { api, getBatchCheckoutPreview, undoCheckOutDocument } from '../lib/api';
import { Modal, Button } from './ui';

type Version = { versionId: number; versionNo: number; lifecycleState: string };
type FileRow = { file: { documentId: number; versionId: number; versionNo: number; fileName: string; documentType: string;
  dependencies: { versionId: number; fileName: string }[] }; partNumber?: string; checkedOutBy?: string; editable: boolean; versions: Version[] };
type Use = { documentId: number; versionId: number; versionNo: number; fileName: string; isCurrentParent: boolean;
  referencesOlderVersion: boolean; isSuppressed: boolean; depth: number; evidence: string };
type Impact = { uses: Use[]; candidates: unknown[]; truncated: boolean; cycleDetected: boolean };
type Plan = { token: string; files: FileRow[]; rootDocumentId: number; expiresAt: string; impact: Impact };
type Check = { documentId: number; fileName: string; state: string; nextStep: string };
type Review = { reviewId: string; canApply: boolean; files: Check[]; updateCount: number };
const labels: Record<string, string> = { Reused: '沿用版本', CreateVersion: '預計建立新版', CreatedVersion: '已建立新版',
  ChangedWithoutCheckout: '未出庫卻已修改', NotProvided: '未提供／未檢查', ReferenceOnlySelection: '僅供參照，不更新庫內版本' };

export function WorkflowModal({ isOpen, documentId, versionId, onClose }: {
  isOpen: boolean; documentId: number; versionId: number; onClose: () => void;
}) {
  const [impact, setImpact] = useState<Impact | null>(null);
  const [parents, setParents] = useState<number[]>([]);
  const [overrides, setOverrides] = useState<Record<number, number>>({});
  const [plan, setPlan] = useState<Plan | null>(null);
  const [roles, setRoles] = useState<Record<number, string>>({});
  const [actor, setActor] = useState('');
  const [batchId, setBatchId] = useState<string | null>(null);
  const [restore, setRestore] = useState<any>(null);
  const [upload, setUpload] = useState<File | null>(null);
  const [reason, setReason] = useState('');
  const [review, setReview] = useState<Review | null>(null);
  const [result, setResult] = useState<{ documentId: number; versionNo: number; outcome: string }[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');
  useEffect(() => {
    setPlan(null); setImpact(null); setBatchId(null); setRestore(null); setReview(null); setResult(null);
    setParents([]); setOverrides({}); setRoles({}); setUpload(null); setError(''); setMessage('');
    const token = sessionStorage.getItem(`pdm-workflow-${documentId}`);
    let current = true;
    if (token) {
      setBusy(true);
      api.get(`/api/workflows/${token}`).then(({ data }) => {
        if (!current) return;
        const saved: Plan = data.plan; setPlan(saved); setActor(data.actor || ''); setBatchId(data.batchId); setResult(data.result);
        setReview(data.review); setReason(data.reason || '');
        setRoles(Object.fromEntries(saved.files.map(row => [row.file.documentId, (data.autoParents ?? []).includes(row.file.documentId) ? 'auto' :
          (data.selected ?? []).includes(row.file.documentId) ? 'edit' : 'reference'])));
        setMessage('已恢復本分頁的工作基準；不會重新取得鎖或重複入庫。');
      }).catch(() => { if (current) { sessionStorage.removeItem(`pdm-workflow-${documentId}`); setError('工作基準已失效，請保留修改檔並重新建立預覽；既有鎖可由取消出庫處理。'); } })
        .finally(() => { if (current) setBusy(false); });
    }
    return () => { current = false; };
  }, [documentId, versionId]);
  useEffect(() => {
    if (!isOpen || impact) return;
    let current = true;
    api.get(`/api/documents/${documentId}/impact`).then(r => { if (current) setImpact(r.data); })
      .catch(() => { if (current) setError('影響分析未載入，請關閉後重新開啟工作套件。'); });
    return () => { current = false; };
  }, [isOpen, documentId, impact]);
  const run = async (action: () => Promise<void>) => {
    if (busy) return;
    setBusy(true); setError(''); setMessage('');
    try { await action(); } catch (e: any) {
      let problem = e.response?.data;
      if (problem instanceof Blob) { try { problem = JSON.parse(await problem.text()); } catch { problem = null; } }
      setError(problem?.detail || '操作未完成，請保留本機檔案並重新檢查；不要重複送出。');
    } finally { setBusy(false); }
  };
  const preview = async (selection = overrides, selectedParents = parents) => {
    const response = await api.post('/api/workflows/preview', { rootVersionId: versionId, parentDocumentIds: selectedParents,
      versionOverrides: Object.entries(selection).filter(([source, target]) => Number(source) !== target).map(([source, target]) => `${source}:${target}`) });
    const next: Plan = response.data; setPlan(next); setReview(null);
    sessionStorage.setItem(`pdm-workflow-${documentId}`, next.token);
    setRoles(Object.fromEntries(next.files.map(row => [row.file.documentId, row.file.documentId === documentId && row.editable ? 'edit' : 'reference'])));
  };
  const download = async (token: string) => {
    const response = await api.post(`/api/workflows/${token}/download`, {}, { responseType: 'blob' });
    const url = URL.createObjectURL(response.data); const link = document.createElement('a');
    link.href = url; link.download = 'work-package.zip'; link.click(); window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    setMessage('完整工作套件已交給瀏覽器下載。請保留 baseline.json 與原檔名，完成修改後將全部檔案壓回 ZIP。');
  };
  const selected = plan?.files.filter(row => roles[row.file.documentId] !== 'reference') ?? [];
  const automatic = selected.filter(row => roles[row.file.documentId] === 'auto');
  const parentOptions = Array.from(new Map((impact?.uses ?? []).filter(u => u.isCurrentParent && u.evidence === 'StoredVersionLink')
    .map(u => [u.documentId, u])).values());
  return <Modal isOpen={isOpen} onClose={() => { if (!busy) onClose(); }} title="工作套件：只出庫要修改的圖檔">
    <div className="min-w-0 space-y-4 text-sm text-gray-200" aria-busy={busy}>
      <p>完整取得參照，明確選擇修改範圍；工程圖的 3D 參照不必一起出庫。</p>
      {error && <div role="alert" className="break-words rounded border border-red-700 bg-red-950/30 p-3">{error}</div>}
      {message && <p role="status" className="rounded border border-green-700 p-3">{message}</p>}
      {busy && <p role="status">正在檢查，請稍候；完成前請勿關閉視窗。</p>}
      <details open={!plan}>
        <summary className="cursor-pointer font-semibold">1. 影響分析與套件範圍</summary>
        {!impact ? <p className="mt-2">載入跨版本關聯中…</p> : <div className="mt-2 space-y-2">
          <p>現行父文件 {parentOptions.length} 份／歷史使用 {(impact.uses ?? []).filter(u => !u.isCurrentParent).length} 處。
            以下是影響候選，不會全部自動出庫。</p>
          {(impact.truncated || impact.cycleDetected) && <p className="text-amber-300">分析存在循環或超過範圍，不能宣稱已列出所有影響；請先確認關係。</p>}
          {parentOptions.map(parent => <label className="flex items-start gap-2 break-all" key={parent.documentId}>
            <input type="checkbox" className="mt-1" checked={parents.includes(parent.documentId)} disabled={busy || !!batchId}
              onChange={e => { setParents(e.target.checked ? [...parents, parent.documentId] : parents.filter(id => id !== parent.documentId)); setPlan(null); setOverrides({}); }} />
            <span>納入 {parent.fileName} · Ver.{parent.versionNo}{parent.referencesOlderVersion ? ' · 引用舊版（非損壞）' : ''}{parent.isSuppressed ? ' · 含抑制參照' : ''}</span>
          </label>)}
          <details><summary>歷史／待人工確認證據</summary>
            {impact.uses.filter(u => !u.isCurrentParent).slice(0, 100).map((u, i) => <p className="break-all" key={i}>{u.fileName} · Ver.{u.versionNo} · 歷史使用，不自動更新</p>)}
            <p>僅檔名候選 {impact.candidates.length} 處，不作自動關聯；此影響分析來自資料庫快照。</p>
          </details>
        </div>}
      </details>
      {!batchId && <div className="flex flex-wrap gap-2"><Button disabled={busy || !impact} onClick={() => run(() => preview())}>建立／重新檢查完整預覽</Button>
        {Object.keys(overrides).length > 0 && <Button variant="secondary" disabled={busy} onClick={() => {
          setOverrides({}); setPlan(null); void run(() => preview({}, parents));
        }}>重設選版並重新預覽</Button>}</div>}
      {plan && <>
        <p className="rounded border border-gray-700 p-3" role="status">預計出庫 {selected.length} 份／僅供參照 {plan.files.length - selected.length} 份／自動父件 {automatic.length} 份。
          原生參照已檢查；工程重建尚未執行。</p>
        <div className="space-y-3">
          {plan.files.map(row => <div key={row.file.versionId} className="min-w-0 rounded border border-gray-700 p-3">
            <p className="break-all font-medium">{row.partNumber || '未提供品號'} · {row.file.fileName}</p>
            <div className="mt-2 flex flex-wrap items-center gap-2">
              <label className="min-w-0">版本 <select aria-label={`${row.file.fileName} 採用版本`} className="max-w-full rounded bg-gray-800 p-2"
                value={row.file.versionId} disabled={busy || !!batchId} onChange={e => {
                  const origin = Object.entries(overrides).find(([, target]) => target === row.file.versionId)?.[0] ?? String(row.file.versionId);
                  const next = { ...overrides, [Number(origin)]: Number(e.target.value) };
                  setOverrides(next); setPlan(null); void run(() => preview(next));
                }}>{row.versions.map(v => <option key={v.versionId} value={v.versionId}>Ver.{v.versionNo} · {v.lifecycleState}</option>)}</select></label>
              <label>用途 <select aria-label={`${row.file.fileName} 修改用途`} className="rounded bg-gray-800 p-2" value={roles[row.file.documentId] || 'reference'}
                disabled={busy || !!batchId || !row.editable} onChange={e => setRoles({ ...roles, [row.file.documentId]: e.target.value })}>
                <option value="reference">僅供參照，不出庫</option><option value="edit">出庫修改</option>
                {row.file.documentType === 'Assembly' && <option value="auto">出庫並自動採用變更子件</option>}
              </select></label>
            </div>
            {row.checkedOutBy && <p className="mt-1 break-all text-amber-300">已由 {row.checkedOutBy} 出庫；僅供參照不受影響。</p>}
            {!row.editable && <p className="mt-1 text-amber-300">非目前 WIP，只能參照；要修改請先選擇目前 WIP。</p>}
            <details className="mt-1"><summary>完整依賴 {row.file.dependencies.length} 處</summary>
              {row.file.dependencies.map((d, i) => <p key={i} className="break-all">{d.fileName} · 版本ID {d.versionId}</p>)}
            </details>
          </div>)}
        </div>
        {!batchId && <div className="space-y-3">
          <label className="block">操作人（非登入驗證）<input className="mt-1 block w-full rounded bg-gray-800 p-2" value={actor} maxLength={100} onChange={e => setActor(e.target.value)} disabled={busy} /></label>
          <div className="flex flex-wrap gap-2">
            <Button disabled={busy || !actor.trim() || selected.length === 0} onClick={() => run(async () => {
              const r = await api.post(`/api/workflows/${plan.token}/checkout`, { actor: actor.trim(), documentIds: selected.map(r => r.file.documentId), autoParentDocumentIds: automatic.map(r => r.file.documentId) });
              setBatchId(r.data.batchId); await download(plan.token);
            })}>出庫所選並下載套件</Button>
            <Button variant="secondary" disabled={busy} onClick={() => run(() => download(plan.token))}>只下載完整參照</Button>
          </div>
          {(!actor.trim() || selected.length === 0) && <p>要出庫請填操作人並選擇至少一份修改文件；純下載不需要出庫。</p>}
        </div>}
        {batchId && <>
          <p className="break-all text-amber-300">本次批次 {batchId}。關閉視窗不會取消鎖；請保留下載套件，或使用下方安全復原。</p>
          <Button variant="secondary" disabled={busy} onClick={() => run(() => download(plan.token))}>重新下載同一套件</Button>
          {!result && <>
            <label className="block">2. 上傳修改後的完整 ZIP<input type="file" accept=".zip" className="mt-2 block w-full min-w-0" disabled={busy}
              onChange={e => { setUpload(e.target.files?.[0] ?? null); setReview(null); }} /></label>
            <label className="block">變更原因<textarea className="mt-1 block w-full rounded bg-gray-800 p-2" value={reason} maxLength={1000} disabled={busy}
              onChange={e => { setReason(e.target.value); setReview(null); }} /></label>
            <Button disabled={busy || !upload || !reason.trim()} onClick={() => run(async () => {
              const form = new FormData(); form.append('file', upload!); form.append('reason', reason);
              setReview(null); setReview((await api.post(`/api/workflows/${plan.token}/precheck`, form, { headers: { 'Content-Type': 'multipart/form-data' } })).data);
            })}>預檢修改與參照版本</Button>
          </>}
          {review && !result && <div className="space-y-2">
            <h3 className="font-semibold">3. 確認預檢：預計建立 {review.updateCount} 份新版</h3>
            {review.files.map(file => <div className="break-all rounded border border-gray-700 p-2" key={file.documentId}><p>{file.fileName} · {labels[file.state] || '未知結果'}</p><p>{file.nextStep}</p></div>)}
            {!review.canApply && <p className="text-amber-300">請先處理未出庫修改／缺檔，再重新上傳預檢。</p>}
            <Button disabled={busy || !review.canApply} onClick={() => run(async () => {
              const response = await api.post(`/api/workflows/${plan.token}/apply`, { reviewId: review.reviewId }); setResult(response.data.files);
            })}>確認重建並入庫修改集</Button>
            <p>將啟動獨立 SolidWorks 檢查。請先儲存並關閉既有 SolidWorks；檢查失敗不建立新版。</p>
          </div>}
      {result && <><div role="status"><h3 className="font-semibold">處理結果</h3>{result.map(row => <p key={row.documentId}>文件 {row.documentId} · Ver.{row.versionNo} · {labels[row.outcome] || '未知結果，請查版本紀錄'}</p>)}</div>
        <Button variant="secondary" disabled={busy} onClick={() => { sessionStorage.removeItem(`pdm-workflow-${documentId}`); setPlan(null); setBatchId(null); setResult(null); setReview(null); setRestore(null); }}>開始新的工作預覽</Button></>}
          <details><summary>取消本次新取得的鎖</summary>
            <Button variant="secondary" disabled={busy} onClick={() => run(async () => setRestore(await getBatchCheckoutPreview(documentId, actor.trim(), batchId)))}>預覽可復原項目</Button>
            {restore && <><p>可解除 {restore.restorableCount} 份；既有鎖、已入庫或後續新鎖不會解除。</p>
              {restore.items.map((item: any) => <p className="break-all" key={item.documentId}>{item.fileName} · {item.reason}</p>)}
              <Button disabled={busy || !restore.canRestore} onClick={() => run(async () => {
                await undoCheckOutDocument(documentId, { actor: actor.trim(), includeBatch: true, batchId });
                setRestore(null); setReview(null); setMessage('已安全處理本次批次；請關閉並重新開啟工作套件，建立新的修改計畫。');
              })}>確認解除本次可復原鎖</Button></>}
          </details>
        </>}
      </>}
      <div className="pt-2"><Button variant="secondary" disabled={busy} onClick={onClose}>關閉（不自動取消出庫）</Button></div>
    </div>
  </Modal>;
}
