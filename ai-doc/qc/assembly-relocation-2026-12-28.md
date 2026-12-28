# 搬移組件與整包升版｜隔離驗證

範圍：codex/cad-thumbnail-preview，未部署。使用獨立測試 CAD 副本、PostgreSQL、Vault、Edge 及 SolidWorks 2025 SP5.0。

## 失敗原因與修正

1. 搬移 TEST-B 後，GetComponents 報告原始 TEST-A 與 TEST-R 路徑，GetExternalFeatureReferences2 另回報搬移位置，兩組路徑各自指向同一批已選版本。重寫後特徵依賴和元件合併，原比對仍要求空白子組態也必須匹配，預覽回 409。
2. 僅處理重複依賴可以通過 Document Manager，但同一目標又做個別元件替換時，完整 SolidWorks 搬移開啟回 swFileNotFoundError (2)。四份對照副本中，只處理舊路徑甚至可能回 0 卻使用來源目錄，故須核對載入實體路徑。
3. 套件重寫優先沿用已確認的文件級替換，避免疊加指向暫存位置的元件替換。元件保留舊快取時要求重開後具備一致元件識別、組態、抑制狀態、同版解析與套件內完整目標路徑證據。只合併同一父組態無獨立元件資訊的特徵別名，不靠檔名推定。
4. 初次對照顯示新版右側元件貼邊。組件預覽在儲存後縮小視圖至 fit 的 80%，不回寫視角。

## 實測步驟

- Edge 由 TEST-B 根組件建立完整工作包（含兩個零件）；只出庫 TEST-B。SolidWorks 重建並將 TEST-R 元件 X 從 20 調至 35 mm，只修改組件。完整 ZIP 回傳、預檢、重建入庫。
- 核對兩版 BOM、原始下載內容雜湊、工作鎖、回傳版次、縮圖與瀏覽器錯誤。分別由版本歷史下載原簽入版 Pack & Go。
- 將原始、搬移與修改目錄暫時改名（僅 QA 副本），分開啟動 SolidWorks，要求實際載入路徑皆位於對應解壓目錄。允許開啟時 NeedsRegen (32)，要求無載入錯誤且完整重建成功、無待重建項目。量測後不儲存，驗證套件內容雜湊不變，還原 QA 目錄。

## 結果

- 契約測試 208/208；含同版多次出現、不同版次、相同檔名但不同路徑、組態錯誤、抑制狀態、元件識別差異、獨立特徵依賴與缺少證據。
- Edge 工作包、升版、縮圖與兩次歷史下載完成，驗收流程無 HTTP 或主控台錯誤。TEST-B 文件 2：Ver.1 (ID 2) → Ver.2 (ID 5)。TEST-A (ID 1) 與 TEST-R (ID 4) 都 Reused，無出庫、不升版；入庫後全部無鎖。
- 原簽入版本下載包根檔分別為 v2__TEST-B.sldasm、v5__TEST-B.sldasm；兩者都連到 v1__TEST-A.sldprt 與 v4__TEST-R.sldprt。TEST-D 未選升版，仍連到 v2__TEST-B.sldasm，有一筆更新提示，故新包含工程圖時會一併帶入其原參照舊版。
- Edge 直接載入兩個版本的縮圖端點，比對頁不是產品新增介面。兩版均 HTTP 200、640 × 480；舊圖 SHA-256 d1163e593b70ef633e6450e7ce7e2be570fe1e1c56a6f0c3e6cb6b11a9a88fb0 未變；新圖 abf8971f9e7ebd03a2cc217e7d24da2d9793fdefda8f5a744db7fadb6621d43a 與隔離 Vault 一致，兩個元件均完整可見。
- 兩輪離線重開皆 errors=0、warnings=32，完整重建通過。兩份組件各自載入其解壓目錄內兩份零件，TEST-R 位置依次為 20、35 mm，TEST-A 體積均為 1,000 mm³。隔離服務停止，QA 路徑已還原。現用資料庫、歷史 BOM、Vault 前後唯讀快照 SHA-256 均為 2BF12E9D6D89EF5478F378164D0BE59C490F554A113261F0EBCB94834DDEE230。
