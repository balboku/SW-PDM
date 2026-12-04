# DEV-017 個人本機測試環境部署（2026-12-04）

部署目標為目前本機 API 5000、前端 5174。來源為 `codex/selective-workflow-20261203` 相對 main `0a49402` 的已驗證 DEV-017 成品；**不是 main 發布**，未 commit／push／merge。未從原本 dirty 工作區建置或混入該區未完成後端。

- 部署前實際執行者為原工作區 Debug API（PID 21392，DLL SHA256 `B13793E3C844488DFD8DFC4E9F1155D504F2D6D47E91CFE4495B86BE77F14655`）及 Vite dev（20752），不是 10 月歷史報告所記錄的成品。保留該二者供回復。
- 新 API 使用[隔離 QC](../qc/selective-workflow-qc-2026-12-03.md)已測的 Release DLL（SHA256 `B995891E0F1682D8102BFAF072D9BA3F4039373FFF0A47C9D0E1B642EAFBE6D9`）；Sample 為 `EA6600CA7CAE74136CD79E1A149DD1385516594D31A1D603A342EA2E6E9320B2`。前端 TypeScript／Vite 從同一 DEV-017 工作樹重新建置，使用目前主機的 5000，不含隔離 API 5010；JS `index-BZVRLg9B.js`、CSS `index-CZ0ICJjr.css`。
- 本機固定發布目錄：`%LOCALAPPDATA%\SWPdm\releases\DEV-017-20261204`；139 項檔案雜湊清單 `manifest.json`，清單 SHA256 `B81773BBAFC7A2A56AC158B69473B8AA658EE93C20558860EDE72E295CC66B5F`。API 沿用既有設定、既有實體 Vault 絕對路徑；未複製金鑰至發布包。
- 預檢：5001 僅 loopback、連到 swpdm 時強制預設交易唯讀，5175 提供新靜態成品。API 健康、資料庫可連、Vault 分頁查詢 0 筆、未知 ticket 回 409 `WORKFLOW_EXPIRED`、既有 LAN Origin 的 CORS、首頁入口與 HTTP 回傳 CSS/JS 的 SHA 均通過。核對目前 schema 已包含 DEV-013 的兩張批次表與遷移紀錄；無需 migration。
- 切換後再次通過上述核心 smoke（health、設定、Vault 分頁、工作流程錯誤契約、圖檔中心路由與資源 SHA）。新 API PID 2272、Web PID 21664；PG 5432 PID 5704 未重啟，5001／5175 已停止。沒有對目前資料執行出入庫或新增測試圖面。使用本機 loopback 的 HTTP 證據，不當成第二台工作站或完整畫面驗收。
- `proof/before.json`、`precutover.json`、`after.json` 三次 SHA256 **均為** `2BF12E9D6D89EF5478F378164D0BE59C490F554A113261F0EBCB94834DDEE230`。含九張業務表／歷史 BOM、遷移紀錄、schema／索引約束／序號、Vault 檔案及兩份設定；清單 0 筆、Vault 0 檔。未執行 migration、資料修復、實體圖檔寫入或 DB 回復。
- 之後使用該發布目錄的 `Start-DEV017.cmd`，不使用舊工作區 `start-system.cmd`（仍啟動 Debug／dev）；未修改舊啟動器或設定開機自啟。回復入口為同目錄 `Manage-Release.ps1 -Mode Rollback`，只切換已辨識的應用程式，不回退資料。不曾執行 rollback。切換後額外的重複啟動入口與 LAN URL 組合檢查被工具政策拒絕，未重試，不列為已驗。
- 工程圖單獨原生入庫、複雜多組態／虛擬抑制及第二台實機仍待驗。本機套用不改變這些驗收狀態。

## 部署後續：退役舊啟動器與 migration

上述「未執行 migration、保留舊啟動器、未提交」是部署當下的狀態。後續依使用者指示：

- 移除 Windows 舊的 `start-system.cmd` 與 `start.ps1`。新版 `Start-DEV017.cmd` 和 `Manage-Release.ps1 -Mode Rollback` 不依賴這兩個舊入口；不移除回復成品或更動其他歷史分支。
- 已核對 5000 的程序路徑與兩個已驗證 DLL 的雜湊、5432/swpdm 的目標、9 筆 EF 遷移紀錄與 DEV-017 分支一致。透過目前部署版本執行一次 migration：`applied=false`，待辦 0 → 0，無新 migration／DDL。未執行其他分支的 migration。
- 執行前後的唯讀快照相同，SHA256 皆為 `2BF12E9D6D89EF5478F378164D0BE59C490F554A113261F0EBCB94834DDEE230`。本機證據在發布目錄的 `proof/migration-1600936b9d844c47a4b72fd65a5c9375/`。

## 部署後續：修正繁中環境啟動器誤報

2026-12-04 在本機發布目錄以未修改的 `Start-DEV017.cmd` 實測。繁體中文 Windows 的預設字碼頁 950、Windows PowerShell 5.1 下，服務已啟動，但 `curl.exe` 的 UTF-8 中文回應經原生輸出管線解碼後損毀，導致 `ConvertFrom-Json` 失敗、啟動器回傳 1。

[修正補丁](../../scripts/patches/dev017-launcher-cp950.patch)只修改 `Manage-Release.ps1`：直接解碼 HTTP 回應串流為 UTF-8，仍要求 HTTP 409 及 `WORKFLOW_EXPIRED`；Start 模式以具名互斥鎖保護連接埠檢查、啟動與健康檢查。在前一次啟動放鎖後，後續呼叫重新確認並沿用相同服務，不另啟一套。入口 CMD、靜態成品與發布清單均未改。

| 本機實測（字碼頁 950） | 結果 |
| --- | --- |
| 修正後、服務已運行時執行新版入口 | 顯示 `PASS`、回傳 0 |
| 停止已確認的 API 和前端後，並行執行入口兩次 | 兩次皆 `PASS`、回傳 0；只有一組新 API／前端 PID，每個連接埠各產生一組輸出及錯誤日誌 |
| 服務就緒後，並行再執行三次 | 三次皆 `PASS`、回傳 0；PID 和啟動日誌不變 |
| [隔離 HTTP 回應測試](../qc/dev017-launcher-2026-12-04/Test-Smoke.ps1) | 中文 UTF-8 加正確狀態與代碼通過；錯誤 HTTP 狀態、錯誤代碼、無效 JSON 均被拒 |
| 最後健康檢查 | 本機 API 健康、區網位址的前端頁面與 API 查詢皆回 HTTP 200；未把同主機結果當作另一台實體裝置驗收 |
| 現行資料保護 | 前後唯讀快照雜湊一致，涵蓋業務資料、歷史 BOM、遷移紀錄、結構、序列及 Vault 原檔。未執行 migration、未寫入資料庫或 Vault |

### 補丁重現方式

安裝版啟動器未納入版本控制；此補丁只包含本次差異，不含原始機器設定、發布包或現行資料。應只對已知版本的 `Manage-Release.ps1` 套用。以下命令先在**未修正的暫存副本**驗證；`$patch` 為 repo 裡補丁檔的絕對路徑，`$stagedRelease` 為包含該腳本的獨立暫存目錄。

```powershell
Push-Location -LiteralPath $stagedRelease
try {
    git -c core.autocrlf=false apply --check $patch
    if ($LASTEXITCODE -ne 0) { throw 'Launcher does not match the patch preimage.' }
    git -c core.autocrlf=false apply $patch
    if ($LASTEXITCODE -ne 0) { throw 'Launcher patch did not apply.' }
    Get-FileHash -LiteralPath .\Manage-Release.ps1 -Algorithm SHA256
} finally { Pop-Location }
```

- 補丁前 SHA-256：`01020683F19C05BCFC5D5DE61721C5E3EE361ACD833ECBE1C36123CBA5E7EF9C`。
- 補丁後 SHA-256：`AACC5DD3CF8828CD6D4F47C5FE195689A9E4CFD61E413A2C485AE21EA3DF6FFF`，與本機通過驗證的安裝腳本相同。
- 隔離測試：在 Windows PowerShell 5.1 執行 `powershell.exe -NoProfile -File .\ai-doc\qc\dev017-launcher-2026-12-04\Test-Smoke.ps1 -Launcher <patched-script-path>`。只擷取補丁後腳本的 HTTP 檢查函式，不執行啟動腳本本身；測試使用臨時 loopback 埠，不連資料庫或 Vault。
