# SW-PDM 專案檢查｜2026-12-27

基準：本機 `main@fb9c0bf`，隔離分支 `codex/pdm-audit-20261227`。**介面驗收未通過**：最需要先處理的是子件批次無法在前端復原。這是介面拒收合法回應，並非已誤解鎖。此次只加測試、量測程式和文件，未刪除候選檔或修改產品行為。

## 1. 未使用檔案與程式碼

清點基準版 484 個追蹤檔（含 107 個 C#、19 個 TS/TSX）。另比對原工作區 `codex/trial-feedback-20261016@3d36d1c` 的現存追蹤檔及非忽略新檔，未搬入舊變更。以 Git 檔案清單、TypeScript AST、嚴格未用檢查、識別字引用、專案檔、路由與測試交叉檢查。排除實體 Vault、機密設定、第三方相依及忽略的建置輸出；EF 遷移、反射載入、對外 API 和歷史證據不能靠字串次數判定可刪。下列均為候選，未動原檔。

| 證據 | 位置 | 判定 |
| --- | --- | --- |
| 全庫只有定義；下載端點第 407 行已走 `CadPackageService.BuildAsync` | [DocumentEndpoints.cs](../../src/SWPdm.Api/Endpoints/DocumentEndpoints.cs) 的 `ResolveLatestPackageFilesAsync`（808）、`ResolveOverriddenPackageFilesAsync`（1006）、`SanitizeFileName`（1089） | 3 個私有方法，優先清理候選。不要連帶刪除仍供預覽使用的工程圖查詢。 |
| TypeScript TS6133 | `src/SWPdm.Web/src/` 下 `App.tsx`、`components/ui.tsx`、`pages/Dashboard.tsx` 第 1 行 | 只有預設 React 匯入未讀取，具名 hooks 等仍在使用。 |
| 無匯入或資源引用；主入口載入的是 index.css | `src/SWPdm.Web/src/App.css`、`src/assets/{hero.png,react.svg,vite.svg}`（相對 Web）、`public/icons.svg` | 5 個樣板候選。public 仍可直接用 URL 存取；`favicon.svg` 有引用，保留。 |
| 全庫只有定義 | [api.ts:189](../../src/SWPdm.Web/src/lib/api.ts) 的 `checkInDocument` | 前端未呼叫；實際修改用 `ingestCad`。後端 `/checkin` 是舊解鎖別名，有契約測試，不是廢棄路由。 |
| 只有測試呼叫 | [ui-model.ts](../../src/SWPdm.Web/src/lib/ui-model.ts) 的 `uniqueRelatedFiles` | 現行出庫用 `checkoutTargets`，不把 where-used 父件當鎖定目標。先核對舊測試目的。 |
| 公開型別只有宣告 | `src/SWPdm.Api/Contracts/AllocateNumberRequest.cs`、`ConfigurationStatusResponse.cs` | 未見專案呼叫；設定狀態目前回傳匿名物件。外部消費者未查證。 |
| 不在方案或程式引用中 | `scratch/LicenseDiag.csproj`、`scratch/ThumbnailExtractor_out/` 的 EXE、PDB、兩個 DLL | 診斷專案沒有追蹤的 C# 入口。Interop 副本與 lib 下檔案 SHA-256 相同；不代表獨立工具不需要同目錄 DLL。 |

`npm --prefix src/SWPdm.Web run lint` 無法執行：乾淨安裝缺少 ESLint，設定檔引用的工具也未完整宣告。未擅自升級依賴。可重跑 `src/SWPdm.Web/node_modules/.bin/tsc.cmd -p src/SWPdm.Web/tsconfig.build.jsonc --noUnusedLocals --noUnusedParameters`；這不取代 ESLint。

## 2. 選擇性修改與批次復原回歸

- [新增後端案例](../../tests/SWPdm.ContractTests/SelectiveScopeTests.cs)：同名零件只改其中一個，分別納入／排除父組件。核對他人的同名件鎖、版本總數、未選工程圖、原 BOM 及新父件的兩條參照。另驗證合法預檢後改交缺檔或重複檔名 ZIP，舊核准必須 409，資料與檔案快照不變，重新預檢後才可送出。新增 4/4；Release 全套 SQLite **193/193**。
- [前端契約測試](../../tests/vault-integrity.test.mjs)：新增錯誤身分／根文件／批號／數量與重複項目的保護案例，以及兩個執行斷言的已知失敗 `test.todo`。合計 **42 通過、2 TODO**，兩者均為「期望 true，實際 false」。修復後移除 TODO 並保留舊一般批次缺根鎖的拒絕案例。建置通過，後端有既有 xUnit2031 警告。
- 依 [README](../../README.md) 重跑。此處為隔離 SQLite、合成 CAD 與記憶體測試；沒有執行正式 migration、接觸 5432/swpdm、歷史 BOM、原 Vault 或啟動 SolidWorks。沒有將本次結果視為原生 CAD、實際 PostgreSQL 或多人接受度驗收。

## 3. 效能：工作套件預覽最慢

使用 [量測腳本](../../tests/measure-ui-fixture.mjs)。依 README 在獨立工作區啟動全新的 5010 測試 API，另開 PowerShell 執行 `node tests/measure-ui-fixture.mjs`。不需要 Web；腳本拒絕非正常測試環境。請勿和手動操作共用該 fixture，重複建立預覽會占用並淘汰記憶體工作基準。停止測試程序可丟棄資料。

本機迴圈連線、Release、SQLite、65 份文件；組件 WORK-C 含兩層組件及兩個零件，影響分析從 WORK-A 開始。每項暖機 2 次、量 15 次，輪換起始順序、循序執行，計到回應本文讀完。兩輪各 150 次正式樣本均 HTTP 200。單位 ms：

| 操作 | 第一輪中位數 | 重跑中位數 | 重跑最大值 |
| --- | ---: | ---: | ---: |
| 工作套件預覽 | 167.49 | 160.34 | 341.50 |
| Pack & Go ZIP | 137.38 | 146.34 | 265.34 |
| 搜尋 TEST | 32.47 | 53.14 | 241.18 |
| 清單 50 筆 | 30.82 | 42.47 | 265.16 |
| 跨版本影響 | 27.99 | 31.54 | 80.09 |
| 關聯 | 15.73 | 20.27 | 162.49 |
| 完整性 | 10.74 | 16.63 | 73.93 |
| 參照更新 | 8.45 | 12.23 | 35.44 |
| BOM 子件 | 8.81 | 7.21 | 26.39 |
| 文件明細 | 6.20 | 10.77 | 35.53 |

兩輪排名前二一致。預覽會呼叫同一套打包程式，另做影響分析、驗證與工作基準封裝。表格是請求耗時，不能相減當作精確分段計時；未比較真實 CAD 重建、入庫寫入、跨機網路或瀏覽器繪製。

### 三項可先做的修正（尚未套用）

1. **批次讀取驗證資料。** [PackageWorkflowService.ValidateAsync](../../src/SWPdm.Api/Services/PackageWorkflowService.cs) 第 176–183 行每檔查 BOM、版本。一次取本批版本及 BOM、依 ID 分組，以兩次集合查詢取代逐檔查詢。每次驗證仍要重新查，保留逐檔來源校驗、空 BOM、缺版及鎖競爭的拒絕條件。
2. **按層展開 BOM。** [CadPackageService](../../src/SWPdm.Api/Services/CadPackageService.cs) 第 260–300 行已有單版本快取，但仍逐節點查詢。先載入本層父版本的 BOM 和缺少的子版本，沿用現有快取與選版規則。以大量共用件量 SQL 次數，並對照原始／指定版本套件的檔案與參照。
3. **減少整包 ZIP 複製。** 建包時預先配置本次 ticket，讓工作套件專用路徑在第一次寫 ZIP 時就加入 `baseline.json`，同時回傳記憶體內的 manifest 資料。避免 [PlanAsync](../../src/SWPdm.Api/Services/PackageWorkflowService.cs) 第 29–46 行重開、讀出、複製再更新 ZIP。一般下載不可夾帶 ticket；完整驗證及容量檢查通過後才登錄，失敗不留下可用基準。比較分配量與預覽中位數，並核對同一票重下載內容一致。

使用思考習慣：#證據基礎、#變數控制、#可驗證性

## 4. 維護入口

[根目錄 README](../../README.md) 分開說明本機成品、隔離建置、操作選擇、故障恢復、測試與規格。沒有把舊測試紀錄的筆數、發布分支或會更新資料庫的腳本當作今天的預設操作。

## 5. 表單、按鈕與連結

### 檢查方法與範圍

- 以 TypeScript AST 走訪全部 13 個 TSX：42 處原生 button、32 處共用 Button 使用點。扣掉共用 Button 自身的 1 個原生實作，共 **73 個按鈕宣告位置**，不是 73 個同時可見的按鈕。另含 1 個 HTML form、17 個 input、7 個 select、2 個 textarea。其餘操作面板靠按鈕事件送出，不只查 form 標籤。
- 核對所有按鈕事件或表單送出，未發現完全沒有綁定的按鈕。3 個選單目的地與 6 個頁內連結位置均對應已註冊頁面；另外 1 個 Link 是共用選單實作。Web 的 29 種 API 路徑樣式皆可對應到後端路由，含舊版別名；路徑比對不等於每種回應都正確。另查 40 份 Markdown 內的 281 個相對路徑，目標檔案或目錄均存在；未測外部網址或頁內錨點。
- 2026-12-27 11:21–11:31（台北），Microsoft Edge 無頭瀏覽器，使用 `http://127.0.0.1:5175` 的前端建置與 `127.0.0.1:5010` 測試 API。三頁各自重新載入，1440×900、1024×768、768×1024、390×844、320×700 共 15 組，頁面橫向溢出均 0 px；正常初始畫面無可見 alert、inline-error、HTTP 4xx/5xx、Not Found 或 API 路徑錯誤。初始清單 65 份、缺失 1、已出庫 5、有新版 2；首頁 50，第二頁 15。空庫是另行注入的情境。
- [桌面](project-audit-2026-12-27/base-1440-documents.png) · [1024 寬](project-audit-2026-12-27/base-1024-documents.png) · [手機](project-audit-2026-12-27/base-390-documents.png) · [手機操作套件](project-audit-2026-12-27/mobile-plan.png)。390 寬從卡片開啟預覽，兩層對話框各自 scrollWidth = clientWidth。320 寬搜尋範例字尾顯示不全。不是每個條件分支都在每種尺寸重做，未做真人五秒理解或實體觸控測試。

### 需處理的問題（依影響排序）

| ID | 重現與實際結果 | 原因與修正方向 |
| --- | --- | --- |
| P1-01 子件批次無法復原 | WORK-C 只出庫 WORK-A → 從 C「檢查出庫狀態」選本人批次 → 重新檢查。HTTP 200、root 61、items [63]、可復原 1；[畫面卻報錯並禁用解除](project-audit-2026-12-27/rootless-200.png)。從 WORK-B 再沿用同一人的 A 鎖，預覽 200、items []、可復原 0；批次清單 200、acquiredCount 0 也[被整份拒絕](project-audit-2026-12-27/zero-list.png)。 | [vault-model.ts:15–20](../../src/SWPdm.Web/src/lib/vault-model.ts) 要求非空且含根，兩個彈窗共用；[CancelCheckoutModal:45](../../src/SWPdm.Web/src/components/CancelCheckoutModal.tsx) 又要求新鎖數大於 0。以後端驗明的批次類型明示「本次是否取得根鎖」，選擇性空批次顯示免處理。維持舊批次缺根、錯人、錯版、重複項目與時間不符的保護；不得僅移除檢查。 |
| P1-02 搜尋失敗仍可操作舊文件 | 先篩 WORK-A，再讓 WORK-REF 搜尋失敗。顯示載入失敗，卻[留下 A 的資料列](project-audit-2026-12-27/stale-list.png)，實測可開 A 並使用出庫入口。 | [Documents:404–430、790、848](../../src/SWPdm.Web/src/pages/Documents.tsx) 失敗只更新錯誤訊息。清空或明示上次結果並停用舊列；重試成功才恢復操作。 |
| P1-03 匯入完成可能顯示錯誤品號 | 模擬合法回應：根文件 ROOT、第一筆 CHILD、rootOutcome=Reused。畫面顯示 CHILD 並宣稱已寫入。這是回應模擬，不是真 CAD 上傳。 | [Upload:246–254](../../src/SWPdm.Web/src/pages/Upload.tsx) 固定讀 files[0]，但 [入庫服務:120–143](../../src/SWPdm.Api/Services/PdmIngestionService.cs) 依來源路徑排序。請依 rootDocumentId、rootVersionId 找根並區分 Reused、建立新版與結果不明。 |
| P2-01 復原後指引走不通 | 有根鎖的 WORK-REF 復原成功，照提示關閉再開套件，仍顯示[舊批次與上傳欄位](project-audit-2026-12-27/after-restore.png)，沒有建立預覽按鈕。關閉明細、重選文件才重新取得入口。 | [WorkflowModal:47–66、114–124、246–253](../../src/SWPdm.Web/src/components/WorkflowModal.tsx) 成功取消未清除批次及工作基準。核對沒有可復原鎖後清除過期狀態，保留尚未處理的鎖及本機檔案。 |
| P2-02 重新載入子件後節點收合 | 展開 WORK-B 時故障一次，恢復 API，再按「重新載入子件」。200 回傳 1 筆、[畫面仍為 0 筆](project-audit-2026-12-27/child-collapse.png)；[再展開才出現 WORK-A](project-audit-2026-12-27/child-expanded.png)。 | [BomTreeView:40–60、121](../../src/SWPdm.Web/src/components/BomTreeView.tsx) 在錯誤時設展開，成功時又反轉。首次載入／重試成功應明確展開，只有手動切換才反轉。 |
| P2-03 檔案錯誤只剩 HTTP 400 | 單檔解析及修改後入庫選 invalid.txt，測試 API 確實傳回 errors.file 的格式說明，畫面卻只有 [Request failed with status code 400](project-audit-2026-12-27/real-400.png)。 | [Upload:110–179](../../src/SWPdm.Web/src/pages/Upload.tsx)、[CheckInModal:165–181](../../src/SWPdm.Web/src/components/CheckInModal.tsx) 缺少欄位錯誤分流。選擇與拖放共用格式／空檔檢查，讀取 errors.file 並提示可用格式及重選。 |
| P2-04 必填條件不清楚 | 修改後入庫的人員空白仍可按確認；不填變更原因送出，實際回 409 CHANGE_REASON_REQUIRED。工作 ZIP 已選但未填原因時[預檢停用且無說明](project-audit-2026-12-27/work-reason.png)。 | [CheckInModal:214–237、434](../../src/SWPdm.Web/src/components/CheckInModal.tsx) 與 [WorkflowModal:208–215](../../src/SWPdm.Web/src/components/WorkflowModal.tsx) 應在送出前標明缺哪一欄。一般更新也需要原因，不只改品號。 |
| P2-05 Pack & Go 查詢失敗卻提示可下載 | 將 WORK-C 的 check-updates 模擬為 503，原本有 1 份關聯圖，卻同時顯示[錯誤、0 份、尚無選項且可下載](project-audit-2026-12-27/pack-fail.png)，包含工程圖被取消勾選。 | [Documents:555–576、1219–1291](../../src/SWPdm.Web/src/pages/Documents.tsx) 區分「查詢失敗」與「查無資料」，保留選擇、提供重新載入，確認前別暗示套件完整。 |
| P3-01 全部沿用仍顯示將啟動 SolidWorks | 原套件不修改直接預檢：0 份新版，按鈕仍稱重建且要求關閉 SolidWorks。 | [WorkflowModal:225–235](../../src/SWPdm.Web/src/components/WorkflowModal.tsx) 和 [WorkflowIngestService:22–24](../../src/SWPdm.Api/Services/WorkflowIngestService.cs) 不一致。零更新應明示沿用、不重建、需檢查保留鎖。 |

### 操作覆蓋及證據界線

下表按來源分組列出按鈕宣告。一般與錯誤重試以 Edge 實際操作；人工指定的 API 回應只用來觸發罕見介面分支。瀏覽器未出現未處理的頁面例外；刻意送入的 400、409、503 仍逐一核對可見反應。按鈕可按不等於訊息或處理結果正確。

| 來源（Web/src） | 按鈕位置數 | 實測及限制 |
| --- | ---: | --- |
| pages/Dashboard.tsx | 1 | 狀態服務失敗 → 重新檢查 → 恢復連線。導覽、概覽、匯入完成及空清單連結可到達目標頁。 |
| pages/Upload.tsx | 5 | 單檔／多檔切換、先解析、直接入庫、繼續匯入。格式失敗與成功回應分開驗證；成功與根件排序採模擬回應。 |
| components/BatchUploadPanel.tsx | 5 | 資料夾／多檔選擇器均開啟，混合檔案顯示忽略數；人員空白禁用；清除、送出、匯入另一批。批次 400 與部分失敗使用模擬。 |
| pages/Documents.tsx | 29 | 搜尋送出與 Enter、三種篩選、清除兩種狀態、重試、翻頁、桌機／手機明細、更新與關聯重試、出入庫及復原入口、結構／版本、單檔與 ZIP、重試下載、選版與重設。來源／衍生品號透過模擬關聯觸發；實際下載合成檔。 |
| components/BomTreeView.tsx | 4 | 展開、子件下載、根結構及子件重試；子件重試見 P2-02。 |
| components/CheckOutModal.tsx | 4 | 關聯檢查與送出失敗各重試一次；人員空白禁用，取消與正常確認均實測。 |
| components/CheckInModal.tsx | 8 | 一般送出、取消、沿用後兩種離開方式、影響失敗重載、重新選檔、另存新料號、完成返回。沿用與分流成功以模擬回應驗證；種子 58 的目前版本已不是舊說明中的原檔，實際提交建立新版，不能算沿用成功。 |
| components/CancelCheckoutModal.tsx | 5 | 載入批次、重新檢查、保留、確認、返回。一般批次實際解除 2 份保留 3 份；另驗單份解鎖。無新根鎖見 P1-01。 |
| components/WorkflowModal.tsx | 11 | 建立／重設選版、僅下載、選件出庫、重下載、損壞 ZIP 阻擋、完整 ZIP 預檢與全沿用確認、重檢鎖、復原預覽／確認、關閉。選版重設以模擬版本觸發；升版寫入另由後端測試覆蓋。 |
| components/ui.tsx | 2 | 共用 Button 事件轉送及視窗／抽屜關閉。共用 button 原生實作不再重複計為業務操作。 |

**現階段處理方式：** 遇到子件批次錯誤先保留本機修改，回到實際鎖定的子件查出庫人與版本；確定要放棄修改才預覽單份解除。看到搜尋失敗，先重新載入再選檔。Pack & Go 預覽失敗先關閉重開，確認工程圖清單後再下載。

使用思考習慣：#可驗證性、#溝通設計、#證據基礎
