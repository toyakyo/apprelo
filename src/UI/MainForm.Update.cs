using System.Diagnostics;
using AppRelo.Core;

namespace AppRelo.UI;

/// <summary>The 更新 tab: shows the running version, looks for a newer GitHub release, and opens its page. Nothing is downloaded or installed.</summary>
internal sealed partial class MainForm
{
    private readonly TabPage updatePage = new(Loc.T("更新"));
    private readonly UpdateChecker updateChecker = new();
    private readonly CheckBox checkOnStart = new() { AutoSize = true, Text = Loc.T("程式開啟時檢查更新（每天最多一次）") };
    private readonly Button checkUpdateButton = new() { Text = Loc.T("檢查更新"), AutoSize = true };
    private readonly Button openReleaseButton = new() { Text = Loc.T("開啟下載頁面"), AutoSize = true, Enabled = false };
    private readonly Label updateStatus = new() { AutoSize = true, MaximumSize = new Size(900, 0), Font = new Font("Microsoft JhengHei UI", 11F, FontStyle.Bold) };
    private readonly Label updateDetail = new() { AutoSize = true, MaximumSize = new Size(900, 0), ForeColor = SystemColors.GrayText };
    private readonly TextBox releaseNotes = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Theme.Pick(Color.White, SystemColors.Window) };
    private string releasePage = UpdateChecker.ReleasesPage;
    private bool checkingUpdate;
    private int updatePageIndex => tabs.TabPages.IndexOf(updatePage);

    private Control BuildUpdatePage()
    {
        checkOnStart.Checked = settings.CheckUpdatesOnStart;
        checkOnStart.CheckedChanged += (_, _) => { settings.CheckUpdatesOnStart = checkOnStart.Checked; settings.Save(); };
        checkUpdateButton.Click += async (_, _) => await CheckForUpdateAsync(manual: true);
        openReleaseButton.Click += (_, _) => OpenReleasePage();
        updateStatus.Text = Loc.F("目前版本：{0}", AppInfo.Version);
        ShowLastCheck();

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 10, 0, 6) };
        buttons.Controls.AddRange([checkUpdateButton, openReleaseButton]);
        var notesLabel = new Label { Text = Loc.T("最新版本的更新說明"), AutoSize = true, Margin = new Padding(0, 12, 0, 4) };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12), ColumnCount = 1, RowCount = 6 };
        for (int i = 0; i < 5; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(updateStatus, 0, 0);
        layout.Controls.Add(updateDetail, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        layout.Controls.Add(checkOnStart, 0, 3);
        layout.Controls.Add(notesLabel, 0, 4);
        layout.Controls.Add(releaseNotes, 0, 5);
        return layout;
    }

    private void ShowLastCheck()
        => updateDetail.Text = settings.LastUpdateCheck is { } last
            ? Loc.F("上次檢查：{0}", last.LocalDateTime.ToString("yyyy-MM-dd HH:mm"))
            : Loc.T("尚未檢查過。");

    /// <summary>At start-up: a quiet background check when it is enabled and none was made in the last day.</summary>
    private async Task CheckForUpdateOnStartAsync()
    {
        if (!settings.CheckUpdatesOnStart) return;
        if (settings.LastUpdateCheck is { } last && DateTimeOffset.Now - last < TimeSpan.FromHours(20)) return;
        await CheckForUpdateAsync(manual: false);
    }

    private async Task CheckForUpdateAsync(bool manual)
    {
        if (checkingUpdate) return;
        checkingUpdate = true;
        checkUpdateButton.Enabled = false;
        if (manual) { updateStatus.Text = Loc.T("正在檢查更新…"); updateDetail.Text = ""; }
        try
        {
            var result = await updateChecker.CheckAsync(AppInfo.Version, CancellationToken.None);
            if (result.Status != UpdateStatus.Failed) { settings.LastUpdateCheck = DateTimeOffset.Now; settings.Save(); }
            ApplyUpdateResult(result, manual);
        }
        finally
        {
            checkingUpdate = false;
            checkUpdateButton.Enabled = true;
        }
    }

    private void ApplyUpdateResult(UpdateResult result, bool manual)
    {
        bool newer = result.Status == UpdateStatus.Newer;
        header.SetBadge(updatePageIndex, newer);
        openReleaseButton.Enabled = result.Release is not null;
        if (result.Release is { } release)
        {
            releasePage = release.PageUrl;
            releaseNotes.Text = (release.Notes.Length > 0 ? release.Notes : Loc.T("（這個版本沒有附更新說明。）")).Replace("\r\n", "\n").Replace("\n", "\r\n");
        }

        switch (result.Status)
        {
            case UpdateStatus.Newer:
                updateStatus.Text = Loc.F("有新版本：{0}（目前 {1}）", result.Release!.Version, AppInfo.Version);
                updateStatus.ForeColor = Theme.Pick(Color.FromArgb(30, 130, 76), SystemColors.ControlText);
                ShowLastCheck();
                Log(Loc.F("有新版本 {0} 可以下載，請到「更新」頁籤查看。", result.Release.Version));
                break;
            case UpdateStatus.UpToDate:
                updateStatus.Text = Loc.F("已是最新版本（{0}）", AppInfo.Version);
                updateStatus.ForeColor = SystemColors.ControlText;
                ShowLastCheck();
                break;
            case UpdateStatus.NoRelease:
                updateStatus.Text = Loc.F("目前版本：{0}", AppInfo.Version);
                updateDetail.Text = Loc.T("找不到已發佈的新版本。");
                break;
            default:
                if (manual)
                {
                    updateStatus.Text = Loc.T("無法檢查更新");
                    updateStatus.ForeColor = Theme.Pick(Color.Firebrick, SystemColors.ControlText);
                    updateDetail.Text = result.Error;
                }
                else Log(Loc.F("啟動時檢查更新失敗：{0}", result.Error));
                break;
        }
    }

    private void OpenReleasePage()
    {
        if (!UpdateChecker.IsTrustedPage(releasePage)) releasePage = UpdateChecker.ReleasesPage;
        try { Process.Start(new ProcessStartInfo(releasePage) { UseShellExecute = true }); }
        catch (Exception ex) { Warn(Loc.T("無法開啟網頁"), ex.Message + "\r\n\r\n" + releasePage); }
    }
}
