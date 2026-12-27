# SW-PDM 專案檢查修正｜2026-12-27

範圍：[原始檢查](project-audit-2026-12-27.md) 9 個操作情境、3 項套件效能修改、ESLint 與可確認未用的內部程式。基準 `main@fb9c0bf`，分支 `codex/pdm-audit-20261227`。只在獨立工作區驗證，不是部署紀錄。未使用原工作區 WIP、目前 PostgreSQL、歷史 BOM、原 Vault 或正式服務，未執行 migration。

## 驗收範圍

以 [README](../../README.md) 的指令重跑。Release 後端契約 **194/194**，SQLite 記憶體、暫存檔案及合成 CAD；Node **46/46**，略過及 TODO 均 0。Web 的 ESLint（零警告）、嚴格 TypeScript 未使用檢查及 Vite 建置通過。Vite 提醒瀏覽器相容資料庫有更新；未升級無關套件。測試前清空當次子程序的 `SWPDM_CONTRACT_PG` 環境變數，不更改使用者設定。

[Edge 回歸程式](../../tests/audit-ui.cjs) 限定 127.0.0.1 的 5010 合成 API 及 5175 Web；另外攔截非測試主機請求。首次驗證發現樣式表引用外部字型，已移除遠端載入，優先使用裝置字型。5 種視窗 1440×900、1024×768、768×1024、390×844、320×700 分別檢查系統概覽、首次匯入、圖檔中心。正常初始畫面共 15 組，橫向溢出 0，無可見 alert、inline-error、HTTP 失敗、Not Found、外部請求或瀏覽器例外。測試庫初始 65 份、缺失 1、已出庫 5、有新版 2，分頁 50＋15。測試資料只用於驗證，不代表生產資料。

[桌面](audit-fixes-2026-12-27/vault-1440.png) · [平板](audit-fixes-2026-12-27/vault-768.png) · [手機](audit-fixes-2026-12-27/vault-320.png) · [手機套件](audit-fixes-2026-12-27/mobile-plan.png)

| 原始 ID | 修正及實測結果 |
| --- | --- |
| P1-01 | 後端依既有批次識別方式提供 `rootLockAcquired`；沒有旗標的舊回應仍必須含根鎖。從 C 只出庫 A，預覽列出 [A 一份](audit-fixes-2026-12-27/child-only.png)；從 B 沿用同一人 A 的鎖，清單正常，[沒有新鎖、解除停用](audit-fixes-2026-12-27/no-new-lock.png)。再回 C 交回未改 ZIP，預覽及解除 A，核對 A 已可出庫。錯人、錯批次、缺根、重複、無效版號及時間保護見 [前端測試](../../tests/vault-integrity.test.mjs)與[後端契約](../../tests/SWPdm.ContractTests/SelectiveBatchRestoreTests.cs)。 |
| P1-02 | 查 WORK-A 後查 WORK-REF，注入 503，[無舊列](audit-fixes-2026-12-27/search-failure.png)；重試顯示 WORK-REF。 |
| P1-03 | 模擬 CHILD 排第一、第二筆 ROOT 才是根版本，[正確顯示 ROOT 沿用](audit-fixes-2026-12-27/root-reused.png)。缺根回應提示先查版本，避免重送。 |
| P2-01 | WORK-REF 取消後再次查批次，確認沒有可復原鎖才結束舊計畫。[直接可重建](audit-fixes-2026-12-27/reset.png)，本分頁基準已清除，關閉再開不出現舊 ZIP 欄位。 |
| P2-02 | WORK-B 子件第一次 503，按一次重新載入後仍展開且可見 WORK-A。 |
| P2-03 | 拖入不支援格式、選空檔皆先阻擋；單檔與修改後入庫的模擬 400 都顯示 [欄位原因及重選提示](audit-fixes-2026-12-27/file-error.png)。 |
| P2-04 | 人員或一般修改原因空白不可送出；合成 TEST-058 入庫成功後不顯示解除入口，回明細確認已解鎖。工作 ZIP 缺原因顯示下一步；無效 ZIP 實際預檢 409，換正確 ZIP 可繼續。 |
| P2-05 | 查詢版本與工程圖 503 時[不顯示假零筆或下載入口](audit-fixes-2026-12-27/pack-retry.png)。重試後含一張工程圖、預設勾選，原簽入版本可下載。 |
| P3-01 | [零更新確認沿用](audit-fixes-2026-12-27/reuse-confirm.png)，明示不啟動 SolidWorks、不自動解鎖。原工作套件重下載內容相同。 |

錯誤情境：搜尋使用測試伺服器的故障模式；上傳暫存路徑、單檔根回應、兩次檔案欄位錯誤、子節點及套件查詢故障由瀏覽器攔截提供；重試讀取、TEST-058 修改入庫、套件下載／出庫／預檢／沿用／復原使用測試後端。腳本核對故障清單，額外錯誤會令驗收失敗。桌面完成主要操作，手機另測套件彈窗；未在每種尺寸重做每一條流程。

## 效能與清理

- [工作套件](../../src/SWPdm.Api/Services/PackageWorkflowService.cs)：每次驗證重新讀取本批版本及 BOM，分組後逐檔核對資料庫摘要、來源內容與鎖。預檢也改為集合查詢；不沿用上次驗證資料。
- [打包](../../src/SWPdm.Api/Services/CadPackageService.cs)：按層查 BOM、預取子版本。打包一次產出 manifest 與工作基準，限制計入兩份中繼資料；一般 Pack & Go 不帶票。後端測試對照工作基準、manifest、預覽與重下載。
- [查詢回歸測試](../../tests/SWPdm.ContractTests/PackageQueryTests.cs)：同層子件從 2 增至 34，連根共 3→35 檔。攔截 EF 非同步讀取命令，普通 ZIP 與工作票重新下載各自的次數與小套件相同且大於零。這不代表任意深度、工程圖探索或原生 CAD 的成本固定。
- [計時](../../tests/measure-ui-fixture.mjs)：全新 65 份文件的合成 API，10 個端點，兩輪合計 300 次正式樣本，全部成功。暖機與方法同原始檢查，單位毫秒。

| 操作 | 原始兩輪中位數 | 修改後兩輪中位數 | 修改後兩輪最大值 |
| --- | --- | --- | --- |
| 工作套件預覽 | 167.49 / 160.34 | 63.46 / 56.60 | 73.08 / 141.89 |
| Pack & Go | 137.38 / 146.34 | 40.07 / 43.06 | 56.69 / 59.59 |

其他端點亦受主機負載影響。數值是本機觀測，非前後交錯控制實驗，不能推算正式環境加速比例或記憶體節省量。

清除 3 個未呼叫私有方法、3 個多餘 React 匯入、2 個前端未用函式及 4 個前端樣板檔。由實際的 checkoutTargets 測試取代只測舊工具的案例。以上可從基準版還原。補齊原 ESLint 設定的套件，修正型別及 hooks，不停用檢查。保留可直接存取的 public/icons.svg、既有 API／DTO、診斷工具與外部用途未確認的檔案。

限制：未做實機 SolidWorks、正式 PostgreSQL、真實多人、實體觸控或真人理解度驗收。測試庫及測試 Web 已停止。未合併、推送或部署。
