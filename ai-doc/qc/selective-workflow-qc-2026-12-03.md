# DEV-017 選擇性修改與父組件連動：隔離 QC

日期：2026-12-03；原生續驗：2026-12-04，Asia/Taipei。分支 `codex/selective-workflow-20261203`，基準 main `0a49402`。
契約：[ADR-006](../decisions/ADR-006-selective-edit-workflow.md)。本報告不是發布、migration 或目前資料寫入核准。

## 結論

**四階段程式與合成整合已完成；12-04 已修正原生快取判斷，真三層連動、實際幾何修改及成品搬移、完整關閉重開通過。SQLite／PG全套各176通過；複雜原生案例與第二台實機仍未充分驗證，未正式套用。**
最新依據見「2026-12-04 原生快取根因與核心複驗通過」；下方較早失敗章節保留歷史，不代表最新結果。

| 階段 | 實際交付 | 判定 |
|---|---|---|
| 1 | 跨版本現行／歷史影響、未確認候選、完整套件選版與新增依賴選項、同一 ZIP 預覽／下載 | 合成 HTTP／DB 及受控原生三層通過；模具範例未確認參照仍正確阻擋 |
| 2 | 伺服器基準、ZIP 預檢、明確選擇修改集、只鎖所選文件、既有批次復原 | SQLite／PG 與實際工程圖畫面通過 |
| 3 | 選定 WIP 父件由下往上新 CAD／BOM、原子提交、重送防重、失敗保留歷史 | 合成與真三層 A2／B2／C2、回下載及新 SW 工作階段重開通過；不外推複雜 CAD |
| 4 | Vault 新入口、用途／數量摘要、未出庫修改阻擋、預檢／結果、恢復工作、四尺寸 | 所列瀏覽器主要操作通過；不冒充原生或第二台實機驗收 |

沒有連線目前 `5432/swpdm`、沒有執行 migration、沒有變更目前服務 `5000/5174`，沒有操作既有業務資料、歷史 BOM 或 Vault 原檔。
只對私有測試 SQLite／新 `127.0.0.1:55433` GUID 資料庫及私有 Vault 製造測試資料。

## 自動化與建置

證據目錄：[原始結果](selective-workflow-2026-12-03/)。合成 CAD adapter／工程 validator 僅存在測試組件，不作原生成功證據。

| 檢查 | 結果／證據 |
|---|---|
| SQLite 全套 | 155/155；`dev017-sqlite-sdk-final.trx`，含原 134 項及新增 21 項 |
| PostgreSQL 全套 | 155/155；`dev017-pg-final.trx`，全新 contract 叢集，逐例 EnsureCreated／移除自己的 GUID 庫 |
| SDK／復原補強後 PG 工作流程 | 21/21；`dev017-pg-sdk-workflow.trx` |
| 入庫後可再完整下載 | SQLite／PG 工作流程各 21/21；`dev017-sqlite-roundtrip.trx`、`dev017-pg-roundtrip.trx` |
| 前端既有邏輯 | `node --test tests/*.test.mjs`，36/36 |
| 前端最終成品 | TypeScript strict＋Vite 通過；`dist/dev017-20261203-final`，明示 API 為 5010 |
| API／UI fixture／原生 verifier 建置 | Release 通過，產品 0 警告／0 錯誤 |
| 無完整 SW SDK 成品 | `-c NoFullEngineering -p:SolidWorksFullInteropDll=C:/SWPDM-NOT-INSTALLED-FULL-INTEROP.dll` 建置通過，不能用此成品宣稱工程重建成功 |

末次私有參照開啟前防護與輸出大小補強後，再次執行 SQLite 全套 **155/155**，以及 PG 工程圖單獨修改／三層連動正向案例 **2/2**。
原始結果為 `dev017-sqlite-handoff.trx`、`dev017-pg-handoff-positive.trx`；PG 全套 155 項為補強前結果，不冒稱末次又全量重跑。
末次 Release API SHA256 為 `AAB5AC6BE1DAC6FAEDA9B3A3B73E8258C6CDFB0BEEC3978C35C37198CCC83F25`。
測試專案有一筆原有 xUnit2031 提示，位於未修改的 `CheckoutBatchTests.cs`；未宣稱前端 lint 工具鏈已補齊。

### 失敗、修正與複驗

1. 首次 SQLite：148/150；合成 adapter Inspect 解析可搬移路徑，但 Rewrite 未用同一有效路徑。
   修正測試替身，不放寬正式參照檢查。後續發現 SQLite 無法翻譯 ExecuteUpdate 內的 `DateTimeOffset.UtcNow`，改以預先擷取的參數值。
   `dev017-sqlite.trx`、`dev017-focused.trx` 保留失敗；`dev017-focused-fixed.trx` 16/16。
2. 首次 PG：148/150；受控樣本直接指定版本 ID，PG sequence 仍從 2 配號，發生 PK 衝突。
   只在 ContractHost 保證為私有 GUID 庫的 fixture 中對齊序列，不改正式配號器或業務資料。
   `dev017-pg.trx` 保留失敗；`dev017-pg-focused-fixed.trx` 16/16，之後全套 155/155。
3. 首次瀏覽器上傳：全域 JSON Content-Type 讓 FormData 不被視為 ZIP，顯示「請上傳64MiB以內…」。
   新工作套件上傳明示 multipart，重跑未出庫修改阻擋及工程圖正向入庫均通過；未將第一次畫面標通過。
4. 初次開發瀏覽器未明示 VITE API，載入時出現連線錯誤；未進行出入庫寫入。
   停止開發程序後改指向私有 5010，重新載入核對 65 筆合成文件；最終建置亦固定指向 5010。
5. 舊瀏覽器 tab 的 CDP focus 逾時，依文件在同一 iab 建立新測試 tab；最終成品／主要流程重新驗證，不繞過任何工具拒絕。

## 瀏覽器實際流程

URL `http://127.0.0.1:5175/documents`；API `http://127.0.0.1:5010`，`/health.syntheticWorkflow=true`。
最終 UI 使用 Vite preview 成品，不是目前 5174。真實 iab 瀏覽器 DOM、畫面截圖與互動見本次聊天的工具證據；以下保存可續接的讀值。

初始為 65 文件：既有 60 筆＋WORK-C／B／A／REF／D 五筆受控樣本，摘要為缺失1／已出庫5／新版參照2；不是意外全零。

### 工程圖單獨修改

- WORK-D 的完整預覽為 5 檔：工程圖＋父組件／子組件／零件／未修改共用件。
- 預設出庫1、僅供參照4、自動父件0；操作人空白時不能出庫。
- 出庫後 HTTP 查詢：只有文件65（工程圖）為 User，61～64 均未鎖。
- 上傳誤改 WORK-REF 的 ZIP：列出「未出庫卻已修改」、恢復／重建範圍下一步；確認入庫按鈕 disabled。
- 換回只改 WORK-D 的 ZIP：預計1新版，確認後文件65 Ver.2；其他四份 Ver.1，沒有假稱 3D 也更新。
- 正常結果畫面 visible alerts 空、頁面無水平 overflow；首次上傳錯誤保留於上節。

### 三層連動與恢復

另一次新建記憶體 fixture，選 C、B 為自動父件，A 為出庫修改，REF 僅參照；顯示出庫3／參照1／父件2。
重新整理再開工作套件，成功恢復**同一批次** `92fdd1b8-c8ea-4222-b1c3-0dfe1a8307d1` 及原用途，不重新取得鎖。
上傳只修改 A 的完整 ZIP，預檢3新版／REF沿用；確認後畫面：

| 文件 | 目前版本／結果 | 檢查 |
|---|---|---|
| C（61） | Ver.2／VersionId69 | BOM 指向 B68 與原 REF65 |
| B（62） | Ver.2／VersionId68 | BOM 指向 A67 |
| A（63） | Ver.2／VersionId67 | 只有使用者提交的零件內容變更 |
| REF（64） | Ver.1／VersionId65 | 未出庫、未升版 |
| D（65） | Ver.1／VersionId66 | 未選工程圖不自動更新 |

HTTP 確認69→68→67；舊62→63及原REF65仍在。全部測試鎖解除只限成功建立新版的所選文件。
這是合成測試，不表示真 CAD 配合或工程圖已接受新版。

### 最終 RWD／visible-error sweep

| Viewport | 頁面水平溢出 | 工作 modal 左／右 | modal 內溢出 | 非預期 alert／inline-error |
|---|---|---|---|---|
| 1440×900 | 無 | 464／976 | 無 | 0 |
| 1024×768 | 無 | 256／768 | 無 | 0 |
| 768×1024 | 無 | 128／640 | 無 | 0 |
| 390×844 | 無 | 12／378 | 無 | 0 |

已實測用途選擇、基準恢復、檔案選擇、預檢停用／恢復、確認及結果；每尺寸有聊天截圖與 DOM 幾何讀值。
暫時 viewport override 已還原。正常畫面沒有可見 HTTP／Not Found／Internal Server Error；預期阻擋有清楚下一步。
首屏只保留短用途句及範圍摘要；來源／依賴降層，關閉不等於取消鎖，傳統整套出庫有不同名稱。

## 原生驗證與阻塞（較早紀錄）

1. 使用 SolidWorks 安裝附帶模具 CAD 的**新副本**，8個節點進入原生套件預檢。
   兩次均回 `PACKAGE_REFERENCE_MISSING`，診斷指出 `sw3dps-hasco metric cavity plate a.sldprt` 尚無可確認的版本路徑證據。
   未改成同檔名猜配、未回填正式 BOM、未寫入父件新版。
   原始結果：`native-mold-first.json`、`native-mold-diagnostic.json`。
2. 另以獨立 STA／完整 SW SDK 建立新的三層樣本；程序啟動後無回應，沒有可操作視窗，B組件檔尚未建立。
   已讀取 OS／CIM 啟動時間及 CUA window inventory；沒有授權畫面證據，不能斷言是授權、首次啟動或工具政策造成。
   停止本次 verifier 及只屬本次的 hidden SLDWORKS PID7328（18:31:15 啟動、MainWindowHandle=0），沒有停止其他工作階段。
   `native-startup-observation.json` 保存觀察，不冒稱成功。
3. 工程 validator 已補：只有私有GUID檔案可開啟；所有原生參照先重開驗明在私有工作套件內；完整SDK缺失直接拒絕；
   既有 SW 工作階段不操作；全組態／全圖紙重建、What's Wrong／特徵與儲存錯誤均阻擋。
   單次等待3分鐘，原生尚未結束時不啟動下一份驗證、不刪除其正在使用的暫存；背景結束才清理。
   逾時控制已編譯，尚未以成功的真 CAD 三層案例驗收。

**上述啟動恢復條件已於2026-12-04滿足；現階段不是等待使用者再啟閉SW，而是原生參照重寫／儲存後一致性尚未修復。**
不得代點授權／安全提示、不得改 registry 或放寬 native gate。未完成前 DEV-017 不標完成。
第二台實體工作站、複雜多組態／虛擬抑制真案例仍未驗；不因合成回歸通過而消失。

## 2026-12-04 原生續驗（較早失敗，後節已複驗更新）

### 已確認與本次修正

- 使用者已手動啟動再關閉SW；實際視窗為 SolidWorks Professional 2025 SP5.0 空白主畫面，未見授權／首次啟動提示。
  自動 COM 亦已成功啟動；本次沒有工具政策拒絕，不能再把剩餘失敗歸因於帳號或核准設定。
- 第一份11MB範例載入超過原測試器90秒限制；只停止本次 PID9488（08:35:51、無視窗），未操作使用者工作階段。
  驗證器新增具名步驟／3分鐘樣本建立上限／等待 StartupProcessCompleted，不變更產品3分鐘工程上限。
- 較小的 flange 範例仍參照 `pipingassembly.sldasm`；未放行缺依賴，而改用已安裝範本建立全新10mm單實體零件與B、C兩層組件。
  真正的草圖／擠出／實體數核對、組件插入、完整重建與儲存已完成。CAD副本只留TEMP，不放入Git。
- 修正測試種子大寫副檔名違反既有CHECK的問題，只正規化測試資料，不改schema。
- 工程驗證新增可定位的階段提示與伺服器診斷；當前組態已正確時不重複切換，其他切換須核對成功及實際名稱。
  背景工作階段不再逐檔關閉最後一份文件；整批後只結束本次自有SW。
- `NeedsRegen=32` 僅允許進入完整重建；逐組態及儲存後 `NeedsRebuild2=0`、What's Wrong／特徵／儲存檢查全部通過才可往下。
  缺檔error2、唯讀、缺設計表、未知警告等仍阻擋。契約補充及官方API依據見ADR-006，不是忽略重建警告或跳過工程gate。
- 工程前新增完整SDK對全部工作副本（包含僅參照文件）的已存依賴核對，來源映射來自DM已驗證別名／明確版本，無同名猜配。
  **此已存依賴表與DM有效路徑檢查仍不足以證明實際載入／儲存後路徑一致**，故後置核對維持必須通過。

### 仍未通過的原生端到端

末次結果：[native-handoff-20261204.json](selective-workflow-2026-12-03/native-handoff-20261204.json)。
`passed=false`、`code=WORKFLOW_NATIVE_MISMATCH`、`isolatedFailureRestored=true`。

| 核對點 | 實測 |
|---|---|
| 新三層CAD與原生套件預覽 | 3檔可建立並預覽 |
| 預期B的子件參照 | 本次私有工作目錄的 `v3__DEV017-A.sldprt` |
| 完整SW儲存後DM讀回 | 回指較早測試副本目錄的 `DEV017-A.sldprt` |
| 組態／用途／抑制 | 都是 Default／AssemblyComponent／False；末次差異為目標路徑 |
| 修改集提交 | 被拒絕，沒有A2／B2／C2成功結果 |
| 失敗保護 | 隔離版本數、舊BOM指紋、原儲存檔SHA及檔案數全部保留；不是只推測交易會回滾 |

嘗試過完整SDK依賴別名重寫，仍回復舊路徑；另嘗試同時覆寫元件快取後，B開檔出現 `errors=2; warnings=32`。
這些嘗試沒有通過，**已撤回強制元件快取重寫及完整SDK別名改寫**；未把實驗性補救留成已修復功能。
最後保留原參照寫入規則、完整SDK唯讀前置核對、嚴格儲存後核對及有界內部差異證據。
缺檔2不被32的重建流程掩蓋；所有被阻擋的嘗試均非正式入庫。
各次原始結果保留於 `native-retry-20261204-*.json`；第一次90秒失敗的泛用例外不能反推是授權問題。

### 續接驗收邊界

下一步屬DEV-017既有RD範圍：修正文件級與元件級原生參照／替換快取的持久化，而不是新增資料修復或要求使用者重開SW。
需同時核對實際載入元件／模型的限定路徑、版本與組態，且將成品套件搬到新目錄、關閉重開後仍不得回指原副本／Vault來源。
在此之前不能以DM或完整SDK的已存依賴表單獨宣稱完成，也不能正式套用。
不新增migration、不修正式BOM、不改Vault原檔；未測的原生工程圖、多組態／虛擬抑制及第二台工作站仍保留待驗。

### 回歸與保護

- 新增12項純組態／開檔旗標案例；全套由155增為167，工作流程仍21項。
  末次SQLite全套 **167/167**（`dev017-sqlite-handoff-20261204.trx`）；私有PG工作流程21＋組態／旗標12共 **33/33**（`dev017-pg-handoff-20261204.trx`）。
  本次不是PG全套167重跑，PG全套155的證據仍為12-03結果。前面的160／26及167／33中間結果亦保留。
- 末次API／原生verifier／UI fixture Release及無完整SDK的NoFullEngineering皆建置成功，產品0警告／0錯誤。
  API SHA256：`6DB36B1341B957E2078B985E8A185B7F21CFDF5063ABA5DC1FF5EAD47F0DBC2F`；Sample仍為12-03的`B266310C9143466239B5531D42537A8C46B1EF7B5689FA64037DB2E2041753BD`。
- 12-03前端36項與四viewport證據重用；本次沒有更改前端或宣稱重新完整操作畫面。UI fixture介面適配後建置成功。
- 原工作區240個Git可見檔案SHA、HEAD、index與54個status項再次核對皆未變；承載目前服務的main工作樹仍乾淨、HEAD為0a49402。
- 本次私有PG首次啟動未明示連接埠，TCP bind被拒；改為明示127.0.0.1:55433後成功。未連線5432/swpdm、未停止現行PG。
- 未stage／commit／push／merge／正式套用，只有 `codex/selective-workflow-20261203` 的任務相關未提交變更。
- 收尾已停止私有PG55433，無殘留SLDWORKS；5010／5175未啟動，既有5000／5174／5432持續保留。

## 2026-12-04 原生快取根因與核心複驗通過

### 根因及修正

- 對照兩次不同名稱替換與同名搬移後替換：前者能重建並持久化，後者出現同一 old 路徑同時指向原值及新值。
  原 `Changes()` 的字典最後一筆覆蓋，使 DM「有效路徑」看似正確，但完整 SW 的元件及 loaded model 實際仍載入舊檔。
  這是原生快取證據互相矛盾，不是只讀取到無害舊字串。重現與對照見 `native-relocation-reproduction-20261204.json`、`native-two-renames-probe-20261204.json`。
- 前一失敗樣本的**測試器種子搬移**已先產生上述矛盾，因此不能用它代表健康來源必定重寫失敗。
  種子改以 `source__` 不同名稱複製，保留舊失敗與故障樣本；沒有對正式 CAD／BOM 做修復，也沒有放寬配對條件。
- 新 `NativeReferenceCache.ValidateChanges` 拒絕衝突（含 identity／redirect），同值重複仍允許。
  套件／入庫回409 `PACKAGE_NATIVE_CACHE_CONFLICT`／`WORKFLOW_NATIVE_CACHE_CONFLICT`；中文訊息要求保留本機檔案、人工確認正確參照，禁止直接改 Vault 原檔。
  HTTP 測試亦確認安全訊息不含私有 `C:\` 路徑，拒絕後版本、BOM／鎖狀態不變。
- 完整工程 gate 新增實際載入文件／元件／model 路徑白名單，開檔與每次組態／圖紙切換後再檢查。
  前置依賴查詢使用 SW 實際搜尋，讓原 ZIP 搬移後可載入新目錄副本；任何搜尋或實載目標越界仍拒絕。
  工程後精確 DM 重開核對及原子交易仍保留，沒有以「找得到同名檔」取代版本證據。
- 曾嘗試攤平別名及只依存檔路徑，但未解決矛盾快取，屬測試診斷，不是產品自動修復。
  `native-flatten-experiment-20261204.json` 保留失敗；產品沒有寫入猜測的快取或繞過工程檢查。

### 真原生通過項目

| 案例 | 結果與證據 |
|---|---|
| 健康三層＋零件屬性實際變更 | 真 DM／完整 SW 建立 A2、B2、C2，各一次；新版 BOM 正確連結、目前指標／解鎖、重送不重複升版、回下載完整；`native-cache-core-pass-20261204.json` |
| 實際幾何變更＋新工作階段量測 | 控制樣本擠出深度10→20mm，體積1×10⁻⁶→2×10⁻⁶m³；A2／B2／C2、重試／歷史保護通過；重新下載後以新SW工作階段重開零件，體積仍2×10⁻⁶m³；`native-geometry-core-pass-20261204.json` |
| 成品 ZIP 搬移＋完整關閉重開 | 不重新改寫 ZIP，解壓至新 GUID 目錄，先開根 C，重建／儲存；退出 SW 後用新工作階段重開同一套件，實際載入路徑及持久參照均正確；`native-shipped-reopen-pass-20261204.json` |
| 幾何修改成品再次搬移重開 | 幾何正向案例產出的ZIP另解壓至全新目錄，同樣根C先開、完整重建及新SW工作階段再次開啟，實載路徑／持久參照及原套件SHA通過；`native-geometry-shipped-reopen-pass-20261204.json` |
| 真原生矛盾快取負向 | 在已重現的故障副本上拒絕衝突、未啟動完整 SW、原始測試檔及複本 SHA 不變；`native-cache-negative-pass-20261204.json` |

成功樣本均核對舊版本／歷史 BOM 指紋、私有 Vault 原始檔與供應 CAD SHA 不變；只在測試記憶體 SQLite 建立新版。
搬移案例是同一電腦的新目錄與新 SW 工作階段，不冒稱第二台實機。

幾何補測先修正測試器：SDK實際回傳13筆質量性質（status0），型別辨識須包含 `Extrusion` 而不只 `Boss`；兩者都必須取得 `IExtrudeFeatureData2`，不以名稱猜出幾何結果。
質量性質 COM 物件明確釋放，已儲存的唯一測試文件於結束時關閉，等候自有SW退出上限45秒，不操作既有工作階段。
原先15秒退出等待曾不足，該次未進入入庫；沒有停止其他使用者程序或放寬產品3分鐘工程gate。
質量讀值／特徵／退出的首次失敗分別保留為 `native-geometry-measurement-first-20261204.json`、`native-geometry-feature-first-20261204.json`、`native-geometry-shutdown-first-20261204.json`。
測試器native未退出時保留私有workspace，不刪除正在使用的副本；成功時才允許清理主驗證工作區，出貨套件副本保留TEMP供續查。
測試器API依據：[特徵型別](https://help.solidworks.com/2022/English/api/sldworksapi/SolidWorks.Interop.sldworks~SolidWorks.Interop.sldworks.IFeature~GetTypeName2.html)、
[擠出修改流程](https://help.solidworks.com/2016/English/api/sldworksapi/Access_Selections_Example_VB.htm)、
[體積回傳欄位及公制單位](https://help.solidworks.com/2024/english/api/sldworksapi/solidworks.interop.sldworks~solidworks.interop.sldworks.imodeldocextension~getmassproperties2.html)。

### 本次回歸及未涵蓋範圍

- SQLite 全套 **176/176**：新增快取檢查7項、套件及工作流程衝突拒絕2項；原21項工作流程增為22項。
  `dev017-sqlite-acceptance-20261204.trx`。
- PostgreSQL focused **42/42**：工作流程22＋組態／旗標12＋快取7＋套件衝突1。
  `dev017-pg-acceptance-20261204.trx`。隨後同一產品成品再跑**PG全套176/176，0失敗／略過**，耗時9分27秒，
  原始結果 `dev017-pg-full-acceptance-20261204.trx`；不是把focused結果當全套。前述12-03全套155保留為歷史。
- 前端純邏輯於12-04再次執行 **36/36**；四 viewport 實際畫面重用12-03證據，本次沒有前端變更或新的完整 UI sweep。
  新快取錯誤的中文 HTTP 契約已測，尚未另外擷取此特定錯誤的瀏覽器畫面。
- 產品 Release API SHA256：`B995891E0F1682D8102BFAF072D9BA3F4039373FFF0A47C9D0E1B642EAFBE6D9`；
  Sample：`EA6600CA7CAE74136CD79E1A149DD1385516594D31A1D603A342EA2E6E9320B2`。
  API／原生 verifier／UI fixture Release及NoFullEngineering建置通過；測試既有 xUnit2031 提示未新增。
- 本輪核心成功不外推為：工程圖單獨原生修改、複雜多組態／虛擬抑制、配合與外部設計依賴、第二台實體工作站均通過。
  模具範例的未確認參照仍未修復；既有壞快取只拒絕，不自動處理正式資料。
- DEV-017 狀態為**核心實作／原生三層通過，擴充原生驗證待補，未發布**，不得把舊失敗隱藏或將整體誤標100%。
- SQLite、PG與原生驗證器實際載入的API DLL SHA相同（上列B995…），不是跨成品拼接結果。
  收尾私有PG測試庫剩0，已停止本次55433叢集；無殘留SLDWORKS，5010／5175未啟動。
  現有5000 PID21392／5174 PID20752／5432 PID5704保留；原工作區240檔SHA、HEAD、暫存區內容與54個status項再次核對未變。
  服務main工作樹仍乾淨、HEAD為0a49402；沒有stage／commit／push／merge／正式套用。
  `.gitignore` 只放行本輪QC目錄的已去密JSON證據，其他JSON／設定／CAD／ZIP規則不放寬；避免後續提交漏掉原生失敗及通過證據。

## 保護與 Git 邊界

- 原工作區 `C:/Users/user/Documents/GitHub/SW-PDM`：240個 Git 可見檔案 SHA 全未變，HEAD／index／54個 status 項均未變。
- main 工作樹乾淨，仍為 `0a49402d101d5d306b9b3099105c11b7712c656a`；不重建／清理承載目前服務的工作樹。
- 本分支只含本次程式、測試及文件；資料模型／migration 無 diff，未搬入原 dirty 後端。
- 本輪未 stage／commit／push／merge／發布；工作樹為本任務 dirty 狀態，需原生關卡後再交付發布判定。
- 原生副本與測試 ZIP 不提交；DM key 僅明示傳入子程序環境，不輸出、不寫進證據或 Git。
- 收尾已停止本次隔離 API 5010、前端 5175 及私有 PG 55433；目前服務 5000／5174 與 PG 5432 保留運行。

使用思考習慣：#可驗證性、#證據品質、#限制條件
