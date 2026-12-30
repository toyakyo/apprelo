# Changelog

## 0.16.2 — 2026-12-30

- 自此版本起授權改為 GPL-3.0；先前版本仍為 Apache-2.0。
- 執行檔版本資訊的著作權人改為 Toya Kyo (Go-OnSoft)。
- 功能沒有改變。

## 0.16.1 — 2026-12-20

- 切換語言後按「重新啟動」：新的 AppRelo 會等舊的完全關閉再開啟，不會再誤報「AppRelo 已經在執行中」而沒有開起來。
- 未預期的錯誤會完整寫入 `%ProgramData%\AppRelo\logs` 的紀錄檔，並顯示 AppRelo 自己的錯誤視窗，提醒若正在搬移或還原，重開後到「紀錄與還原」檢查。
- 修正主要按鈕每次啟用或停用都建立新字型、不會釋放的問題（長時間開著會累積 GDI 資源）。
- Windows 高對比模式：AppRelo 改用系統的高對比顏色（頂部分頁、按鈕、磁碟列、清單狀態與提示文字），不再用自訂配色蓋過；切換高對比後重新開啟 AppRelo 生效。

## 0.16.0 — 2026-12-20

- 改用 .NET 10（長期支援版）。.NET 8 已於 2026-11-10 停止支援。執行 AppRelo 需要安裝 **.NET 10 Desktop Runtime（x64）**，不再使用 .NET 8 執行環境。
- 功能沒有改變。

## 0.15.3 — 2026-12-18

- 「檢查新版本資料夾」若只掃描到一部分就出錯，清單與啟動紀錄會標示「檢查沒有完整完成，可能還有更多」，不再讓人以為清單完整。
- 建議搬上層資料夾的確認視窗，其他程式與未識別項目超過 8 個時，會顯示「另有 N 項未列出」，不再靜默截斷。

## 0.15.2 — 2026-12-18

- 「檢查新版本資料夾」：原磁碟讀不到或掃描中途出錯時，不再顯示「沒有發現」，改提醒「無法完整檢查」（啟動時的背景掃描也會在紀錄中提示）。
- 建議搬上層資料夾時，上層裡不在已安裝程式清單中的**檔案**也會列入確認資訊（以前只列資料夾）。
- 上層資料夾裡的程式是否同一發行者，改為完整名稱相同才算（忽略大小寫、空白與 Inc./Ltd./s.r.o. 等公司後綴），不再用「包含」比對。
- HKCU 帳戶提示改查 AppRelo 視窗所在的工作階段，遠端桌面（RDP）下不會再拿實體主控台的帳戶來比對。

## 0.15.1 — 2026-12-18

- 登錄檔審閱視窗會標示「HKCU」來自哪個帳戶（執行 AppRelo 的帳戶）。若用另一個管理員帳戶核准提升權限，而目前登入桌面的是不同帳戶，會用橘色 ⚠ 提醒：桌面帳戶自己的 HKCU 設定不會被搜尋，也不會被更新。

## 0.15.0 — 2026-12-18

- 更新後版本目錄檢查：搬移版本號資料夾（例如 `IntelliJ IDEA 2025.3.3`）之後，更新程式可能在原磁碟同一層另外建立新版本（`IntelliJ IDEA 2026.2.3`）。AppRelo 啟動時會檢查已完成的搬移，若原磁碟上還有同一個產品、不是連結的其他版本資料夾，就在紀錄中提示；「紀錄與還原」新增「檢查新版本資料夾」按鈕，列出這些資料夾（名稱、最後修改、位置），可在檔案總管開啟，或選一個直接帶到「搬移」頁籤準備搬移。只列出與提醒，不會自動搬移任何東西。

## 0.14.0 — 2026-12-18

- 版本號資料夾的程式（例如 `IntelliJ IDEA 2025.3.3`、`CUDA\v12.0`）：從「已安裝程式」開始搬移時，AppRelo 會建議改搬上層資料夾，這樣之後更新程式在旁邊建立的新版本資料夾也會落在新磁碟，不會又裝回 C:。
  - 只在安全時才建議：上層不能是磁碟根目錄或標準的 Program Files、不能在另一個程式的資料夾裡面、裡面不能有不同發行者的程式；同一發行者的其他程式會列出來說明會一起搬移，不在已安裝程式清單中的資料夾會用 ⚠ 提醒確認。
  - 對話框可選「是：改搬上層資料夾」、「否：只搬這個版本資料夾」、「取消」；紀錄中仍用程式名稱。
- 版本號資料夾的判斷擴大：除了整個名稱就是版本號（`v12.0`、`2025.3.3`），名稱「結尾」是版本號或年份（`IntelliJ IDEA 2025.3.3`、`Python-3.12`、`Studio 2024`）也會被辨識並提醒。
- 上層資料夾搬移後，裡面各程式在「已安裝程式」清單中會顯示「已搬移」，不再讓人誤以為還能再搬一次。

## 0.13.1 — 2026-12-18

- 「更新」頁籤找不到 Release 時，只顯示「找不到已發佈的新版本。」，不再附上推測原因的說明。

## 0.13.0 — 2026-12-18

- 新增第四個頁籤「更新」：顯示目前版本與上次檢查時間，「檢查更新」按鈕查詢 GitHub 上最新的正式版（`toyakyo/apprelo` 的 Releases，不含預覽版與草稿），有新版時顯示版本與更新說明，「開啟下載頁面」開啟該版本的 Release 頁面。選項「程式開啟時檢查更新」預設開啟，每天最多一次，在背景靜默進行；有新版時頁籤上出現紅點並在紀錄中提示，沒網路或失敗則不打擾。
  - 只送出一個匿名的公開 API 請求，不含任何使用者或電腦資訊；不會自動下載或安裝，只會開啟本專案自己的 Release 頁面（伺服器回傳的其他網址一律不採用）。專案若還沒有 Release 或是私有，會顯示「找不到已發布的版本」。

## 0.12.0 — 2026-12-18

- 「紀錄與還原」清單最前面新增「程式」欄，顯示搬移的應用程式名稱。從「已安裝程式」頁籤開始的搬移會把名稱存進紀錄；舊紀錄或手動輸入路徑的搬移，會用清單中同一資料夾的程式名稱，找不到時顯示資料夾名稱。

## 0.11.2 — 2026-12-18

- 「紀錄與還原」清單裡被欄寬截斷的內容（原路徑、新目錄、說明等任何一欄），滑鼠移到該格上會用提示框顯示完整文字，過長時自動換行。

## 0.11.1 — 2026-12-18

- 修正：按「修復圖示」找到的圖示，在「重新整理」後又變回通用圖示。原因是重新整理會重新讀取清單，而一般載入只做淺層搜尋。現在一般載入也使用同一套完整搜尋（只有前面的來源取不到圖示時才會往下找，所以不會變慢），修復的結果每次載入都會一致。

## 0.11.0 — 2026-12-18

- 「已安裝程式」工具列在「搬移這個程式…」右邊新增「修復圖示」按鈕：重新尋找沒有圖示、或只有 Windows 通用圖示（例如 msiexec.exe 的安裝程式圖示）的程式圖示。會更深入搜尋：程式資料夾的下一層、檔名和程式名稱相近的執行檔、App Paths 登錄項目、解除安裝程式本身的圖示；完成後在紀錄中說明找到幾個。
- 一般載入圖示的順序也改進：DisplayIcon 若指向 Windows 自己的檔案（所有 MSI 程式都會長得一樣），改優先用程式資料夾裡的執行檔，通用圖示只當最後手段。

## 0.10.5 — 2026-12-18

- 「已安裝程式」「紀錄與還原」與登錄檔檢視清單的欄位寬度會依視窗寬度按比例攤平，視窗放大時不再在右邊留一大片空白；視窗縮小時每欄仍保留最小寬度（不夠時出現橫向捲軸）。

## 0.10.4 — 2026-12-18

- 變更語言後，原本只提示「重新啟動後生效」，現在會詢問是否立刻關閉並重新啟動 AppRelo；選「是」就自動重新開啟。若有作業進行中則不重新啟動，只提醒稍後再做。

## 0.10.3 — 2026-12-18

- 視覺調整：三個頁籤前面加上圖示（已安裝程式＝方塊、搬移＝資料夾加箭頭、紀錄與還原＝時鐘），色帶加高，圖示與文字在頁籤內垂直置中；頁籤之間有細分隔線，目前頁籤是較亮的底色加底線，容易分辨。

## 0.10.2 — 2026-12-18

- 視覺調整：一般按鈕改成扁平白底、細灰框，滑鼠移上去變淺藍；不能按的按鈕底色與文字變淡，和可按的分得更清楚。磁碟卡片下方的「一鍵建立」按鈕也一併套用。

## 0.10.1 — 2026-12-18

- 視覺調整：標題列（Windows 11）改成和下方色帶同一個深藍灰色，色帶左邊是圖示與 AppRelo，右邊接三個頁籤（目前頁籤用底線標示，每個頁籤的底線顏色不同）；原本方框式頁籤標題移除。內容區改為淺灰底，紀錄框改白底。Windows 10 標題列維持系統預設。

## 0.10.0 — 2026-12-18

- 登錄檔路徑更新：搬移完成後（或之後在「紀錄與還原」按「更新登錄檔…」）可搜尋登錄檔中指向原路徑的設定，逐項檢視、勾選後才改成新路徑。
  - 搜尋範圍：`HKLM\SOFTWARE`（含 WOW6432Node）、`HKLM\SYSTEM\CurrentControlSet\Services`、`HKCU\Software`；只讀取，可隨時取消。
  - 型別感知：只處理字串、可擴充字串與多行字串，保留原本的值型別；二進位與數值不動（二進位含原路徑時只提示筆數）。
  - 不做全文取代：只替換「整段路徑」，且必須在路徑邊界（開頭或引號、空白、`=`、`,`、`;` 之後，結尾或 `\`、引號、`,`、`;` 之前），所以 `C:\Program Files\App` 不會誤改 `App2` 或 `App Suite`。同時辨識 `%ProgramFiles%` 等環境變數、8.3 短路徑、正斜線與 `\??\` 前綴寫法。
  - 分類顯示：解除安裝資訊、App Paths、開機啟動、檔案關聯為預設勾選；Windows 服務與其他設定預設不勾選。Windows Installer 的資料（`CurrentVersion\Installer`、`Classes\Installer`、SideBySide）一律不掃描。
  - 備份與還原：寫入前先把原內容存成 `.reg`（`%ProgramData%\AppRelo\registry\<編號>-before.reg`，可雙擊匯入）並記錄在 JSON；掃描後被改動過的值會跳過；寫入中途失敗會把已寫入的值還原。「還原登錄檔」只會還原仍是新內容的值，之後又被改動的不動；還原搬移時也會詢問是否一併還原登錄檔。
- 「已安裝程式」頁籤的「重新整理」與「搬移這個程式…」改成圖示按鈕，滑鼠移上去有說明。

## 0.9.0 — 2026-12-18

- 目的磁碟消失提醒：啟動時，以及磁碟增減（例如拔掉 USB 硬碟）時，自動檢查所有「已搬移」的紀錄；目的磁碟不在的紀錄在歷史頁以橘色標示「目的磁碟不在」，「紀錄與還原」頁籤顯示 ⚠ 與筆數，日誌寫一行說明；磁碟接回後自動恢復。只檢查磁碟區是否存在，資料夾被刪除不會誤報成磁碟消失。
- 外接磁碟警告：查詢磁碟所在的儲存匯流排（USB、IEEE 1394、記憶卡），即使 Windows 把它歸類為「固定磁碟」也能辨識。這類磁碟的卡片顯示琥珀色與「[外接]」標記，提示拔除後搬過去的程式會無法使用；搬移前的確認視窗會加註警告；自動對映不會選它當目的地。只警告、不禁止，仍可手動選擇。

## 0.8.6 — 2026-12-18

- 光碟機與卸除式磁碟也會列在磁碟卡片上（不讓使用者覺得磁碟機消失），但一律顯示琥珀色，不能建立 Program Files 預設目錄（按鈕變灰，顯示「不可作為搬移目的地」），也不會被自動對映選為目的地；手動選為目的地仍會被檢查擋下（只接受本機固定磁碟）。沒放光碟的光碟機顯示「沒有光碟」。

## 0.8.5 — 2026-12-18

- 磁碟卡片區加上高度上限：最多顯示兩列，磁碟更多時（Windows 最多 26 個代號）區塊內出現垂直捲軸，頁籤與日誌的空間不再被擠掉。磁碟少時外觀不變。

## 0.8.4 — 2026-12-18

- 配色：三個頁籤各有自己的顏色（已安裝程式藍、搬移紫、紀錄與還原橘），選取的頁籤整塊填色、白色粗體字；主要動作按鈕（搬移這個程式、開始搬移）為藍底白字，刪除類按鈕為紅字。
- 修正視窗上方磁碟卡片與頁籤之間多出一大塊空白。

## 0.8.3 — 2026-12-18

- 三個頁籤（已安裝程式／搬移／紀錄與還原）的標籤改成平均分攤整個視窗寬度，並加高，視窗縮放時會跟著調整。

## 0.8.2 — 2026-12-18

- 修正搬移與還原時，進度回報在背景執行緒更新畫面（在除錯器下會丟出「跨執行緒作業無效」例外）的問題：進度回報器改在 UI 執行緒建立，讓更新回到 UI 執行緒。

## 0.8.1 — 2026-12-18

- 修正磁碟卡片下「一鍵建立」按鈕的跑版：按鈕文字縮短，並依文字（任何語言）自動調整按鈕高度，不再被截掉。

## 0.8.0 — 2026-12-18

- 新增日文介面：「語言」選單多了「日本語」，「自動」在日文版 Windows 上也會選日文。日文放在 `src\Core\Strings.Ja.cs`，單元測試檢查每個字串都有日文、參數與換行一致。內部改用 `Language` 列舉管理語言。

## 0.7.1 — 2026-12-18

- 「建立 Program Files 資料夾」的確認視窗改成自訂視窗：路徑獨立顯示、好處以條列排版（對齊縮排），按鈕為「繼續／取消」，不再有系統訊息框的斷行參差。

## 0.7.0 — 2026-12-18

- 「一鍵建立 Program Files 資料夾」按下後會先跳出確認視窗，說明好處，可選擇繼續或取消。
- 從「已安裝程式」搬移時，若程式直接位於 Windows 的 `Program Files` 或 `Program Files (x86)` 底下，且 C 槽以外恰好有一個磁碟有同名資料夾，會自動把目的地對應成 `<磁碟>\<同名資料夾>\<程式資料夾>`，不必再手動選；仍須按「開始搬移」並確認。
- 安裝在其他位置的程式、有多個磁碟符合、或目的地已存在時，仍由你選擇；選擇視窗會預設從其他磁碟的 `Program Files` 開始。

## 0.6.0 — 2026-12-18

- 視窗上方 Windows 系統碟以外的磁碟卡片下新增「一鍵建立 Program Files 資料夾」按鈕：在該磁碟根目錄建立 `Program Files` 與 `Program Files (x86)`（已存在的不動，同名檔案不覆蓋）；兩個都存在時按鈕變灰。Windows 系統碟不顯示。

## 0.5.0 — 2026-12-18

- 新增英文介面：視窗右上角的「語言」可選「自動／繁體中文／English」，下次啟動生效；「自動」依 Windows 顯示語言（中文系統用繁體中文，其他用英文）。所有畫面、訊息、紀錄文字都可翻譯，英文放在 `src\Core\Strings.En.cs`，原始碼中的中文字串一律經 `Loc.T` / `Loc.F`；單元測試檢查每個字串都有英文、版面參數一致、沒有遺漏的中文。
- 搬移進度的「不可取消階段」改用明確旗標判斷，不再比對中文階段名稱。

## 0.4.0 — 2026-12-18

- 連結改為指向磁碟區（`\\?\Volume{GUID}\…`）而不是磁碟代號，磁碟代號被重新分配後連結仍然有效；紀錄新增 `TargetLinkPath`，「紀錄與還原」顯示新目錄目前的磁碟代號路徑。舊版（0.4.0 以前）建立的連結可在「紀錄與還原」按「升級連結」改成磁碟區連結（只換連結，不動資料）；升級中斷也能用「處理中斷」處理。
- 搬移完成後會請使用者先開啟程式確認正常，再詢問是否直接刪除備份（預設「否」，仍可之後到「紀錄與還原」刪除）。
- 驗證加強：「逐檔比對內容（SHA-256）」預設勾選並記住選擇（來源與副本同時讀取以加快速度）；比對結構時也檢查檔案修改時間（容許 2 秒）與唯讀／隱藏／系統屬性。
- 檔案使用檢查不再限制前 5,000 個檔案，改為分組檢查全部檔案，也可以取消。
- 權限（ACL）無法複製時不再只記警告：搬移與「從新目錄複製回來」的還原都會列出項目並詢問，預設取消（原目錄不受影響）。
- 紀錄檔改為寫入並強制刷新到磁碟（write-through + flush）後才取代舊檔。
- 版本號只寫在 `AppRelo.csproj` 的 `<Version>`（組件、檔案版本由它推導）；`app.manifest` 不再帶產品版本；單元測試檢查 CHANGELOG 最新版本與專案版本一致。
- 單元測試擴充（含完整搬移、還原、刪除備份、升級連結、佔用檢查流程）。

## 0.3.1 — 2026-12-18

- 新增 xUnit 單元測試專案 `tests\AppRelo.Tests`（PathGuard、LinkPaths、TreeScanner/Verifier/Copier、SafeDelete、RecoveryService.PlanInterrupted）。`Journal` 可指定資料夾（內部建構子），行為不變。

## 0.3.0 — 2026-12-18

- 視窗位置與大小、是否最大化、「只顯示可搬移的」、已安裝程式清單的排序欄位與方向、清單檢視方式，關閉後再開會還原（存於 `%ProgramData%\AppRelo\settings.json`；位置在所有螢幕之外時改回置中）。
- 新增程式圖示（藍底白色 C，橘色箭頭指向另一顆磁碟），套用在執行檔、視窗與工作列；`tools\make-icon.ps1` 可重新產生 `assets\AppRelo.ico`。
- 頁籤上方新增磁碟容量列：每個本機磁碟一張卡片（硬碟圖示、容量條、剩餘／總容量），每 2 秒更新。剩餘低於 10% 為紅色、低於 20% 為琥珀色，其餘綠色；搬移後空間回升就會恢復綠色。

## 0.2.1 — 2026-12-17

- 已安裝程式清單可點擊欄位標題排序；預估大小採數值排序，標題顯示排序方向。

## 0.2.0 — 2026-12-17

- Warns when an install path appears to end in a version-specific directory, since future updates may create a new folder on the original volume; checks the app list and manual move confirmation.
- Installed programs tab (first tab): reads the registry's uninstall keys (read only) and lists programs with icons, status, size, publisher, version and install folder; search, large-icon view and a movable-only filter. Picking a program fills in the source and asks for the destination; protected, missing, already-moved and location-less programs cannot be picked, and shared or guessed folders are flagged.
- History tab with rollback (from backup or from the new location), backup deletion, new-location cleanup, link check and interrupted-operation recovery.
- Journal moved to `%ProgramData%\AppRelo\operations.json` with per-phase status; 0.1 records are imported once. Daily log files in `%ProgramData%\AppRelo\logs`.
- Background copy with progress bar and cancellation; partial copies are removed on failure or cancel.
- Copies keep attributes, alternate data streams, creation/last-write times and permissions; empty folders and internal junctions/symlinks are preserved without following them; long paths supported.
- Verification covers folders and link targets; optional SHA-256 content check.
- Protected-path policy: Windows, ProgramData, user profiles, Program Files roots and Windows components, WindowsApps, `$` folders and other system folders; refuses already-linked sources and same-volume moves.
- Detects programs holding the folder's files open before moving or restoring.
- Junctions are created natively instead of through `cmd /c mklink`, which broke on paths with spaces.
- Single instance, version shown in the title, per-monitor DPI.
- The new folder and the rollback's temporary folder are created exclusively (creation fails if the path already exists), and their NTFS identity is journaled. Automatic cleanup, interrupted-operation recovery and "delete new-location copy" only delete a folder whose identity still matches, so a folder created by another program at the same path is never removed.

## 0.1.0

- Initial guarded folder mover.
