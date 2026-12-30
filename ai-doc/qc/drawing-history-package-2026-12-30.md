# 工程圖版本歷史 Pack & Go｜隔離驗證

基準 fe3dd78。僅變更 Documents.tsx。使用獨立前端建置、已部署 API 的副本、隔離 PostgreSQL 與 Vault，無正式套用。前端 build、lint 及 git diff --check 通過。

## 操作與預期

從圖檔中心 → 工程圖 → 版本歷史 → 指定版次的 Pack & Go 進入。勾選框預設關閉，版本選單保留原簽入版；額外加入關聯工程圖或替換版次必須明確選擇。關閉再開不沿用上次勾選，組件入口維持原預設。

## Edge 實測

以 SolidWorks 2025 SP5.0 新建 TEST-D 工程圖，僅出庫工程圖、修改註記後上傳完整 ZIP 並升版。TEST-D Ver.1 → Ver.2（版本 ID 3 → 5）。TEST-B 組件與 TEST-A、TEST-R 零件均 Reused、未鎖定、仍 Ver.1，原檔雜湊及組件子件關聯不變。

| 操作 | ZIP 內工程圖 |
| --- | --- |
| Ver.1 下載原簽入版本 | 僅 Ver.1 |
| Ver.2 下載原簽入版本 | 僅 Ver.2 |
| Ver.1 不改選，下載所選版本 | 僅 Ver.1 |
| Ver.1 手動改選 Ver.2 | 僅 Ver.2 |
| Ver.1 手動勾選關聯工程圖 | Ver.1 與 Ver.2，根檔仍 Ver.1 |
| 再開啟 Ver.1 | 僅 Ver.1 |

每包均有原簽入組件、兩份零件、manifest.json。檔名前綴為版本 ID，不等於版次。另確認組件歷史下載仍預設勾選。瀏覽器未記錄 HTTP 或主控台錯誤。

## SolidWorks 重開與隔離

將測試來源、編輯目錄暫時改名，分別在獨立程序中開啟最終版預設下載的 Ver.1、Ver.2，兩版均 err=0、warn=0，重建成功。三個視圖都載入各自解壓目錄內的 TEST-B，零件 TEST-A、TEST-R 亦位於對應目錄。原註記 QC-DRAWING-ONLY-V1 與修訂註記 QC-DRAWING-ONLY-V2 / REVISED 符合指定版次。開啟前後套件雜湊不變，測試目錄已還原。

隔離服務已停止。未執行現用資料庫 migration。現用資料庫、歷史 BOM、Vault 及設定檔唯讀快照前後 SHA-256 均為 2BF12E9D6D89EF5478F378164D0BE59C490F554A113261F0EBCB94834DDEE230。
