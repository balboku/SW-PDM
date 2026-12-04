# 隔離驗證

## 2026-12-03：DEV-017 選擇性修改與父組件連動

- 契約：`ai-doc/decisions/ADR-006-selective-edit-workflow.md`；結果／限制：`ai-doc/qc/selective-workflow-qc-2026-12-03.md`。
- 12-04同一API成品：SQLite／私有PG全套各176/176，前端邏輯36/36；原生三層幾何修改、成品搬移重開與快取衝突負向通過。複雜CAD／跨實機仍待驗。
- 同一 ContractTests 專案新增21項工作流程案例，只有受控記憶體 SQLite／55433 contract GUID 庫與私有 Vault。
  `dotnet test tests/SWPdm.ContractTests -c Release --filter FullyQualifiedName~Workflow`；2026-12-04增為22項工作流程、12項組態／旗標與7項快取檢查，含套件衝突拒絕，全套176項；前端純邏輯重跑36項。
- UI fixture5010新增 WORK-C／B／A／REF／D；總數65。工作套件的合成 CAD／工程 validator 只存在測試程式，不能當真 CAD 驗收。
  前端先明示 `VITE_PDM_API_URL=http://127.0.0.1:5010`，使用5175；不要在5000／5174服務樹重建／啟動舊腳本。
- `New-WorkflowTestUpload.ps1` 只接受合成 WORK-* JSON 套件，產生全新 TEMP 副本；拒絕修改真 CAD。
- 原生 verifier：明示 `SWPDM_DEV017_DM_KEY`，兩參數為 TEMP 私有 `swpdm_dev017_native_<GUID>` 及其 `cad/` 中的根檔名。
  全新 SQLite、私有 Vault、真正 DM 與 SW SDK。`--generate` 使用空的 `cad/` 與已安裝的明示範本，建立全新單實體零件及兩層組件；也可明示提供一份自足零件副本。
  既有 SW 工作階段不會操作；本機COM自動啟閉及健康三層連動已通過，不必再以手動重開當成恢復條件。不得把合成回歸當成原生成功。
  種子使用不同 `source__` 名稱，避免測試器同名搬移先產生矛盾快取。既有矛盾以409拒絕，不自動修復原檔。
  `--verify-shipped`：把伺服器成品ZIP解壓到新私有 `cad/`，不先重寫參照，根組件先開、重建儲存並完整關閉後用新SW工作階段重開。
  `--geometry`：使用 `--generate` 建立的三層10mm立方體副本，真SDK把擠出深度加倍後執行完整工作流程；再下載、以新SW工作階段讀取零件體積，必須為原值兩倍。
  所有原始樣本／歷史不變；幾何／退出逾時不得當成成功。native仍運行時保留自己的workspace，不刪活躍副本。
  `--verify-cache-block`：只在故障CAD副本核對原生衝突拒絕與前後SHA；診斷模式 `--reference-probe`／`--relocation-probe` 對照不同名稱替換及同名搬移。
  失敗結果包含去除DM key的診斷、原生參照差異；入庫失敗另核對隔離版本／BOM／來源檔案是否保留，證據不包含原生CAD副本。
- 任何 migration／現行5432／正式Vault修復或目前服務套用都不屬於這些命令。

## 2026-10-26：DEV-015 Vault 完整清單與異常／批次 UI

權威契約見 [ADR-005](../ai-doc/decisions/ADR-005-vault-integrity-ui.md)，[QC](../ai-doc/qc/vault-integrity-qc-2026-10-26.md)含首次失敗與修復證據。

- 清除 `SWPDM_CONTRACT_PG` 後執行 `dotnet test tests/SWPdm.ContractTests/SWPdm.ContractTests.csproj -c Release`：134/134。
  PostgreSQL 只可使用下節全新127.0.0.1:55433 contract叢集：134/134；逐例EnsureCreated，絕不呼叫migration。
- `node --test tests/*.test.mjs`：36/36；`npm --prefix src/SWPdm.Web run build -- --outDir dist/dev015-20261026`通過。
  先設定 `VITE_PDM_API_URL=http://127.0.0.1:5010`；勿在服務5000／5174的工作樹重建。
- `dotnet run --project tests/SWPdm.UiFixture/SWPdm.UiFixture.csproj -c Release` 啟動記憶體fixture5010；
  另啟動Web5175，使用同一前端成品或下方開發方式。fixture搜尋已改用真實產品服務，不再以固定50筆替身冒充查詢。
- 真實瀏覽器1440×900、1024×768、768×1024、390×844，含60筆分頁、異常／屬性、單圖／批次復原、競態及錯誤恢復。
  `fail-integrity`、`fail-batches`、`malformed-search`、`legacy-search`、`stale-batch`、`slow-search`僅供fixture注入；完成後回`normal`。
- fixture基準60文件、5個鎖、1份文件有3處未解析參照、2份有新版參照；虛擬件與抑制件各1處。
  active批次11111111-1111-4111-8111-111111111111可解除2份、保留3份；22222222-2222-4222-8222-222222222222已復原，不可解除後續鎖。
- 合成文字／縮圖不是真實CAD。UI的0筆快照異常不等於CAD完整性通過；本輪不重跑原生幾何或跨實機驗收。
  未連目前5432/swpdm、未部署、未執行migration；既有DEV-014原生證據維持原邊界。

下方段落是各階段當時紀錄；DEV-013兩張表已於後續獲准套用，不應將歷史「缺表」當成本輪結論。

## 2026-10-22：DEV-014 完整套件與副本參照重寫

權威契約見 [ADR-004](../ai-doc/decisions/ADR-004-package-copy-integrity.md)，結果與限制見
[DEV-014 QC](../ai-doc/qc/package-integrity-qc-2026-10-22.md)。本輪不部署、不執行 migration、不接目前 5432/swpdm。

- 清除 `SWPDM_CONTRACT_PG` 後，執行 `dotnet test tests/SWPdm.ContractTests/SWPdm.ContractTests.csproj -c Release`，
  使用 SQLite 記憶體庫。PG 僅接受下節的全新 `127.0.0.1:55433` contract 叢集，逐例建立／移除 GUID 庫。
  PackageTests 透過真實 HTTP／EF／套件服務搭配合成 CAD adapter；涵蓋選版後重走依賴、同名、設計／抑制／虛擬／組態、錯誤與併發。
  每例比較文件／版本／BOM／批次及私有 Vault SHA；不是原生 CAD 幾何驗收。
- `tests/SWPdm.NativePackageVerifier` 為獨立原生驗證器，必須有 Document Manager interop、COM 與有效授權。
  明示 `SWPDM_DEV014_DM_KEY`，唯一參數為 TEMP 下私有 `swpdm_dev014_native_<GUID>` 目錄，將受控 CAD 副本放在 `cad/<組別>/`。
  不讀正式 DB 設定；只在新 SQLite 記憶體庫種合成 BOM，建立私有 Vault 與新的 `swpdm_package_<GUID>` CAD 工作副本。
  指令：`dotnet run --project tests/SWPdm.NativePackageVerifier -c Release -- <私有測試目錄>`。
- 原生案例包括組立、含工程圖、工程圖根文件，以及零件同名碰撞；ZIP 解壓後，以另一個原生 COM session 重開所有 CAD，
  核對每個外部參照位於解壓目錄、目標與 manifest 相同，並核對來源／輸出／Vault SHA 及測試 BOM。
  產生去路徑的 `native-package-result.json`；失敗不得視為完成，不得放寬完整性檢查。
- 不使用舊 IntegrationVerifier／PostgresIntegrationTests／正式啟動腳本，不執行其他 migration。
  建置與測試須序列化：測試程序使用中的輸出 DLL 不可再次建置覆蓋。純邏輯前端回歸不等同畫面驗收。
- 完整 SolidWorks 幾何重建、跨實體工作站與 DEV-015 前端整合不在這輪；不要把 DM 重開成功當成已完成這些驗收。

## 2026-10-22：DEV-013 整批出庫安全復原

契約與QA在[DEV-013](../ai-doc/dev_task.md#dev-0132026-10-22-整批出庫安全復原)，
決策見[ADR-003](../ai-doc/decisions/ADR-003-checkout-batch-recovery.md)。
CheckoutBatchTests使用真實HTTP／EF／repository，合成BOM與全新資料庫，不需要SolidWorks或目前資料。

- dotnet test tests/SWPdm.ContractTests/SWPdm.ContractTests.csproj -c Release --logger "trx;LogFileName=sqlite.trx"。
  先清除SWPDM_CONTRACT_PG，使用SQLite記憶體庫；PG須依下節新建127.0.0.1:55433 contract叢集，絕不使用5432或舊clone。
- 新增AddCheckoutBatches migration原始碼，但本輪所有測試只EnsureCreated，不執行任何migration。
  測試含migration操作清單的記憶體檢查；ef has-pending-model-changes與script僅離線核對，不執行SQL。
- 複用原41項HTTP及13項前端純邏輯回歸；UiFixture僅補DI註冊，並未新增批次畫面或冒充UI驗收。
- 不使用IntegrationVerifier／PostgresIntegrationTests或正式啟動腳本，避免執行migration。
- 本分支尚不可正式套用：目前資料庫沒有批次表，schema套用及DEV-015批次畫面驗收需後續明確指令。

## 2026-10-22：DEV-012 入庫核心

契約與結果見 [DEV-012](../ai-doc/dev_task.md)、
[入庫完整性 QC](../ai-doc/qc/ingest-integrity-qc-2026-10-22.md)。
下方既有取消出庫／Reused 測試保留；明確目標的 WIP 改名現在需產生 CreatedVersion，不能當成 Reused。

- 清除 SWPDM_CONTRACT_PG 後執行同一 ContractTests 專案，使用 SQLite 記憶體庫。
- PostgreSQL 使用下節嚴格限定的 55433 contract 臨時叢集，逐例 EnsureCreated 新庫；不執行 migration。
- 原生驗證：tests/SWPdm.NativeIngestionVerifier 使用明示 SWPDM_DEV012_DM_KEY，
  唯一參數為系統 TEMP 下新建 swpdm_dev012_native_<GUID> 目錄，真實 CAD 副本放在 cad/。
  必須同時包含 Part／Assembly／Drawing；有原生 interop、COM 註冊及有效 Document Manager 授權才可執行。
  指令：dotnet run --project tests/SWPdm.NativeIngestionVerifier -- <測試目錄>。
  解析唯讀，參照與旗標由獨立原生 API 比對。內容更新只修改另外建立的私有測試副本；
  入庫資料在 SQLite 記憶體庫，Vault 在該唯一測試目錄內，不讀取正式連線設定。
- 無 interop 防偽成功驗證：dotnet run --project tests/SWPdm.NativeIngestionVerifier -c NoNative
  -p:SolidWorksDocumentManagerDll=C:/SWPDM-TEST-NO-INTEROP.dll -- --verify-no-native。
  此結果是拒絕假解析的測試，不是原生 CAD 驗證通過。
- 不使用舊 IntegrationVerifier／PostgresIntegrationTests：它們包含 migration，不屬本輪。
- 本輪不改前端介面，13 項前端邏輯測試只作既有契約回歸，不宣稱 UI／跨工作站 CAD 驗收。

## 2026-10-22：取消出庫／Reused 契約切片

只包含單文件取消出庫及明確目標 Check-in 的 Reused；不包含其他 pending 後端、migration 或批次復原。

- `dotnet test tests/SWPdm.ContractTests/SWPdm.ContractTests.csproj`：真實 HTTP 路由＋SQLite 記憶體庫，CAD 解析為合成替身，Vault 為本次唯一暫存資料夾。
- `node --test tests/ui-clarity.test.mjs tests/ingest-outcome.test.mjs`：原前端邏輯回歸及根文件 outcome 分流。
- 若需重現 PostgreSQL 驗證，先以本機 PostgreSQL 16 的 `initdb` 建立全新臨時叢集（專用使用者 `contract`，僅監聽 `127.0.0.1:55433`），不能使用原 5432 或歷史 clone。設定 `SWPDM_CONTRACT_PG=Host=127.0.0.1;Port=55433;Database=postgres;Username=contract;Pooling=false` 後跑相同測試。測試器拒絕其他 host／port／user／admin DB；每例建立並移除自己的 `swpdm_contract_<GUID>` 測試庫。這不是正式 migration 驗證。
- 下方 UI fixture 已改用本切片的真實取消／入庫服務；`GET /health` 的 `noopUploadPath` 指向測試器產生的合成 CAD 文字檔，搭配文件58可重現 Reused。
- 新增情境 `fail-cancel-preview`、`stale-cancel`（在確認前模擬鎖定時間改變）；回到 `normal` 可重新檢查。僅適用 fixture5010。
- 日後正式套用必須前後端成套進行：原無本文 POST 會被安全拒絕，本輪沒有相容性降級解鎖。

## 前端清晰度歷史驗證

本提交只包含前端與隔離 UI fixture，不包含尚未提交的解析器、批次取消出庫、套件預檢或資料庫變更。

## 建置與單元測試

在 `src/SWPdm.Web` 執行 `npm ci --ignore-scripts`、`npm run build`；回到根目錄執行 `node --test tests/ui-clarity.test.mjs`。
套件清單與鎖檔沿用本機既有版本，未升級依賴。

## 隔離瀏覽器驗證

1. 根目錄執行 `dotnet run --project tests/SWPdm.UiFixture/SWPdm.UiFixture.csproj -c Feedback`，API 固定監聽 `http://127.0.0.1:5010`。
2. 在另一個 PowerShell 的 `src/SWPdm.Web` 執行 `$env:VITE_PDM_API_URL='http://127.0.0.1:5010'`，再執行 `npm run dev -- --host 127.0.0.1 --port 5175 --strictPort`。
3. 開啟 `http://127.0.0.1:5175/documents`，驗證 1440×900、1024×768、768×1024、390×844 的清單與抽屜、空庫、搜尋無結果及錯誤重試。
4. 可用 `Invoke-RestMethod -Method Post http://127.0.0.1:5010/fixture/scenario/empty` 切換情境；切回 `normal` 後重新整理。其他情境：`fail-config`、`fail-search`、`fail-detail`（文件57）、`fail-relations`、`fail-checkout`、`fail-bom`、`conflict`。

fixture 使用唯一 SQLite 記憶體庫與暫存 Vault，不載入正式連線字串。種入60份合成文件，58～60已出庫、60有一個缺失參照；原版 API 最多回傳50筆，畫面須顯示非全部資料的提示，不得把50當成總數。關閉程序即捨棄資料。
原版查詢使用 PostgreSQL ILike 與時間排序；fixture 僅為 SQLite 增加搜尋契約轉接及時間值映射。這不驗證 PostgreSQL SQL 查詢，且不修改產品後端。
文件56下載回傳39-byte合成文字 `UI-QC.txt`，不是CAD；文件58有合成上傳文字檔，其餘無實體圖檔。取消出庫使用本切片受保護的單文件端點，測試不得呼叫正式環境。

完整結果與歷史／本次提交的證據邊界見 [前端QC](../ai-doc/qc/frontend-clarity-qc-2026-10-21.md)。
