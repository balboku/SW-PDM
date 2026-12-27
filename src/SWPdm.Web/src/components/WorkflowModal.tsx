import { useEffect, useRef, useState } from 'react';
import { api, getBatchCheckoutPreview, undoCheckOutDocument } from '../lib/api';
import { isAxiosError } from 'axios';
import { isBatchPreview, type BatchPreview } from '../lib/vault-model';
import { allSelectedLocksReleased, blockingWorkflowChecks, type WorkflowFileCheck, type WorkflowOutcome } from '../lib/workflow-feedback';
import { Modal, Button } from './ui';

type Version = { versionId: number; versionNo: number; lifecycleState: string };
type FileRow = { file: { documentId: number; versionId: number; versionNo: number; fileName: string; documentType: string;
  dependencies: { versionId: number; fileName: string }[] }; partNumber?: string; checkedOutBy?: string; editable: boolean; versions: Version[] };
type Use = { documentId: number; versionId: number; versionNo: number; fileName: string; isCurrentParent: boolean;
  referencesOlderVersion: boolean; isSuppressed: boolean; depth: number; evidence: string };
type Impact = { uses: Use[]; candidates: unknown[]; truncated: boolean; cycleDetected: boolean };
type Plan = { token: string; files: FileRow[]; rootDocumentId: number; expiresAt: string; impact: Impact };
type Review = { reviewId: string; canApply: boolean; files: WorkflowFileCheck[]; updateCount: number };
const labels: Record<string, string> = { Reused: '沿用版本', CreateVersion: '預計建立新版', CreatedVersion: '已建立新版',
  ChangedWithoutCheckout: '未出庫卻已修改', NotProvided: '套件缺少此檔案', ReferenceOnlySelection: '僅供參照，不更新庫內版本' };

async function loadRestorePreview(documentId: number, actor: string, batchId: string) {
  const data = await getBatchCheckoutPreview(documentId, actor.trim(), batchId);
  if (!isBatchPreview(data, documentId, batchId, actor)) throw new Error('Invalid checkout batch preview');
  return data;
}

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
  const [restore, setRestore] = useState<BatchPreview | null>(null);
  const [upload, setUpload] = useState<File | null>(null);
  const [reason, setReason] = useState('');
  const [review, setReview] = useState<Review | null>(null);
  const [result, setResult] = useState<WorkflowOutcome[] | null>(null);
  // undefined: checking; null: could not verify; a number: verified batch count.
  const [restorableCount, setRestorableCount] = useState<number | null | undefined>();
  const [lockCheckAttempt, setLockCheckAttempt] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [precheckError, setPrecheckError] = useState('');
  const [message, setMessage] = useState('');
  const feedbackHeading = useRef<HTMLHeadingElement>(null);
  const resetPlan = () => {
    setActor(''); setReason('');
    setPlan(null); setImpact(null); setBatchId(null); setRestore(null); setReview(null); setResult(null);
    setRestorableCount(undefined);
    setParents([]); setOverrides({}); setRoles({}); setUpload(null); setError(''); setPrecheckError(''); setMessage('');
  };
  const endPlan = () => {
    sessionStorage.removeItem(`pdm-workflow-${documentId}`);
    resetPlan();
  };
  useEffect(() => {
    resetPlan();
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
  const run = async (action: () => Promise<void>, errorTarget: 'workflow' | 'precheck' = 'workflow') => {
    if (busy) return;
    setBusy(true); setError(''); setMessage('');
    try { await action(); } catch (e) {
      let problem = isAxiosError(e) ? e.response?.data : null;
      if (problem instanceof Blob) { try { problem = JSON.parse(await problem.text()); } catch { problem = null; } }
      const detail = problem?.detail || '操作未完成，請保留本機檔案並重新檢查；不要重複送出。';
      if (errorTarget === 'precheck') setPrecheckError(detail);
      else setError(detail);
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
  const selectedLocksReleased = !!result && allSelectedLocksReleased(selected.map(row => row.file.documentId), result);
  useEffect(() => {
    if (!isOpen || !result || !batchId || selectedLocksReleased) return;
    let current = true;
    setRestorableCount(undefined);
    loadRestorePreview(documentId, actor, batchId)
      .then(data => { if (current) setRestorableCount(data.restorableCount); })
      .catch(() => { if (current) setRestorableCount(null); });
    return () => { current = false; };
  }, [isOpen, result, batchId, selectedLocksReleased, documentId, actor, lockCheckAttempt]);
  useEffect(() => {
    if (!isOpen || !(result || precheckError || review?.canApply === false)) return;
    feedbackHeading.current?.focus({ preventScroll: true });
    feedbackHeading.current?.scrollIntoView({ block: 'center' });
  }, [isOpen, precheckError, review, result]);
  const close = () => {
    if (busy) return;
    if (result && (selectedLocksReleased || restorableCount === 0)) {
      endPlan();
    }
    onClose();
  };
  const blockers = review && !review.canApply ? blockingWorkflowChecks(review.files) : [];
  const canShowRestore = !!batchId && (!result || (!selectedLocksReleased && (restorableCount ?? 0) > 0));
  const parentOptions = Array.from(new Map((impact?.uses ?? []).filter(u => u.isCurrentParent && u.evidence === 'StoredVersionLink')
    .map(u => [u.documentId, u])).values());
  return <Modal isOpen={isOpen} onClose={close} title="工作套件：只出庫要修改的圖檔">
    <div className="min-w-0 space-y-4 text-sm text-gray-200" aria-busy={busy}>
      {error && <div role="alert" className="break-words rounded border border-red-700 bg-red-950/30 p-3">{error}</div>}
      {message && !result && <p role="status" className="rounded border border-green-700 p-3">{message}</p>}
      {busy && <p role="status">正在檢查，請稍候；完成前請勿關閉視窗。</p>}
      {result ? <>
        <div role="status" className="space-y-2 rounded border border-green-700 p-3">
          <h3 ref={feedbackHeading} tabIndex={-1} className="font-semibold">入庫處理完成</h3>
          {selectedLocksReleased ? <p>本次出庫的修改鎖已解除，可返回圖檔中心查看新版。</p> :
            !batchId || restorableCount === null ? <p>目前無法確認本批次的鎖定狀態。請重新檢查，或返回圖檔中心查看各檔案的出庫狀態。</p> :
            restorableCount === undefined ? <p>正在確認本批次是否仍有可復原的鎖…</p> :
            restorableCount > 0 ? <p>本批次仍有 {restorableCount} 份鎖可復原。不再修改時，可先預覽再解除。</p> :
            <p>本批次沒有可復原的鎖。若圖檔仍有其他出庫鎖，請回圖檔中心確認。</p>}
          {result.map(row => <p key={row.documentId}>文件 {row.documentId} · Ver.{row.versionNo} · {labels[row.outcome] || '未知結果，請查版本紀錄'}</p>)}
        </div>
        {!selectedLocksReleased && batchId && restorableCount === null && <Button variant="secondary" disabled={busy}
          onClick={() => setLockCheckAttempt(attempt => attempt + 1)}>重新檢查批次鎖定</Button>}
      </> : <>
      <p>完整取得參照，明確選擇修改範圍；工程圖的 3D 參照不必一起出庫。</p>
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
            <label className="block">2. 上傳修改後的完整 ZIP<input type="file" accept=".zip" className="mt-2 block w-full min-w-0" disabled={busy}
              onChange={e => { setUpload(e.target.files?.[0] ?? null); setReview(null); setPrecheckError(''); }} /></label>
            <label className="block">變更原因（必填）<textarea className="mt-1 block w-full rounded bg-gray-800 p-2" value={reason} maxLength={1000} disabled={busy}
              onChange={e => { setReason(e.target.value); setReview(null); setPrecheckError(''); }} /></label>
            {!review && (!upload || !reason.trim()) && <p className="text-amber-300">預檢前請{[!upload && '選擇完整 ZIP', !reason.trim() && '填寫變更原因'].filter(Boolean).join('並')}。</p>}
            <Button disabled={busy || !upload || !reason.trim()} onClick={() => run(async () => {
              const form = new FormData(); form.append('file', upload!); form.append('reason', reason);
              setReview(null); setPrecheckError('');
              setReview((await api.post(`/api/workflows/${plan.token}/precheck`, form, { headers: { 'Content-Type': 'multipart/form-data' } })).data);
            }, 'precheck')}>預檢修改與參照版本</Button>
          {(precheckError || review?.canApply === false) && <div role="alert" className="space-y-2 break-words rounded border border-amber-600 bg-amber-950/30 p-3">
            <h3 ref={feedbackHeading} tabIndex={-1} className="font-semibold">預檢未通過，不能入庫</h3>
            <p>依下列原因修正檔案，重新選擇完整 ZIP，再按「預檢修改與參照版本」。</p>
            {precheckError ? <p>{precheckError}</p> : blockers.length > 0 ? <ul className="space-y-2">
              {blockers.map(file => <li key={file.documentId} className="rounded border border-gray-700 p-2">
                <p className="break-all font-medium">{file.fileName} · {labels[file.state]}</p><p>{file.nextStep}</p>
              </li>)}
            </ul> : <p>未取得明確的阻擋明細。請保留修改檔，重新下載同一套件核對檔案；若仍無法預檢，請聯絡維護人員。</p>}
          </div>}
          {review?.canApply && <div className="space-y-2">
            <h3 className="font-semibold">3. 確認預檢：預計建立 {review.updateCount} 份新版</h3>
            {review.files.map(file => <div className="break-all rounded border border-gray-700 p-2" key={file.documentId}><p>{file.fileName} · {labels[file.state] || '未知結果'}</p><p>{file.nextStep}</p></div>)}
            <Button disabled={busy} onClick={() => run(async () => {
              const response = await api.post(`/api/workflows/${plan.token}/apply`, { reviewId: review.reviewId });
              setRestore(null); setRestorableCount(undefined); setResult(response.data.files);
            })}>{review.updateCount === 0 ? '確認沿用原版本' : '確認重建並入庫修改集'}</Button>
            {review.updateCount === 0
              ? <p>內容未變更，將沿用原版本，不啟動 SolidWorks，也不會自動解除出庫鎖。確認後請檢查鎖定狀態。</p>
              : <p>將啟動獨立 SolidWorks 檢查。請先儲存並關閉既有 SolidWorks；檢查失敗不建立新版。</p>}
          </div>}
        </>}
      </>}
      </>}
      {canShowRestore && batchId && <details><summary>取消本次新取得的鎖</summary>
            <Button variant="secondary" disabled={busy} onClick={() => run(async () => {
              const data = await loadRestorePreview(documentId, actor, batchId);
              setRestore(data);
              if (result) setRestorableCount(data.restorableCount);
            })}>預覽可復原項目</Button>
            {restore && <><p>可解除 {restore.restorableCount} 份；既有鎖、已入庫或後續新鎖不會解除。</p>
              {restore.items.map((item) => <p className="break-all" key={item.documentId}>{item.fileName} · {item.reason}</p>)}
              {!restore.items.length && <p>本次均沿用原有鎖，沒有新鎖需要解除。</p>}
              {!restore.canRestore && !result && <Button variant="secondary" disabled={busy} onClick={endPlan}>結束此計畫，保留既有鎖</Button>}
              <Button disabled={busy || !restore.canRestore} onClick={() => run(async () => {
                setRestore(null); setReview(null); setPrecheckError('');
                const reply = await undoCheckOutDocument(documentId, { actor: actor.trim(), includeBatch: true, batchId });
                if (reply?.scope !== 'CheckoutBatch' || reply.batchId !== batchId ||
                    !Number.isSafeInteger(reply.restoredCount) || reply.restoredCount < 0 || reply.restoredCount > restore.restorableCount)
                  throw new Error('Invalid restore result');
                const remaining = await loadRestorePreview(documentId, actor, batchId);
                if (result) setRestorableCount(remaining.restorableCount);
                if (remaining.canRestore) {
                  setRestore(remaining);
                  setError('仍有本次新鎖，請核對下方可復原項目。');
                } else if (!result) {
                  endPlan();
                  setMessage(`本次已解除 ${reply.restoredCount} 份鎖，已無可復原的新鎖。可直接建立新預覽。`);
                }
              })}>確認解除本次可復原鎖</Button></>}
          </details>}
      <div className="pt-2"><Button variant="secondary" disabled={busy} onClick={close}>{result ? '返回圖檔中心' : batchId ? '關閉（不自動取消出庫）' : '關閉'}</Button></div>
    </div>
  </Modal>;
}
