# DEV-017｜SolidWorks 隔離驗證：只修改組件內的零件 A

**通過。** 從父組件 B 只出庫 A，修改幾何後實際入庫產生 A2。父組件 B 和另一個零件 R 都維持第 1 版。
選用最新版本時，B1 載入 A2；依儲存版本開啟時，B1 仍載入 A1。兩種選版都能完整重建並在新的 SolidWorks 程序中重開。

- 驗證時間：2026-12-28 10:19:38–10:24:00（UTC+8，依[執行紀錄](solidworks-roundtrip-2026-12-28/stages.txt)）。
- 程式基準：`main@955fe84e67cc50c32e28d6443a4e9e1bedf9a800`。測試用 API 與 CAD 程式檔的 SHA-256 均與[本機部署版](../reports/local-audit-release-2026-12-27.md)相同。
- 測試環境：SolidWorks 2025、Document Manager、全新 SQLite 記憶體資料庫和私有 Vault。直接驗證 PDM 服務與原生 CAD，不經正式站台。

## 出庫、重建與入庫

1. 用三份測試 CAD 副本建立 A1、B1、R1。B1 參照 A1 和 R1。只鎖定 A，B、R 僅供參照。重複下載工作套件，內容一致。
2. 用 [SolidWorks 幾何驗證工具](../../tests/SWPdm.NativeWorkflowVerifier/NativeGeometryEdit.cs)將 A 的擠出從 10 mm 改為 20 mm，重建並儲存。體積由 1,000 增至 2,000 mm³。逐檔核對，只有 A 的雜湊改變。
3. 完整 ZIP 通過預檢，僅 A 需要更新。[工程驗證器](../../src/SWPdm.Api/Configuration/EngineeringValidator.cs)完整重建後，[入庫服務](../../src/SWPdm.Api/Services/WorkflowIngestService.cs)建立 A2，B1、R1 沿用。三份文件均無鎖。重送同一次入庫，結果相同，總版本數仍為 4，未產生 A3。

## 重新下載、量測與重開

| 下載方式 | B1 實際參照 | 重新下載後量得的 A 體積 | 父組件重建、儲存副本後再開 |
|---|---|---:|---|
| 最新版本 | A2、R1 | 2,000 mm³ | 通過 |
| 依儲存版本 | A1、R1 | 1,000 mm³ | 通過 |

每種套件都先用新的 SolidWorks 程序量測下載的 A。另以[套件重開驗證工具](../../tests/SWPdm.NativeWorkflowVerifier/NativeShippedPackageVerifier.cs)將原套件複製到新目錄，不先改寫參照，直接開啟 B，核對實際載入路徑，完整重建並儲存副本。關閉後再以新程序開啟，核對保留的參照和組態。

檔名前綴表示版本 ID，不是版序：`v1__TEST-A.sldprt` 是 A1，`v4__TEST-A.sldprt` 是 A2。B1、R1 的版本 ID 分別為 2、3。執行紀錄的 `locks=1` 表示只有文件 ID 1（A）持鎖，`locks=` 表示無鎖。

## 資料保護與驗證範圍

隔離庫的歷史 BOM 指紋及三份原始版本均未改變。三份測試來源、私有庫四份版本檔和兩套件共六份 CAD 的雜湊均符合預期。結束時無殘留 SolidWorks 程序或測試文件鎖。

未連線至現用資料庫、執行 migration、修改正式歷史 BOM 或操作 Vault 原檔。本例不涵蓋自動升版父組件、複雜工程圖、多組態或第二台工作站。

<details>
<summary>程式雜湊及原生測試結果（pass.json）</summary>

- `SWPdm.Api.dll` SHA-256：`F71B87F1D8FBF9F2B4C5CF6C526981A3672A53EF01B238945185EE9FC916CC23`
- `SWPdm.Sample.dll` SHA-256：`8398AD767968C2B872DA74BD82B87BB4CD3C860985CD8A89AA0FE41666AEA2D5`
- 結束碼：`0`；最終狀態：`NATIVE_ROUNDTRIP_PASS`。

```json
{
  "geometry": {
    "beforeDepthMetres": 0.01,
    "afterDepthMetres": 0.02,
    "beforeVolumeCubicMetres": 1.0000000000000002E-06,
    "afterVolumeCubicMetres": 2.0000000000000003E-06
  },
  "results": [
    {
      "documentId": 1,
      "versionId": 4,
      "versionNo": 2,
      "outcome": "CreatedVersion"
    },
    {
      "documentId": 2,
      "versionId": 2,
      "versionNo": 1,
      "outcome": "Reused"
    },
    {
      "documentId": 3,
      "versionId": 3,
      "versionNo": 1,
      "outcome": "Reused"
    }
  ],
  "all": [
    {
      "kind": "latest",
      "versionId": 4,
      "volumeMm3": 2000.0000000000002,
      "rootFirstRebuildAndReopen": true
    },
    {
      "kind": "saved",
      "versionId": 1,
      "volumeMm3": 1000.0000000000001,
      "rootFirstRebuildAndReopen": true
    }
  ],
  "originalsUnchanged": true,
  "retryIdempotent": true,
  "unlocked": true
}
```

</details>
