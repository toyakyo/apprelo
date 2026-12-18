using AppRelo.Core;

namespace AppRelo.Tests;

internal sealed class SyncProgress<T>(Action<T>? onReport = null) : IProgress<T>
{
    public List<T> Items { get; } = [];
    public void Report(T value) { Items.Add(value); onReport?.Invoke(value); }
}

/// <summary>
/// The whole move / rollback / cleanup cycle on real folders. AppRelo's own volume checks are done by the UI, so the
/// service itself can be exercised with source and target on the same drive.
/// </summary>
public sealed class MigrationFlowTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    private readonly Journal journal;
    private readonly MigrationService migration;
    private readonly RecoveryService recovery;
    private readonly List<string> log = [];

    public MigrationFlowTests()
    {
        journal = sandbox.NewJournal();
        migration = new MigrationService(journal, log.Add);
        recovery = new RecoveryService(journal, log.Add);
    }

    public void Dispose() => sandbox.Dispose();

    private string Source => sandbox.Path_("App");
    private string Target => sandbox.Path_("Moved", "App");

    private void MakeSource()
    {
        sandbox.File_(@"App\app.exe", "binary");
        sandbox.File_(@"App\data\settings.ini", "a=1");
        sandbox.Dir("App", "data", "empty");
    }

    private OperationRecord Move(bool verifyContent = true, LinkKind link = LinkKind.Junction, Func<CopyReport, bool>? acl = null)
        => migration.Run(new MigrationRequest(Source, Target, link, verifyContent, null, acl), new SyncProgress<ProgressInfo>(), CancellationToken.None);

    [Fact]
    public void A_move_copies_verifies_swaps_and_links_by_volume()
    {
        MakeSource();
        bool beforeSwitchCalled = false;

        var record = migration.Run(new MigrationRequest(Source, Target, LinkKind.Junction, true, () => beforeSwitchCalled = true),
            new SyncProgress<ProgressInfo>(), CancellationToken.None);

        Assert.True(beforeSwitchCalled);
        Assert.Equal(OperationStatus.Completed, record.Status);
        Assert.Equal("Done", record.Phase);
        Assert.StartsWith(@"\\?\Volume{", record.TargetLinkPath);
        Assert.Equal(LinkHealth.Ok, RecoveryService.Inspect(record));
        Assert.StartsWith("Volume{", LinkPaths.ReadDirectoryLink(Source)!, StringComparison.OrdinalIgnoreCase);
        // the program still finds its files through the original path
        Assert.Equal("binary", File.ReadAllText(Path.Combine(Source, "app.exe")));
        Assert.Equal("a=1", File.ReadAllText(Path.Combine(Target, "data", "settings.ini")));
        Assert.True(Directory.Exists(Path.Combine(Target, "data", "empty")));
        Assert.True(RecoveryService.BackupAvailable(record));
        Assert.Equal(2, record.FileCount);
        Assert.NotNull(record.TargetId);
    }

    [Fact]
    public void The_link_still_resolves_when_the_recorded_drive_path_is_stale()
    {
        MakeSource();
        var record = Move();

        // Simulates a drive-letter change: the text we remembered no longer points anywhere, the volume path still does.
        record.Target = @"Q:\no-longer-here\App";

        Assert.Equal(LinkHealth.Ok, RecoveryService.Inspect(record));
        Assert.NotEqual(record.Target, record.CurrentTarget);
        Assert.True(LinkPaths.SamePath(Target, record.CurrentTarget));
    }

    [Fact]
    public void A_symbolic_link_move_is_not_tested_here_but_junction_content_check_catches_corruption()
    {
        // A copy that differs in content must be rejected by the default SHA-256 check; the move then leaves the source alone.
        MakeSource();
        var sneaky = new List<string>();
        var service = new MigrationService(journal, sneaky.Add);
        // Corrupt the target as soon as copying finishes (the first "驗證" stage report), before verification reads it.
        var progress = new SyncProgress<ProgressInfo>(p =>
        {
            if (p.Stage.Contains("比對檔案清單") && File.Exists(Path.Combine(Target, "app.exe")))
                File.WriteAllText(Path.Combine(Target, "app.exe"), "BINARY"); // same size, different bytes
        });

        var ex = Assert.Throws<IOException>(() => service.Run(
            new MigrationRequest(Source, Target, LinkKind.Junction, true, null), progress, CancellationToken.None));

        Assert.Contains("不一致", ex.Message);
        Assert.False(Directory.Exists(Target));
        Assert.True(File.Exists(Path.Combine(Source, "app.exe")));
        Assert.Null(LinkPaths.ReadDirectoryLink(Source));
        Assert.Equal(OperationStatus.Failed, journal.Operations.Single().Status);
    }

    [Fact]
    public void An_existing_target_stops_the_move_without_touching_anything()
    {
        MakeSource();
        sandbox.File_(@"Moved\App\theirs.txt", "keep");
        Assert.Throws<IOException>(() => Move());
        Assert.True(File.Exists(Path.Combine(Target, "theirs.txt")));
        Assert.True(File.Exists(Path.Combine(Source, "app.exe")));
        Assert.Empty(journal.Operations);
    }

    [Fact]
    public void A_cancelled_move_leaves_the_source_untouched_and_no_copy_behind()
    {
        MakeSource();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            migration.Run(new MigrationRequest(Source, Target, LinkKind.Junction, true, null), new SyncProgress<ProgressInfo>(), cts.Token));
        Assert.True(File.Exists(Path.Combine(Source, "app.exe")));
        Assert.False(Directory.Exists(Target));
    }

    [Fact]
    public void Rollback_from_backup_puts_the_original_back_and_keeps_the_new_folder()
    {
        MakeSource();
        var record = Move();

        recovery.Rollback(record, RollbackMode.FromBackup, new SyncProgress<ProgressInfo>(), CancellationToken.None);

        Assert.Equal(OperationStatus.RolledBack, record.Status);
        Assert.Equal(LinkHealth.NotALink, RecoveryService.Inspect(record));
        Assert.True(File.Exists(Path.Combine(Source, "app.exe")));
        Assert.False(Directory.Exists(record.Backup));
        Assert.True(Directory.Exists(Target));

        recovery.DeleteTarget(record);
        Assert.False(Directory.Exists(Target));
        Assert.True(record.TargetDeleted);
        Assert.True(File.Exists(Path.Combine(Source, "app.exe")));
    }

    [Fact]
    public void Rollback_from_the_new_folder_keeps_changes_made_after_the_move_and_the_backup()
    {
        MakeSource();
        var record = Move();
        File.WriteAllText(Path.Combine(Source, "data", "settings.ini"), "a=2"); // written through the link

        recovery.Rollback(record, RollbackMode.FromTarget, new SyncProgress<ProgressInfo>(), CancellationToken.None);

        Assert.Equal(OperationStatus.RolledBack, record.Status);
        Assert.Equal(LinkHealth.NotALink, RecoveryService.Inspect(record));
        Assert.Equal("a=2", File.ReadAllText(Path.Combine(Source, "data", "settings.ini")));
        Assert.True(Directory.Exists(record.Backup));
        Assert.Empty(Directory.GetDirectories(sandbox.Root, "*.apprelo-restore-*"));
    }

    [Fact]
    public void Deleting_the_backup_frees_it_and_is_refused_when_the_link_is_unhealthy()
    {
        MakeSource();
        var record = Move();

        // break the link: remove the target out from under it
        var broken = new OperationRecord { Source = record.Source, Target = record.Target, TargetLinkPath = record.TargetLinkPath, Backup = record.Backup, Status = OperationStatus.Completed };
        SafeDelete.Tree(Target);
        Assert.Throws<InvalidOperationException>(() => recovery.DeleteBackup(broken));
        Assert.True(Directory.Exists(record.Backup));

        Directory.CreateDirectory(Target);
        recovery.DeleteBackup(record);
        Assert.False(Directory.Exists(record.Backup));
        Assert.True(record.BackupDeleted);
    }

    [Fact]
    public void An_old_style_drive_letter_link_can_be_upgraded_to_a_volume_link()
    {
        // a link as 0.2/0.3 made it: junction by drive path, no TargetLinkPath in the record
        sandbox.File_(@"Moved\App\f.txt", "data");
        var record = new OperationRecord { Source = Source, Target = Target, Backup = Source + ".apprelo-backup-1", Status = OperationStatus.Completed, Phase = "Done" };
        Directory.CreateDirectory(record.Backup);
        Native.CreateJunction(Source, Target);
        journal.Add(record);

        Assert.True(RecoveryService.CanUpgradeLink(record));
        recovery.UpgradeLink(record);

        Assert.Equal(OperationStatus.Completed, record.Status);
        Assert.StartsWith(@"\\?\Volume{", record.TargetLinkPath);
        Assert.StartsWith("Volume{", LinkPaths.ReadDirectoryLink(Source)!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("data", File.ReadAllText(Path.Combine(Source, "f.txt")));
        Assert.Equal(LinkHealth.Ok, RecoveryService.Inspect(record));
        Assert.False(RecoveryService.CanUpgradeLink(record)); // nothing left to upgrade
    }

    [Fact]
    public void A_link_that_is_already_by_volume_or_unhealthy_is_not_offered_an_upgrade()
    {
        MakeSource();
        var record = Move();
        Assert.False(RecoveryService.CanUpgradeLink(record));
        Assert.Throws<InvalidOperationException>(() => recovery.UpgradeLink(record));
    }

    [Fact]
    public void Interrupted_link_upgrade_is_settled_by_rebuilding_the_link()
    {
        sandbox.File_(@"Moved\App\f.txt", "data");
        var record = new OperationRecord
        {
            Source = Source, Target = Target, TargetLinkPath = Native.GetVolumeTargetPath(Target)!,
            Backup = Source + ".apprelo-backup-1", Status = OperationStatus.Interrupted, Phase = "Relinking",
        };
        journal.Add(record); // crash happened after the old link was removed: Source does not exist

        var plan = recovery.PlanInterrupted(record);
        Assert.NotNull(plan.Execute);
        plan.Execute!(log.Add);

        Assert.Equal(OperationStatus.Completed, record.Status);
        Assert.Equal("data", File.ReadAllText(Path.Combine(Source, "f.txt")));

        // and when the new link was already in place, only the record needs fixing
        record.Status = OperationStatus.Interrupted; record.Phase = "Relinking";
        var again = recovery.PlanInterrupted(record);
        again.Execute!(log.Add);
        Assert.Equal(OperationStatus.Completed, record.Status);
    }

    [Fact]
    public void The_journal_round_trips_through_disk()
    {
        MakeSource();
        var record = Move();

        var reloaded = new Journal(Path.GetDirectoryName(journal.FilePath)!);
        reloaded.Load(_ => { });

        var again = reloaded.Operations.Single(o => o.Id == record.Id);
        Assert.Equal(record.TargetLinkPath, again.TargetLinkPath);
        Assert.Equal(record.TargetId, again.TargetId);
        Assert.Equal(OperationStatus.Completed, again.Status);
        Assert.False(File.Exists(journal.FilePath + ".tmp"));
    }

    [Fact]
    public void A_journal_entry_left_in_progress_by_a_crash_is_marked_interrupted_on_load()
    {
        var record = new OperationRecord { Source = Source, Target = Target, Status = OperationStatus.InProgress, Phase = "Swapping" };
        journal.Add(record);

        var reloaded = new Journal(Path.GetDirectoryName(journal.FilePath)!);
        reloaded.Load(_ => { });

        var again = reloaded.Operations.Single(o => o.Id == record.Id);
        Assert.Equal(OperationStatus.Interrupted, again.Status);
        Assert.Contains("切換連結", again.LastError);
    }
}

public sealed class LockCheckTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    [Fact]
    public void Free_files_report_no_processes()
    {
        string root = sandbox.Dir("root");
        sandbox.File_(@"root\a.txt");
        var manifest = TreeScanner.Scan(root, CancellationToken.None);
        var result = LockCheck.Find(manifest);
        Assert.NotNull(result);
        Assert.Empty(result!);
    }

    [Fact]
    public void A_file_held_open_is_found_even_among_thousands_of_files()
    {
        string root = sandbox.Dir("root");
        for (int i = 0; i < 5100; i++) File.WriteAllText(Path.Combine(root, $"file{i:D5}.dat"), "x");
        // sorts and classifies last under the old "programs first, 5000 files" rule
        string held = Path.Combine(root, "zzz-last.txt");
        File.WriteAllText(held, "x");
        using var open = new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var manifest = TreeScanner.Scan(root, CancellationToken.None);
        var result = LockCheck.Find(manifest);

        Assert.NotNull(result);
        Assert.Contains(result!, p => p.Pid == Environment.ProcessId);
    }

    [Fact]
    public void A_cancelled_check_throws_instead_of_reporting_unknown()
    {
        string root = sandbox.Dir("root");
        sandbox.File_(@"root\a.txt");
        var manifest = TreeScanner.Scan(root, CancellationToken.None);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => LockCheck.Find(manifest, cts.Token));
    }
}
