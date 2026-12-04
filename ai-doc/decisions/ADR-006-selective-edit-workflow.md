# ADR-006：完整工作套件、選擇性出庫與受控父組件連動

日期：2026-12-03。來源：使用者要求四階段全部執行。執行邊界為本地實作與隔離驗證，非發布／目前資料寫入授權。

## 決策與相容性

- 新增 DEV-017 作為一個整合交付點；四階段均屬本輪，不重開已完成 DEV-012～016。
- 影響分析依文件身分跨版本向上查詢，分開現行／歷史、抑制／未解析證據；候選不等於必須修改。
- 工作套件沿用 ADR-004 全部原生護欄；額外選定的現行父文件可作為套件根，所有依賴完整重算。
- 預覽保存已驗證 ZIP 與伺服器基準，下載同一份成品；新增依賴也提供版本選擇。
  下載前重新檢查版本與來源 SHA；過期／服務重啟／被淘汰時明示重建預覽，不降級使用未驗證 manifest。
- 基準為伺服器隨機 256-bit ticket，ZIP 內 baseline.json 僅帶 ticket，不信任客戶端改寫的 manifest。
  基準及預檢暫存只在本機服務記憶體，有限期與容量上限；不新增資料表／migration。
- 新路由選擇性出庫只鎖定明確選定文件，CAS 保護版本及鎖；未選依賴／其他人鎖不阻擋純參照下載。
  ADR-003 舊路由保留相容行為，新增批次仍只記錄當次新鎖；取消不推導目前 BOM。
- 工程圖只改註記／排版時只選工程圖；3D 隨套件下載但不鎖／升版。若其內容確有修改，預檢阻擋未選文件。
- 上傳完整工作 ZIP，逐檔比對伺服器保存的套件 SHA；未提供不是未修改，未知／重複／traversal／壓縮炸彈拒絕。
  同時比對庫內 BOM 與套件選版，參照採版改變獨立於使用者內容修改。
- 預檢後使用同一份伺服器暫存位元組執行，所有鎖／版本再次核對；不把一般既有逐根 batch 改成整批交易。
- 新工作流程只更新既有 WIP 身分／同 Rev；不另建新品號，不修改 Released／歷史。
  明確選定的 WIP Assembly 可自動採用已修改子件；由下而上建立新 CAD／BOM，未選父文件不更新。
  父件必須有有效本人鎖；未變更選定文件沿用且不解鎖。
- 原生參照、組態／旗標、身分與完整 SolidWorks 重建／儲存成功後才可寫入新版。
  無完整工程驗證能力時回傳阻擋／待確認，不以 DM／fake 當成真幾何通過。
  完整 API interop 為可選建置依賴；沒有該 SDK 的成品保留唯讀／出庫能力，但工程入庫 gate 拒絕。
  native 開啟前先驗明所有參照都在工作副本；3分鐘逾時不寫庫，未結束的 native 作業保留私有暫存與序列化鎖直到完成。
- 新版本及新 BOM／目前指標在單一 Serializable 交易提交；既有原檔／歷史 BOM 永不改寫。
  只向新 GUID 儲存位置寫新檔；失敗回滾 DB，僅清理本次新檔，不解除其他鎖。
  ticket 序列化並快取成功結果避免重送升版；重啟後舊 ticket 失效，不自動重試未知提交結果。
- actor 沿用現有自填名稱，非新增登入／授權；正式多人 Auth 另行決策。

本 ADR 相容擴充 ADR-003／004／005，僅新工作流程有選擇性出庫與明確修改集交易；不放寬舊入庫解析器政策。

## UX 與四階段 gate

使用者在 Vault 選定文件後開啟「工作套件」，完成預覽 → 選擇修改／自動父件 → 出庫／下載 → 上傳 ZIP 預檢 → 確認入庫。
首屏顯示鎖定／參照／連動數量與下一步，說明降層。預設只選根文件修改、不預選所有父件。

| 階段 | 範圍／進入條件 | 驗收與下一階段 |
|---|---|---|
| 1 | 跨版本影響、完整原生套件與選版預覽 | 舊版使用者可找到，換子組件後新增依賴可選，成品與預覽一致後進 2 |
| 2 | 可信基準、修改預檢、選擇性出庫 | 未選文件不鎖；未出庫修改／缺檔／篡改／過期／競態阻擋後進 3 |
| 3 | 已選 WIP 父件連動／原子版本更新 | C2→B2→A2；未選及歷史不變，原生工程 gate 未過不可寫入後進 4 |
| 4 | 前端與隔離整合 QC | SQLite／新 PG、正常與失敗復原、1440／1024／768／390 畫面及錯誤掃描 |

## QA 與停止條件

P0：錯鎖／歷史改寫／不可信基準／漏檔／同身分多版本／鎖及版本競態／重試重複升版／半套版本提交。
P1：新依賴選版／舊版與歷史分流／組態與虛擬抑制／明確工程 gate／手機操作與錯誤下一步。
逐例使用私有 SQLite 或全新 127.0.0.1:55433 contract PG 與私有 Vault；禁止目前 5432/swpdm、5000／5174 切換與 Vault 原檔。
真原生測試與合成 HTTP 分開；第二台實機不可用則明列未驗，不宣稱完整通過。
未知提交結果不清理可能已提交檔案；重新讀取紀錄判定，不能盲目重送。

## 延後範圍與恢復條件

持久跨重啟工作階段／背景任務、Released 工程修訂與多人 Auth：需求明確時另立契約，不在本輪加表。
發布、migration 或正式資料／歷史修復：Release Gate Required，需後續明確指示；本輪不產生可執行發布 artifacts。

使用思考習慣：#變數控制、#可驗證性、#溝通設計

## 執行證據與原生 API

2026-12-04 原生複驗補充：開檔僅允許 `swFileLoadWarning_NeedsRegen=32` 作為「待重建」中間狀態，不作成功證據。
其餘開檔錯誤／警告仍拒絕；逐組態完整重建後 `NeedsRebuild2` 必須為0，What's Wrong／特徵檢查無異常，
儲存無錯誤／警告且重建需求仍為0才可進行新版本交易。當前組態已吻合時不重複切換，否則須驗明切換後名稱。
背景工作階段由整批結束後一次關閉，不在逐檔間關閉最後一份文件。
依據：[開檔警告定義](https://help.solidworks.com/2024/english/api/swconst/SolidWorks.Interop.swconst~SolidWorks.Interop.swconst.swFileLoadWarning_e.html)、
[重建狀態](https://help.solidworks.com/2025/English/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.IModelDocExtension~NeedsRebuild2.html)、
[背景文件關閉生命週期](https://help.solidworks.com/2024/english/api/sldworksapi/solidworks.interop.sldworks~solidworks.interop.sldworks.isldworks~closedoc.html)。

[本輪 QC](../qc/selective-workflow-qc-2026-12-03.md)；合成整合及受控原生三層核心通過，複雜 CAD／跨實機仍待驗，不是發布核准。
實作依據：[ForceRebuild3](https://help.solidworks.com/2024/english/api/sldworksapi/solidworks.interop.sldworks~solidworks.interop.sldworks.imodeldoc2~forcerebuild3.html)、
[What's Wrong count](https://help.solidworks.com/2023/english/api/sldworksapi/SolidWorks.Interop.sldworks~SolidWorks.Interop.sldworks.IModelDocExtension~GetWhatsWrongCount.html)、
[ActivateSheet](https://help.solidworks.com/2019/english/api/sldworksapi/SolidWorks.Interop.sldworks~SolidWorks.Interop.sldworks.IDrawingDoc~ActivateSheet.html)、
[Save3](https://help.solidworks.com/2025/English/api/sldworksapi/SolidWorks.Interop.sldworks~SolidWorks.Interop.sldworks.IModelDoc2~Save3.html)。

### 2026-12-04 原生快取及實際載入護欄

- `GetChangedReferences` 同一原路徑若出現不同目標（包含 identity 與 redirected 並存），禁止以最後一筆覆蓋前筆。
  同值重複允許；衝突以 `PACKAGE_NATIVE_CACHE_CONFLICT`／`WORKFLOW_NATIVE_CACHE_CONFLICT` 回409，安全訊息要求保留工作副本並人工確認參照，不回傳伺服器私有路徑。
  此策略是拒絕不可信證據，不是自動治癒既有 CAD、Vault 或歷史 BOM。
- 完整 SW 開啟前核對**實際搜尋所得**依賴，允許未改動 ZIP 搬移到新私有目錄；所有搜尋目標仍須在本次精確依賴白名單。
  不只依賴已存舊絕對路徑，亦不因此採同名猜配。
- 開檔及每次組態／圖紙切換後，以 `GetDocuments`、`IComponent2.GetPathName` 與實際 loaded model 路徑核對只載入本次宣告的副本；
  非虛擬外部模型不得越界。工程後仍逐檔 DM 重開核對目標／組態／旗標，再決定是否提交新版。
- 受控測試種子採 `source__` 不同原生名稱，避免測試器同名搬移先污染替換快取；另以已重現的衝突原生副本驗證負向拒絕，不隱藏問題樣本。

實際載入 API：[GetDocuments](https://help.solidworks.com/2024/english/api/sldworksapi/solidworks.interop.sldworks~solidworks.interop.sldworks.isldworks~getdocuments.html)、
[GetPathName](https://help.solidworks.com/2024/english/api/sldworksapi/solidworks.interop.sldworks~solidworks.interop.sldworks.icomponent2~getpathname.html)。
