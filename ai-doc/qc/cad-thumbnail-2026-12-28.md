# 圖檔中心縮圖 HTTP 404｜隔離驗證

基準 main 65109a6，分支 codex/cad-thumbnail-preview。未部署、未執行現用資料庫遷移。

## 原因及處理

- Document Manager 的圖片物件不是 PNG 位元組；原動態呼叫缺少 out 錯誤參數。改用 ISwDMDocument11.GetPreviewPNGBitmapBytes 並檢查回傳碼及 PNG 檔頭。
- 工作套件升版原本漏存解析出的縮圖。新版本保存自己的縮圖並納入失敗清理，不沿用舊圖。
- 既有版本未記錄縮圖或縮圖檔遺失時，限定 Vault 安全路徑，唯讀讀取同一版本 CAD 內嵌預覽，不回填。沒有預覽時回 204 供前端顯示檔案圖示；不存在的版本仍回 404。

## 結果

- Release 建置 0 錯誤、0 警告。dotnet test tests/SWPdm.ContractTests -c Release --no-restore：SQLite 198/198，含合成工程圖工作套件升版、舊版不變、遺失縮圖及不存在版本。
- 獨立 PostgreSQL 55483、API 5010、Edge 5175，僅 loopback；獨立 Vault。使用先前 SolidWorks 測試檔副本。TEST-A 零件指向已遺失縮圖，TEST-R 零件有縮圖，TEST-B 組件與 TEST-D 工程圖沒有縮圖紀錄。四者 HTTP 200，回應 SHA-256 均與解析所得 PNG 相同；Edge 清單四張及組件明細皆解碼為 640×480，無瀏覽器錯誤。測後隔離服務均已停止。
- SolidWorks Document Manager 另直接讀取含 A2、B2、B3 的七份隔離樣本，均為 swDmPreviewErrorNone 與 PNG 檔頭。此項不是本輪桌面版重建。使用者正在使用 SolidWorks，未接管；待關閉後以專屬程序重新編輯、儲存、升版並比對瀏覽器新舊縮圖。
- 現用資料庫、歷史 BOM 與 Vault 唯讀快照前後 SHA-256 相同：2BF12E9D6D89EF5478F378164D0BE59C490F554A113261F0EBCB94834DDEE230。

## 桌面版延伸驗證（隔離）

- SolidWorks 2025 SP5.0 建立獨立組件、工程圖。Edge 僅出庫 TEST-A，TEST-B、TEST-R、TEST-D 的鎖擁有者均為空。
- 桌面版將 TEST-A 擠出深度 10 → 20 mm，完整重建及儲存後實測體積 1,000 → 2,000 mm³。只有該零件的檔案內容異動。
- 入庫前 CAD 的 SHA-256 從 F1B54BF2… 變為 4C3A0D37…，但 Document Manager 取出的新舊內嵌預覽均為 11,254 bytes、SHA-256 B4AA302CEBFA52AD1C0E10CC4D80CF82D091E4286067CD6078AE3FB7981CEDBB。故不能以 HTTP 200 或有 PNG 直接判定新版外觀正確。
- 首次預檢預計新增 1 版，重建遇到 ENGINEERING_BUSY，回 409。不同批次 ZIP 被拒絕；改以相同版本基準的新套件放入原修改件，重新預檢通過。

## 重建後即時預覽修正與升版複驗

- 重建全部組態並還原原組態／圖紙、儲存成功後，在私有工作副本調整顯示範圍、重繪、SaveBMP，轉成 PNG。以完整路徑對應本次重建文件，工作套件升版不再使用可能過時的內嵌 PNG。輸出失敗時中止，不修改舊版本或回寫原圖檔。未改歷史縮圖的唯讀取得策略。
- SQLite 契約測試 198/198；工程圖模擬測試提供不同的解析值與重建值，確認新版選取重建值。UI Fixture 與 NativeWorkflowVerifier Release 建置均無警告及錯誤。
- 隔離 PostgreSQL、專用 Vault、Edge、SolidWorks 2025：舊測試組件移至新位置後工作套件預覽被組態檢查攔截（409），未放寬保護。改以 TEST-A 為根文件，單件出庫並上傳先前 20 mm 修改件（雜湊 4C3A0D37…），通過預檢、完整重建、入庫。非組件整包驗收。
- TEST-A Ver.1 → Ver.2（版本 ID 1 → 5），只有 TEST-A 新增版本，入庫後無鎖。TEST-B、TEST-R、TEST-D 仍 Ver.1；原組件子件關聯未變，TEST-B 顯示一筆參照更新。
- Edge 兩個版本端點均為 HTTP 200、640 × 480。舊圖 B4AA302C… 仍為立方體；新圖 11AA985E… 是長方體，和隔離 Vault 新存 PNG 一致。零件流程無 HTTP 或主控台錯誤。並排圖由驗證頁直接載入兩版本端點，不是新增的產品介面。
- 分別下載兩版，以專屬 SolidWorks 程序重新開啟，質量屬性量測為 1,000 與 2,000 mm³，量測前後下載檔位元組未變。隔離服務均停止，現用資料庫、歷史 BOM、Vault 唯讀快照前後 SHA-256 皆為 2BF12E9D6D89EF5478F378164D0BE59C490F554A113261F0EBCB94834DDEE230。
