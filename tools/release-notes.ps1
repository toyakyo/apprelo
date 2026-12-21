# Writes the Markdown body of a GitHub release: the CHANGELOG entries since the previous release,
# the requirements, and the SHA-256 of each asset. Used by .github/workflows/release.yml.
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$Previous = '',
    [Parameter(Mandatory)][string[]]$Assets,
    [Parameter(Mandatory)][string]$OutFile
)
$ErrorActionPreference = 'Stop'

$changes = [System.Collections.Generic.List[string]]::new()
$take = $false
foreach ($line in Get-Content (Join-Path $PSScriptRoot '..\CHANGELOG.md') -Encoding utf8) {
    if ($line -match '^## (\d+\.\d+\.\d+)') {
        $entry = [version]$Matches[1]
        # Without a previous release only this version's entry is used.
        $take = $entry -le [version]$Version -and ($(if ($Previous) { $entry -gt [version]$Previous } else { $entry -eq [version]$Version }))
        if ($take) { $changes.Add("#### $($Matches[1])") }
        continue
    }
    if ($take -and $line.Trim()) { $changes.Add($line) }
}
if ($changes.Count -eq 0) { throw "CHANGELOG.md has no entry for $Version" }

$body = [System.Collections.Generic.List[string]]::new()
$body.Add("把已安裝的應用程式資料夾搬到另一顆 NTFS 磁碟，並在原路徑留下 Junction／符號連結，程式照常可用。介面有繁體中文、English、日本語。")
$body.Add("")
$body.Add("### 下載哪一個")
$body.Add("- **self-contained**：解壓縮後直接執行 ``AppRelo.exe``，不需另外安裝任何東西。")
$body.Add("- **needs-dotnet10**：檔案很小，需要先安裝 [.NET 10 Desktop Runtime（x64）](https://dotnet.microsoft.com/download/dotnet/10.0)。")
$body.Add("")
$body.Add("### 使用須知")
$body.Add("- Windows 10／11（x64），需要系統管理員權限。目前沒有程式碼簽章，Windows SmartScreen 可能會顯示警告。")
$body.Add("- 搬移前請先關閉目標程式；若程式有官方的搬移或重新安裝功能，請優先使用。")
$body.Add("- 遇到問題歡迎到 [Issues](https://github.com/toyakyo/apprelo/issues) 回報。")
$body.Add("")
$body.Add("### 更新內容")
$body.AddRange($changes)
$body.Add("")
$body.Add("### SHA-256")
foreach ($asset in $Assets) {
    $body.Add("``$(Split-Path $asset -Leaf)``")
    $body.Add("``$((Get-FileHash $asset -Algorithm SHA256).Hash)``")
    $body.Add("")
}
Set-Content -Path $OutFile -Value $body -Encoding utf8
