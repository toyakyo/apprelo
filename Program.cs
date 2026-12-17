using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;

namespace AppRelo;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

internal sealed class MainForm : Form
{
    private readonly TextBox source = new() { Width = 510 };
    private readonly TextBox destination = new() { Width = 510 };
    private readonly ComboBox linkType = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
    private readonly Button migrate = new() { Text = "開始搬移", AutoSize = true };
    private readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };

    public MainForm()
    {
        Text = "AppRelo — 應用程式目錄搬移助手";
        Width = 850; Height = 520; MinimumSize = new Size(760, 430);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 3, RowCount = 6 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.Controls.Add(new Label { Text = "原始目錄", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        grid.Controls.Add(source, 1, 0); grid.Controls.Add(Browse(source), 2, 0);
        grid.Controls.Add(new Label { Text = "新目錄", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        grid.Controls.Add(destination, 1, 1); grid.Controls.Add(Browse(destination), 2, 1);
        grid.Controls.Add(new Label { Text = "連結方式", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        linkType.Items.AddRange(["Junction（建議）", "目錄 symbolic link"]); linkType.SelectedIndex = 0; grid.Controls.Add(linkType, 1, 2);
        var hint = new Label { Text = "執行前請關閉目標應用程式。建議先用該應用程式的官方搬移/重新安裝功能。此工具不修改登錄檔。", AutoSize = true, ForeColor = Color.DarkSlateGray };
        grid.Controls.Add(hint, 0, 3); grid.SetColumnSpan(hint, 3);
        migrate.Click += async (_, _) => await MigrateAsync(); grid.Controls.Add(migrate, 1, 4);
        grid.Controls.Add(log, 0, 5); grid.SetColumnSpan(log, 3);
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize)); grid.RowStyles.Add(new RowStyle(SizeType.AutoSize)); grid.RowStyles.Add(new RowStyle(SizeType.AutoSize)); grid.RowStyles.Add(new RowStyle(SizeType.AutoSize)); grid.RowStyles.Add(new RowStyle(SizeType.AutoSize)); grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(grid);
        Log("AppRelo 初始版本：手動搬移單一應用程式目錄並建立連結。需以系統管理員身分執行。\r\n登錄檔修正功能尚未實作，請使用應用程式原廠修復/搬移程序。");
    }

    private Button Browse(TextBox target)
    {
        var button = new Button { Text = "瀏覽…", AutoSize = true };
        button.Click += (_, _) => { using var dialog = new FolderBrowserDialog { SelectedPath = target.Text }; if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.SelectedPath; };
        return button;
    }
    private void Log(string message) => log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\r\n");

    private async Task MigrateAsync()
    {
        if (!IsAdministrator()) { MessageBox.Show("請以系統管理員身分重新啟動 AppRelo。", "需要提高權限"); return; }
        string from, to;
        try { from = Path.GetFullPath(source.Text.Trim()); to = Path.GetFullPath(destination.Text.Trim()); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "路徑無效"); return; }
        if (!Directory.Exists(from) || Directory.Exists(to) || File.Exists(to) || from.Equals(to, StringComparison.OrdinalIgnoreCase)) { MessageBox.Show("請確認來源存在，且目的地尚不存在。", "路徑無效"); return; }
        string fromRoot = Path.GetPathRoot(from)!;
        if (from.TrimEnd(Path.DirectorySeparatorChar).Equals(fromRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) || to.StartsWith(from.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        { MessageBox.Show("不允許搬移磁碟根目錄，或把目的地放在來源目錄內。", "拒絕操作"); return; }
        var drive = new DriveInfo(Path.GetPathRoot(to)!);
        if (!drive.IsReady || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase)) { MessageBox.Show("目的磁碟必須是可用的 NTFS 磁碟。", "不支援的磁碟"); return; }
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd(Path.DirectorySeparatorChar);
        if (from.Equals(windows, StringComparison.OrdinalIgnoreCase) || from.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { MessageBox.Show("Windows 系統目錄不支援搬移。", "拒絕操作"); return; }
        long bytes;
        try { bytes = DirectorySize(from); } catch (Exception ex) { MessageBox.Show(ex.Message, "無法讀取來源"); return; }
        if (drive.AvailableFreeSpace < bytes) { MessageBox.Show("目的磁碟可用空間不足。", "空間不足"); return; }
        var confirm = MessageBox.Show($"即將複製 {from}\r\n到 {to}\r\n\r\n確認後會先完整複製與比對檔案，再將原目錄改名為備份，最後建立連結。原始備份會保留。\r\n\r\n請先關閉此應用程式。繼續？", "確認搬移", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;
        migrate.Enabled = false;
        string backup = from + ".apprelo-backup-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        try
        {
            Log($"複製 {bytes:N0} bytes…");
            await Task.Run(() => CopyTree(from, to));
            Log("檔案數量與大小驗證中…");
            if (!Equivalent(from, to)) throw new IOException("來源與副本的檔案清單或大小不一致；來源保持原樣，請檢查並刪除不完整目的目錄後重試。");
            Directory.Move(from, backup);
            try { CreateLink(from, to, linkType.SelectedIndex == 0); }
            catch { Directory.Move(backup, from); throw; }
            string journal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppRelo", "operations.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
            File.AppendAllText(journal, JsonSerializer.Serialize(new { at = DateTimeOffset.Now, source = from, target = to, backup, link = linkType.Text }) + Environment.NewLine);
            Log($"完成。原始資料備份保留於：{backup}");
        }
        catch (Exception ex) { Log("失敗：" + ex.Message); MessageBox.Show(ex.Message, "搬移失敗"); }
        finally { migrate.Enabled = true; }
    }

    private static bool IsAdministrator() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    private static long DirectorySize(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
    private static IEnumerable<string> RelativeFiles(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f));
    private static bool Equivalent(string a, string b) { var aa = RelativeFiles(a).Order().ToArray(); var bb = RelativeFiles(b).Order().ToArray(); return aa.SequenceEqual(bb, StringComparer.OrdinalIgnoreCase) && aa.All(x => new FileInfo(Path.Combine(a, x)).Length == new FileInfo(Path.Combine(b, x)).Length); }
    private static void CopyTree(string source, string target) { Directory.CreateDirectory(target); foreach (var d in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, d))); foreach (var f in RelativeFiles(source)) { var to = Path.Combine(target, f); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(Path.Combine(source, f), to); } }
    private static void CreateLink(string link, string target, bool junction)
    {
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        start.ArgumentList.Add("/d"); start.ArgumentList.Add("/c"); start.ArgumentList.Add("mklink"); start.ArgumentList.Add(junction ? "/J" : "/D"); start.ArgumentList.Add(link); start.ArgumentList.Add(target);
        using var p = Process.Start(start)!; string err = p.StandardError.ReadToEnd(); string output = p.StandardOutput.ReadToEnd(); p.WaitForExit(); if (p.ExitCode != 0) throw new IOException($"建立連結失敗：{err} {output}");
    }
}
