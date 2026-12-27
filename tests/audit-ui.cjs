// Requires a fresh SWPdm.UiFixture and a Web build targeting only port 5010.
// Run with an isolated Playwright installation (see README). Does not automate the deployed service.
const {chromium} = require('playwright');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const api = 'http://127.0.0.1:5010', web = 'http://127.0.0.1:5175';

async function main() {
  const fixture = await (await fetch(api+'/health', {redirect:'error'})).json();
  assert(fixture.fixture && fixture.syntheticWorkflow, 'Refusing non-fixture API');
  const browser = await chromium.launch({channel:'msedge', headless:true});
  const p = await browser.newPage();
  const blocked = [], errors = [], http = [];
  p.setDefaultTimeout(10000);
  p.on('pageerror', e => errors.push(e.message));
  p.on('response', r => { if (r.status() >= 400) http.push([r.status(),new URL(r.url()).pathname.replace(/\/workflows\/[a-f0-9]+\//, '/workflows/:ticket/')]); });
  await p.route('**/*', route => {
    if ([api,web].includes(new URL(route.request().url()).origin)) return route.continue();
    blocked.push(route.request().url());
    return route.abort();
  });
  const snapshot = async name => {
    if (process.env.PDM_QC_SCREENSHOTS)
      await p.screenshot({path:path.join(process.env.PDM_QC_SCREENSHOTS, name+'.png')});
  };
  const btn = name => p.getByRole('button',{name,exact:typeof name === 'string'}).first();
  const click = name => btn(name).click();
  const seen = text => p.getByText(text).first().waitFor();
  const goto = url => p.goto(web+url,{waitUntil:'networkidle'});
  const row = async key => {
    await click(new RegExp('查看 '+key));
    await btn(/工作套件：選擇/).waitFor();
  };
  const scenario = async name => {
    const response = await fetch(api+'/fixture/scenario/'+name,{method:'POST',redirect:'error'});
    assert(response.ok);
  };
  const mock = (route,status,json) => p.route(api+'/api/'+route, r =>
    r.fulfill({status,json,headers:{'access-control-allow-origin':web}}));
  const clear = route => p.unroute(api+'/api/'+route);
  const file = (name='a.sldprt', value='isolated') =>
    ({name,mimeType:'application/octet-stream',buffer:Buffer.from(value)});
  try {
    await scenario('normal');
    for (const [width,height] of [[1440,900],[1024,768],[768,1024],[390,844],[320,700]]) {
      await p.setViewportSize({width,height});
      for (const url of ['/','/ingest','/documents']) {
        await goto(url);
        if (url === '/documents') {
          await seen(/共 65 份.*第 1 \/ 2 頁.*本頁 50 份/);
          assert.match(await p.locator('body').innerText(), /全部結果\s+65\s+缺失／待確認\s+1\s+已出庫\s+5\s+有新版參照\s+2/);
          if ([1440,768,320].includes(width)) await snapshot('vault-'+width);
        }
        const body = await p.locator('body').innerText();
        assert.doesNotMatch(body,/Not Found|Internal Server Error|HTTP [45]\d\d|\/api\//);
        assert.equal(await p.locator('[role=alert]:visible,.inline-error:visible').count(),0);
        assert.equal(await p.evaluate(() => document.documentElement.scrollWidth - innerWidth),0);
        assert.deepEqual(http,[]);
      }
      console.log('PASS 3 pages',width);
    }
    await p.setViewportSize({width:390,height:844});
    await goto('/documents');
    await p.locator('[data-document-row]:visible').filter({hasText:'WORK-C'}).first().click();
    await click(/工作套件：選擇/);
    await click(/建立／重新檢查/);
    await btn('只下載完整參照').waitFor();
    assert(await p.locator('[role=dialog]:visible').evaluateAll(nodes => nodes.length >= 1 && nodes.every(n => n.scrollWidth <= n.clientWidth)));
    await snapshot('mobile-plan');
    await p.setViewportSize({width:1440,height:900});
    await goto('/documents');
    await click('下一頁');
    await seen(/第 2 \/ 2 頁.*本頁 15 份/);
    const query = p.locator('form input');
    await query.fill('WORK-A');
    await click('篩選');
    await btn(/查看 WORK-A/).waitFor();
    await scenario('fail-search');
    await query.fill('WORK-REF');
    await click('篩選');
    await seen('目前無法載入圖面清單');
    assert.equal(await p.locator('[aria-label^="查看 "]:visible').count(),0);
    await snapshot('search-failure');
    await scenario('normal');
    await click(/重新載入清單/);
    await btn(/查看 WORK-REF/).waitFor();
    console.log('PASS P1-02');
    await goto('/ingest');
    const single = p.locator('#file-upload');
    await single.evaluate(element => {
      const transfer = new DataTransfer();
      transfer.items.add(new File(['notCAD'],'invalid.txt'));
      element.dispatchEvent(new DragEvent('drop',{bubbles:true,cancelable:true,dataTransfer:transfer}));
    });
    await seen(/檔案格式不支援/);
    assert.equal(await btn('直接入庫').count(),0);
    await single.setInputFiles(file('empty.sldasm',''));
    await seen(/檔案是空的/);
    await single.setInputFiles(file());
    await p.locator('#ingest-user').fill('  ');
    assert(await btn('直接入庫').isDisabled());
    await p.locator('#ingest-user').fill('User');
    await mock('web/upload-temp',400,{errors:{file:['請選擇正確檔案']}});
    await click('先解析屬性');
    await seen(/檔案驗證失敗：請選擇正確檔案/);
    await snapshot('file-error');
    await clear('web/upload-temp');
    await mock('web/upload-temp',200,{localFilePath:fixture.noopUploadPath});
    await mock('ingest/cad',200,{rootDocumentId:2,rootVersionId:2,rootOutcome:'Reused',files:[
      {partNumber:'CHILD',documentId:1,versionId:1},{partNumber:'ROOT',documentId:2,versionId:2}
    ]});
    await click('直接入庫');
    await seen('根文件沿用原版本');
    await seen('ROOT');
    assert.doesNotMatch(await p.locator('body').innerText(), /CHILD|已寫入/);
    await snapshot('root-reused');
    await click('繼續匯入');
    await clear('ingest/cad');
    await mock('ingest/cad',200,{files:[]});
    await single.setInputFiles(file());
    await click('直接入庫');
    await seen('無法確認入庫結果');
    await clear('ingest/cad');
    await goto('/documents');
    await row('TEST-058');
    await click('修改後入庫');
    const input = p.locator('#checkin-file-upload');
    await input.setInputFiles(file('invalid.txt'));
    await seen(/檔案格式不支援/);
    await input.setInputFiles(file('TEST-058_試用回饋驗證圖面.sldprt'));
    assert(await btn('確認入庫').isDisabled());
    await p.locator('#checkin-change-reason').fill('隔離測試');
    await p.locator('#checkin-user-name').fill('   ');
    assert(await btn('確認入庫').isDisabled());
    await seen('請填寫入庫人員後再確認入庫。');
    await p.locator('#checkin-user-name').fill('User');
    await clear('web/upload-temp');
    await mock('web/upload-temp',400,{errors:{file:['請改選支援的 CAD']}});
    await click('確認入庫');
    await seen(/檔案驗證失敗：請改選支援的 CAD/);
    await clear('web/upload-temp');
    await mock('web/upload-temp',200,{localFilePath:fixture.noopUploadPath});
    await click('確認入庫');
    await seen('入庫成功');
    assert.equal(await btn('預覽取消出庫').count(),0);
    await btn('檢查出庫狀態').waitFor();
    await clear('web/upload-temp');
    console.log('PASS P1-03 P2-03 P2-04 single');

    await goto('/documents');
    await row('WORK-C');
    await mock('versions/63/children',503,{});
    await click(/展開 WORK-B/);
    await btn('重新載入子件').waitFor();
    await clear('versions/63/children');
    await click('重新載入子件');
    await btn(/收合 WORK-B/).waitFor();
    await p.locator('[role=dialog],aside').getByText(/WORK-A/).first().waitFor();
    await mock('assemblies/62/check-updates',503,{});
    await click('Pack & Go');
    await btn('重新載入套件範圍').waitFor();
    assert.equal(await btn(/下載原簽入版本/).count(),0);
    await snapshot('pack-retry');
    await clear('assemblies/62/check-updates');
    await click('重新載入套件範圍');
    await seen(/包含關聯 2D 工程圖（1）/);
    assert(await p.locator('[role=dialog] input[type=checkbox]').last().isChecked());
    const download = async name => {
      const [d] = await Promise.all([p.waitForEvent('download'),click(name)]);
      assert.equal(await d.failure(),null);
      return fs.readFileSync(await d.path());
    };
    await download(/下載原簽入版本/);
    console.log('PASS P2-02 P2-05');

    const acquire = async (root, childOnly) => {
      await goto('/documents');
      await row(root);
      await click(/工作套件：選擇/);
      await click(/建立／重新檢查/);
      if (childOnly) {
        await p.getByLabel(new RegExp(root+'.*修改用途')).selectOption('reference');
        await p.getByLabel(/WORK-A.*修改用途/).selectOption('edit');
      }
      await p.getByLabel(/操作人（非登入驗證/).fill('audit');
      return download('出庫所選並下載套件');
    };
    const restore = async () => {
      await p.getByText('取消本次新取得的鎖').click();
      await click('預覽可復原項目');
      await seen(/可解除 1 份；既有鎖/);
      await click('確認解除本次可復原鎖');
    };
    await acquire('WORK-REF',false);
    await restore();
    await seen(/已無可復原的新鎖/);
    assert.equal(await p.evaluate(() => sessionStorage.getItem('pdm-workflow-64')),null);
    await snapshot('reset');
    await click('關閉');
    await click(/工作套件：選擇/);
    await btn(/建立／重新檢查/).waitFor();
    assert.equal(await btn('重新下載同一套件').count(),0);
    console.log('PASS P2-01');

    const bytes = await acquire('WORK-C',true);
    assert.deepEqual(await download('重新下載同一套件'),bytes);
    await acquire('WORK-B',true);
    for (const [root,n] of [['WORK-B',0],['WORK-C',1]]) {
      await goto('/documents');
      await row(root);
      await click('檢查出庫狀態');
      await p.locator('#cancel-checkout-actor').fill('audit');
      await p.locator('input[name=restore-scope]').last().check();
      await click('載入我的出庫批次');
      await p.locator('#restore-batch').selectOption({index:1});
      await click('重新檢查出庫狀態');
      await seen(new RegExp('可解除 '+n+' 份；保留 0 份'));
      assert.equal(await btn('確認解除 '+n+' 份圖檔').isDisabled(),n === 0);
      if (!n) await seen(/本次均沿用原有鎖/);
      await snapshot(n ? 'child-only' : 'no-new-lock');
    }
    console.log('PASS P1-01 both lists');

    await goto('/documents');
    await row('WORK-C');
    await click(/工作套件：選擇/);
    const upload = p.locator('input[type=file]').last();
    await upload.setInputFiles(file('invalid.zip'));
    await seen('預檢前請填寫變更原因。');
    assert(await btn('預檢修改與參照版本').isDisabled());
    await p.locator('textarea').last().fill('隔離測試');
    await click('預檢修改與參照版本');
    await seen('預檢未通過，不能入庫');
    await upload.setInputFiles(file('valid.zip',bytes));
    await click('預檢修改與參照版本');
    await btn('確認沿用原版本').waitFor();
    assert.equal(await btn('確認重建並入庫修改集').count(),0);
    await btn('確認沿用原版本').scrollIntoViewIfNeeded();
    await snapshot('reuse-confirm');
    await click('確認沿用原版本');
    await seen(/本批次仍有 1 份鎖可復原/);
    await restore();
    await seen(/本批次沒有可復原的鎖/);
    await click('返回圖檔中心');
    await goto('/documents');
    await row('WORK-A');
    await btn('檢查出庫狀態').waitFor();
    console.log('PASS P2-04 ZIP P3-01 P1-01 release');
    assert.deepEqual(errors,[]);
    assert.deepEqual(blocked,[]);
    assert.deepEqual(http, [
      [503, '/api/documents/search'], [400, '/api/web/upload-temp'], [400, '/api/web/upload-temp'], [503, '/api/versions/63/children'],
      [503, '/api/assemblies/62/check-updates'], [409, '/api/workflows/:ticket/precheck']
    ]);
    console.log('PASS no unexpected HTTP errors, browser exceptions or non-fixture requests');
  } catch (e) {
    await snapshot('failed-step');
    console.error((await p.locator('body').innerText()).slice(-500), errors, http);
    throw e;
  } finally {
    await scenario('normal');
    await browser.close();
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
