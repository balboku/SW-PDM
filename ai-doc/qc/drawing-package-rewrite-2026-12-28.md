# 工程圖升版後下載套件｜隔離驗證

基準：main 5fcea07。使用 SolidWorks 2025（33.5.0）、Document Manager、部署版對應 API 和隔離建置的 SWPdm.Sample。使用 SQLite 記憶體資料庫與暫存測試檔案，未部署，未使用現用資料庫、歷史 BOM 或現用 Vault。

## 原因與修正

舊版重現：工程圖內部的變更紀錄呈「工作路徑 → 儲存路徑 → 封裝路徑」。Document Manager 解析到最後一段，但完整 SolidWorks 兩次均讀取中間路徑。只在受保護的工程圖副本上撤銷既有單段替換，儲存、關閉、檢查後重新繫結。遇到衝突或無法確認的舊映射拒絕交付。不回寫已存在的原檔或歷史資料。

## 實機驗收

1. 以兩個測試零件 TEST-A、TEST-R 的副本建立新組件 TEST-B，製作含三視圖的 TEST-D。出庫前後四檔 ZIP 一致，僅 D 取得鎖，三個 3D 檔供參照。
2. 先開工程圖，將註記 QC-DRAWING-ONLY-V1 改為 QC-DRAWING-ONLY-V2，重建及儲存，僅 D 的雜湊改變。另造未出庫 3D 內容不同的上傳包，確認阻擋且不升版。
3. 正確套件通過實機重建入庫。只有 D 建立 v2；B、A、R 都沿用 v1。重送仍共五筆版本、零鎖，兩版 D 都指向同一 B。初版檔案及既有測試 BOM 雜湊未變。
4. 重新下載 D v2，以全新程序直接開啟工程圖。來源可用時，以及暫時將本輪 input、edit、vault 三個測試目錄改名使原路徑不可用時，三個視圖均指向下載包的 v2__TEST-B.sldasm；組件元件路徑為包內 v1__TEST-A.sldprt 與 v4__TEST-R.sldprt。檔名前綴為版本資料列 ID，不是版本號。兩輪註記均為 V2，無開啟錯誤或警告，包內雜湊不變。恢復測試目錄後另下載 D v1，重開為 V1。

## 提交前獨立重測：修改後上傳與重新下載

另建一批隔離資料，透過工作套件服務上傳完整 ZIP（僅修改工程圖），執行預檢、SolidWorks 重建與入庫。未走瀏覽器或 HTTP，也不是以單檔新增文件方式上傳。

- 入庫後讀回版本關聯：D v1、D v2 均連到 B v1，B v1 連到 A v1、R v1，四筆狀態均為 Resolved。只有 D 新增版本，三份 3D 無出庫、無升版。
- 從 D v2 重新建立工作預覽並下載，不沿用出庫前的工作票。工作 ZIP 內四份 CAD 的 SHA-256 與本次預覽相符，依賴鏈及版本正確，下載後仍為零鎖。
- 另從 D v2 建立一般下載包。來源可用及三個測試來源目錄均不可用時，各啟動新的 SolidWorks 直接開啟工程圖，皆為零錯誤、零警告。三個視圖與兩個零件路徑均在解壓目錄，V2 註記正確，重開後套件內容不變。

## 回歸

- SWPdm.ContractTests（PackageTests、NativeReferenceCacheTests）：93 通過，0 失敗，0 略過。
- SWPdm.NativeWorkflowVerifier：提供獨立暫存 swpdm_dev017_native_<GUID> 目錄，cad 子目錄放單模型工程圖及其模型，設定 SWPDM_DEV017_DM_KEY，傳入該目錄與 --drawing-rewrite。兩次重寫後檢查最終目標及中間別名，NATIVE_DRAWING_REWRITE_PASS。此探針不取代完整 SolidWorks 重開測試。
- 本次實測範圍為單組件、兩零件、三視圖；未驗證多模型工程圖或跨機部署。
