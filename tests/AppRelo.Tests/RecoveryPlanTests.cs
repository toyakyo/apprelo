using AppRelo.Core;

namespace AppRelo.Tests;

/// <summary>
/// RecoveryService.PlanInterrupted decides, from what is on disk, how to settle an operation a crash left half done.
/// Each test builds the on-disk state of one crash point and checks both the plan and what executing it does.
/// </summary>
public sealed class RecoveryPlanTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    private readonly Journal journal;
    private readonly RecoveryService service;
    private readonly List<string> messages = [];

    public RecoveryPlanTests()
    {
        journal = sandbox.NewJournal();
        service = new RecoveryService(journal, messages.Add);
    }

    public void Dispose() => sandbox.Dispose();

    private string Source => sandbox.Path_("app");
    private string Target => sandbox.Path_("moved");
    private string Backup => sandbox.Path_("app.apprelo-backup-20261218000000");
    private string Restore => sandbox.Path_("app.apprelo-restore-20261218000000");

    private OperationRecord Record(string phase)
    {
        var record = new OperationRecord
        {
            Source = Source,
            Target = Target,
            Backup = Backup,
            Status = OperationStatus.Interrupted,
            Phase = phase,
        };
        journal.Add(record);
        return record;
    }

    /// <summary>Creates a folder at <paramref name="path"/> with one file in it and returns its identity.</summary>
    private string? MakeFolder(string path, string file = "data.txt")
    {
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, file), "content");
        return Native.GetDirectoryId(path);
    }

    // ------------------------------------------------------------------ crash while copying or verifying

    [Fact]
    public void Source_untouched_and_partial_copy_ours_deletes_the_copy()
    {
        var record = Record("Copying");
        MakeFolder(Source);
        record.TargetId = MakeFolder(Target, "partial.bin");

        var plan = service.PlanInterrupted(record);

        Assert.NotNull(plan.Execute);
        Assert.Contains(Target, plan.Description);
        plan.Execute!(messages.Add);

        Assert.False(Directory.Exists(Target));
        Assert.True(File.Exists(Path.Combine(Source, "data.txt")));
        Assert.Equal(OperationStatus.Failed, record.Status);
        Assert.True(record.TargetDeleted);
    }

    [Fact]
    public void Source_untouched_and_target_not_provably_ours_keeps_the_target()
    {
        var record = Record("Verifying");
        MakeFolder(Source);
        MakeFolder(Target, "someone-elses.txt");
        record.TargetId = null; // identity was never recorded (crash right after creating the folder)

        var plan = service.PlanInterrupted(record);
        plan.Execute!(messages.Add);

        Assert.True(File.Exists(Path.Combine(Target, "someone-elses.txt")));
        Assert.Equal(OperationStatus.Failed, record.Status);
        Assert.False(record.TargetDeleted);
        Assert.Contains("無法確認", record.LastError);
    }

    [Fact]
    public void Source_untouched_and_target_replaced_by_another_folder_is_not_deleted()
    {
        var record = Record("Copying");
        MakeFolder(Source);
        MakeFolder(Target);
        record.TargetId = "DEADBEEF-0000000000000001"; // identity of a folder that no longer exists

        service.PlanInterrupted(record).Execute!(messages.Add);

        Assert.True(Directory.Exists(Target));
        Assert.False(record.TargetDeleted);
    }

    [Fact]
    public void Source_untouched_and_no_copy_left_is_simply_marked_failed()
    {
        var record = Record("Copying");
        MakeFolder(Source);

        var plan = service.PlanInterrupted(record);
        plan.Execute!(messages.Add);

        Assert.Equal(OperationStatus.Failed, record.Status);
        Assert.True(record.TargetDeleted);
        Assert.True(Directory.Exists(Source));
    }

    // ------------------------------------------------------------------ crash between rename and link

    [Fact]
    public void Source_renamed_to_backup_without_link_puts_the_original_back()
    {
        var record = Record("Swapping");
        MakeFolder(Backup, "original.txt");
        record.TargetId = MakeFolder(Target);

        var plan = service.PlanInterrupted(record);

        Assert.NotNull(plan.Execute);
        plan.Execute!(messages.Add);

        Assert.True(File.Exists(Path.Combine(Source, "original.txt")));
        Assert.False(Directory.Exists(Backup));
        Assert.False(Directory.Exists(Target));
        Assert.Equal(OperationStatus.Failed, record.Status);
        Assert.True(record.BackupDeleted);
        Assert.True(record.TargetDeleted);
    }

    [Fact]
    public void Source_renamed_to_backup_keeps_a_target_it_cannot_prove_is_ours()
    {
        var record = Record("Swapping");
        MakeFolder(Backup, "original.txt");
        MakeFolder(Target, "foreign.txt");
        record.TargetId = null;

        service.PlanInterrupted(record).Execute!(messages.Add);

        Assert.True(File.Exists(Path.Combine(Source, "original.txt")));
        Assert.True(File.Exists(Path.Combine(Target, "foreign.txt")));
        Assert.False(record.TargetDeleted);
    }

    // ------------------------------------------------------------------ crash after everything worked

    [Fact]
    public void Healthy_link_with_backup_present_means_the_move_actually_finished()
    {
        var record = Record("Swapping");
        MakeFolder(Backup);
        record.TargetId = MakeFolder(Target);
        Native.CreateJunction(Source, Target);

        var plan = service.PlanInterrupted(record);

        Assert.NotNull(plan.Execute);
        Assert.Contains("已完成", plan.Description);
        plan.Execute!(messages.Add);

        Assert.Equal(OperationStatus.Completed, record.Status);
        Assert.Equal("Done", record.Phase);
        Assert.Null(record.LastError);
        Assert.True(Directory.Exists(Backup));
        Assert.True(Directory.Exists(Target));
    }

    // ------------------------------------------------------------------ states it must not touch

    [Fact]
    public void Nothing_on_disk_is_unclear_and_has_no_action()
    {
        var record = Record("Swapping");
        var plan = service.PlanInterrupted(record);
        Assert.Null(plan.Execute);
        Assert.Contains("無法自動判斷", plan.Description);
    }

    [Fact]
    public void Plain_source_and_backup_both_present_is_unclear()
    {
        var record = Record("Swapping");
        MakeFolder(Source);
        MakeFolder(Backup);
        var plan = service.PlanInterrupted(record);
        Assert.Null(plan.Execute);
        Assert.Contains(Source, plan.Description);
        Assert.Contains(Backup, plan.Description);
    }

    [Fact]
    public void Link_pointing_elsewhere_is_unclear()
    {
        var record = Record("Swapping");
        MakeFolder(Backup);
        MakeFolder(Target);
        string other = sandbox.Dir("other");
        Native.CreateJunction(Source, other);
        Assert.Null(service.PlanInterrupted(record).Execute);
    }

    [Fact]
    public void Planning_alone_never_changes_the_disk_or_the_record()
    {
        var record = Record("Copying");
        MakeFolder(Source);
        record.TargetId = MakeFolder(Target);

        service.PlanInterrupted(record);

        Assert.True(Directory.Exists(Target));
        Assert.Equal(OperationStatus.Interrupted, record.Status);
    }

    // ------------------------------------------------------------------ interrupted rollbacks

    [Fact]
    public void Rollback_interrupted_before_the_switch_deletes_our_temporary_copy_and_reverts_to_completed()
    {
        var record = Record("RollbackCopying");
        record.TargetId = MakeFolder(Target);
        Native.CreateJunction(Source, Target);
        record.RestoreFrom = Restore;
        record.RestoreFromId = MakeFolder(Restore, "half-copied.bin");

        var plan = service.PlanInterrupted(record);
        Assert.NotNull(plan.Execute);
        plan.Execute!(messages.Add);

        Assert.False(Directory.Exists(Restore));
        Assert.True(Directory.Exists(Target));
        Assert.Equal(OperationStatus.Completed, record.Status);
        Assert.Equal("Done", record.Phase);
        Assert.Null(record.RestoreFrom);
    }

    [Fact]
    public void Rollback_temporary_folder_that_is_not_provably_ours_is_left_alone()
    {
        var record = Record("RollbackCopying");
        MakeFolder(Target);
        Native.CreateJunction(Source, Target);
        record.RestoreFrom = Restore;
        MakeFolder(Restore, "foreign.txt");
        record.RestoreFromId = null;

        var plan = service.PlanInterrupted(record);
        Assert.Contains("無法確認", plan.Description);
        plan.Execute!(messages.Add);

        Assert.True(File.Exists(Path.Combine(Restore, "foreign.txt")));
        Assert.Equal(OperationStatus.Completed, record.Status);
    }

    [Fact]
    public void Rollback_from_backup_interrupted_with_link_still_healthy_does_not_touch_the_backup()
    {
        var record = Record("RollbackSwitching");
        MakeFolder(Target);
        Native.CreateJunction(Source, Target);
        MakeFolder(Backup, "original.txt");
        record.RestoreFrom = Backup;

        service.PlanInterrupted(record).Execute!(messages.Add);

        Assert.True(File.Exists(Path.Combine(Backup, "original.txt")));
        Assert.Equal(OperationStatus.Completed, record.Status);
        Assert.False(record.BackupDeleted);
    }

    [Fact]
    public void Rollback_that_already_finished_is_marked_rolled_back()
    {
        var record = Record("RollbackSwitching");
        MakeFolder(Source, "restored.txt");
        MakeFolder(Target);
        record.RestoreFrom = Backup; // the backup was renamed onto the source, so it is gone

        var plan = service.PlanInterrupted(record);
        Assert.NotNull(plan.Execute);
        plan.Execute!(messages.Add);

        Assert.Equal(OperationStatus.RolledBack, record.Status);
        Assert.True(record.BackupDeleted); // the backup became the original again
        Assert.Null(record.RestoreFrom);
        Assert.True(Directory.Exists(Target));
    }

    [Fact]
    public void Rollback_interrupted_after_the_link_was_removed_moves_the_data_back()
    {
        var record = Record("RollbackSwitching");
        MakeFolder(Target);
        record.RestoreFrom = Restore;
        MakeFolder(Restore, "restored.txt");

        var plan = service.PlanInterrupted(record);
        Assert.NotNull(plan.Execute);
        plan.Execute!(messages.Add);

        Assert.True(File.Exists(Path.Combine(Source, "restored.txt")));
        Assert.False(Directory.Exists(Restore));
        Assert.True(Directory.Exists(Target));
        Assert.Equal(OperationStatus.RolledBack, record.Status);
    }

    [Fact]
    public void Rollback_with_empty_source_during_the_copy_phase_is_unclear()
    {
        var record = Record("RollbackCopying");
        MakeFolder(Target);
        record.RestoreFrom = Restore;
        MakeFolder(Restore);

        var plan = service.PlanInterrupted(record);

        Assert.Null(plan.Execute);
        Assert.Contains(Restore, plan.Description);
    }
}

public sealed class RecoveryInspectTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    private OperationRecord Record() => new() { Source = sandbox.Path_("app"), Target = sandbox.Path_("moved") };

    [Fact]
    public void Inspect_distinguishes_every_link_state()
    {
        var record = Record();
        Assert.Equal(LinkHealth.SourceMissing, RecoveryService.Inspect(record));

        sandbox.Dir("app");
        Assert.Equal(LinkHealth.NotALink, RecoveryService.Inspect(record));
        Directory.Delete(record.Source);

        string other = sandbox.Dir("other");
        Native.CreateJunction(record.Source, other);
        Assert.Equal(LinkHealth.WrongTarget, RecoveryService.Inspect(record));
        Directory.Delete(record.Source);

        Directory.CreateDirectory(record.Target);
        Native.CreateJunction(record.Source, record.Target);
        Assert.Equal(LinkHealth.Ok, RecoveryService.Inspect(record));

        Directory.Delete(record.Target);
        Assert.Equal(LinkHealth.TargetMissing, RecoveryService.Inspect(record));
    }

    [Fact]
    public void BackupAvailable_requires_a_folder_and_an_unset_deleted_flag()
    {
        var record = Record();
        record.Backup = sandbox.Path_("app.apprelo-backup-1");
        Assert.False(RecoveryService.BackupAvailable(record));
        Directory.CreateDirectory(record.Backup);
        Assert.True(RecoveryService.BackupAvailable(record));
        record.BackupDeleted = true;
        Assert.False(RecoveryService.BackupAvailable(record));
    }
}
