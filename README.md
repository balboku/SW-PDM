# SW-PDM｜SolidWorks 圖檔管理

管理零件（SLDPRT）、組件（SLDASM）和工程圖（SLDDRW）。圖檔中心可以查版本、BOM、出庫人與參照異常。**下載讓你取得檔案，出庫才會鎖定修改權。**

## 已安裝的 Windows 測試主機

1. 如果專案根目錄有本機捷徑 `Start-DEV017.cmd`，雙擊即可。它不是 Git 內的安裝程式。也可從檔案總管開啟下列發布目錄的啟動檔，或在 PowerShell 執行：
   ```powershell
   & "$env:LOCALAPPDATA\SWPdm\releases\DEV-017-20261204\Start-DEV017.cmd"
   ```
2. 等待啟動檢查完成，開啟[圖檔中心](http://127.0.0.1:5174/documents)。遇到問題先到[系統概覽](http://127.0.0.1:5174/)按「重新檢查」。同一受信任區網的其他電腦須將網址中的 `127.0.0.1` 換成主機 IPv4，且須能連到 Web 5174 和 API 5000。
3. 既有服務正常時，重複執行啟動器不會再開一套。啟動失敗先查發布目錄的 `logs`、PostgreSQL 服務及連接埠占用；不要直接結束未知程序。此入口不執行 migration，也不會自動部署新原始碼。

如果只有 Git 原始碼，請從下方「隔離開發與驗證」開始。不要用 `start.sh` 代替 Windows 啟動器：它會先執行資料庫遷移。詳見[發布與復原紀錄](ai-doc/reports/local-selective-workflow-2026-12-04.md)。

## 選對操作

| 目的 | 從哪裡開始 | 注意事項 |
| --- | --- | --- |
| 新增圖檔 | 首次匯入 → 單檔入庫／資料夾與多檔 | 先確認 CAD 品號。整組圖面一起提供參照檔；批次可能部分成功，只重試失敗項目。 |
| 只看圖或取得完整參照 | 圖檔中心 → 明細 → 工作套件 → 建立預覽 → 只下載完整參照 | 不出庫。組件或工程圖也可用 Pack & Go 選版；版本歷史的「單檔」不含整套依賴。 |
| 只改一個零件 | 工作套件 → 選擇修改範圍 | 只把該零件設為「出庫修改」，其餘設為「僅供參照」。傳統「整套關聯出庫」會鎖必要關聯檔。 |
| 只改工程圖 | 從工程圖建立工作套件 | 模型隨參照下載；只選工程圖出庫。若改到未出庫模型，預檢會阻擋。 |
| 一併更新父組件 | 影響分析 → 納入要更新的父件 → 重新預覽 | 將要連動的現行 WIP 組件逐層設為「出庫並自動採用變更子件」。未選父件仍指向原版本。 |
| 單份修改或改品號 | 原文件 → 修改後入庫 | 填原出庫人、變更原因，核對品號。確為新設計才走「另存為新料號」；不改歷史 BOM。 |
| 放棄修改 | 取消出庫／檢查出庫狀態 → 預覽 → 核對後確認 | 只復原本次取得且仍匹配的鎖；本機修改不會自動上傳或刪除。若批次預覽失敗，勿視為已解鎖。 |

**範例：C → B → A。** 只改 A 且只出庫 A，得到 A2，B1 仍引用 A1。若 B、C 也要更新，須明確選擇兩層父件連動；成功後為 C2 → B2 → A2。舊 C1 → B1 → A1 仍可追溯。系統版本 Ver. 和工程版次 Rev. 是兩件事。

### 工作套件交回前

- 保留原檔名、全部參照檔、`manifest.json` 和 `baseline.json`。修改後將完整內容壓回 ZIP，填寫變更原因，先預檢，再核對會建立新版與沿用的清單。工作套件壓縮及解壓內容各限 64 MiB。
- 遇到未出庫修改或缺檔，保留工作副本，從同一套件補回正確檔案再預檢。需工程重建時，先儲存並關閉既有 SolidWorks 工作階段。
- 「沿用版本」（Reused）不等於解鎖。本分支若只出庫子件，可從根文件的「檢查出庫狀態」選本人批次，確認只列出本次新鎖。全部沿用時不需解除；若要放棄更早的修改，須另查原批次或該文件的鎖。本機已部署配套 API 與前端，見[發布紀錄](ai-doc/reports/local-audit-release-2026-12-27.md)及[隔離驗證](ai-doc/qc/audit-fixes-2026-12-27.md)。
- 工作基準在服務記憶體內，最長 8 小時，重啟或被淘汰後須重建。提交結果不明時先核對版本與鎖，不要連續送出。Vault 清單依資料庫快照判斷參照，並不等於已用 SolidWorks 重建。

## 隔離開發與驗證

以下從**獨立工作區根目錄**執行。已驗環境為 Windows、.NET 8 SDK、Node.js 24 與 npm。測試使用 SQLite 記憶體庫、暫存 Vault 和合成 CAD，不需要正式連線或授權金鑰。

```powershell
$env:SWPDM_CONTRACT_PG = $null
npm --prefix src/SWPdm.Web ci --ignore-scripts
dotnet test tests/SWPdm.ContractTests -c Release
node --test tests/*.test.mjs
npm --prefix src/SWPdm.Web run lint
$env:VITE_PDM_API_URL = 'http://127.0.0.1:5010'
npm --prefix src/SWPdm.Web run build
```

檢查 Node 輸出的 `todo`，不能只看結束碼。要手動驗證，先確認 5010、5175 沒有被占用，再用兩個 PowerShell 視窗分別執行：

```powershell
# 視窗 A：啟動獨立測試 API
dotnet run --project tests/SWPdm.UiFixture -c Release --no-launch-profile

# 視窗 B：預覽剛才指定 5010 建置的前端
npm --prefix src/SWPdm.Web run preview -- --host 127.0.0.1 --port 5175 --strictPort
```

開啟[隔離圖檔中心](http://127.0.0.1:5175/documents)，確認 [5010 健康檢查](http://127.0.0.1:5010/health) 有 `fixture: true`，清單初始為 65 份，包含 WORK-C、WORK-B、WORK-A、WORK-REF、WORK-D。若前端指向 5000，立即停止測試並重新指定 5010 建置。兩個視窗各按 Ctrl+C 停止。不要把此測試版前端發布到實際主機。

### 重跑瀏覽器與效能檢查

- 在有 Microsoft Edge 和 Playwright 的環境中，從第三個 PowerShell 視窗執行 `node tests/audit-ui.cjs`。若使用外部 Playwright，讓 `NODE_PATH` 指向其所在的 `node_modules`；可設 `PDM_QC_SCREENSHOTS` 到空白輸出目錄保存截圖。此腳本會修改合成資料（包含出庫、入庫、取消），每輪須重新啟動測試 API，勿與其他人共用。
- 在另一輪全新測試 API 執行 `node tests/measure-ui-fixture.mjs`，各端點暖機 2 次、量測 15 次。比對[原始檢查](ai-doc/qc/project-audit-2026-12-27.md)與[修正驗證](ai-doc/qc/audit-fixes-2026-12-27.md)。

## 維護索引

| 位置 | 用途 |
| --- | --- |
| [Web](src/SWPdm.Web/src) | React／TypeScript，頁面、彈窗及 API 呼叫 |
| [API](src/SWPdm.Api) | ASP.NET Core 路由、入庫、鎖、工作套件與交易 |
| [資料與 CAD](src/SWPdm.Sample) | EF Core、PostgreSQL、儲存與 SolidWorks 介接 |
| [驗證手冊](tests/README.md) | 隔離 PostgreSQL、原生 CAD 驗證及歷史測試條件 |
| [工作套件規格](ai-doc/decisions/ADR-006-selective-edit-workflow.md) · [批次復原](ai-doc/decisions/ADR-003-checkout-batch-recovery.md) | 修改範圍、版本及鎖的規則 |
| [任務](ai-doc/dev_task.md) · [文件索引](ai-doc/documentation_map.md) | 查找待辦、設計決策和歷次部署證據 |

實際部署需要 PostgreSQL、獨立 Vault 路徑、SolidWorks Document Manager 授權及 [Interop](lib/README.md)；需要工程重建的流程另需完整 SolidWorks 環境。開發用設定可放在未追蹤的 `src/SWPdm.Api/appsettings.Development.json`，核對 `Database:ConnectionString`、`LocalStorage:VaultPath`、`SolidWorksDocumentManager:LicenseKey`。不要提交金鑰、連線密碼或圖檔。操作人名稱不是登入驗證，僅限受信任的測試環境。
