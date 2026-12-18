using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace AppRelo.Core;

/// <summary>What a copy could not preserve. Permission problems matter: the copy would have different access rights.</summary>
internal sealed record CopyReport(int AclFailures, IReadOnlyList<string> AclSamples)
{
    public static readonly CopyReport Clean = new(0, []);
}

internal static class TreeCopier
{
    private const FileAttributes CopyableDirectoryAttributes =
        FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.NotContentIndexed;

    /// <summary>
    /// Copies the tree described by <paramref name="manifest"/> to <paramref name="target"/>, which must not exist yet.
    /// Files keep their content, attributes, alternate data streams and time stamps; links are recreated as links;
    /// permissions are copied (the top folder receives the source's full effective permissions).
    /// Problems that do not affect file content are reported through <paramref name="warn"/>.
    /// </summary>
    public static CopyReport Copy(TreeManifest manifest, string target, Action<long> onBytes, Action<int> onFileDone,
        Action<string> warn, CancellationToken token)
    {
        string source = manifest.Root;
        Directory.CreateDirectory(target);
        int aclWarnings = 0;
        var aclSamples = new List<string>();
        void AclWarn(string path, Exception ex)
        {
            if (aclSamples.Count < 10) aclSamples.Add(Loc.F("{0}（{1}）", path, ex.Message));
            if (++aclWarnings <= 5) warn(Loc.F("權限未能複製：{0}（{1}）", path, ex.Message));
            else if (aclWarnings == 6) warn(Loc.T("還有更多權限未能複製的項目，不再逐一列出。"));
        }

        int filesDone = 0;
        foreach (var entry in manifest.Entries)
        {
            token.ThrowIfCancellationRequested();
            string from = Path.Combine(source, entry.RelativePath);
            string to = Path.Combine(target, entry.RelativePath);
            switch (entry.Kind)
            {
                case EntryKind.Directory:
                    Directory.CreateDirectory(to);
                    break;
                case EntryKind.File:
                    Native.CopyFile(from, to, onBytes, token);
                    var src = new FileInfo(from);
                    File.SetCreationTimeUtc(to, src.CreationTimeUtc);
                    File.SetLastWriteTimeUtc(to, src.LastWriteTimeUtc);
                    try { CopyAcl(src, new FileInfo(to), whole: false); } catch (Exception ex) { AclWarn(to, ex); }
                    onFileDone(++filesDone);
                    break;
                case EntryKind.Junction:
                    Native.CreateJunction(to, entry.LinkTarget!);
                    break;
                case EntryKind.DirectorySymlink:
                    Directory.CreateSymbolicLink(to, entry.LinkTarget!);
                    break;
                case EntryKind.FileSymlink:
                    File.CreateSymbolicLink(to, entry.LinkTarget!);
                    break;
            }
        }

        // Folder attributes, times and permissions go last (children change a folder's write time) and deepest first.
        var directories = manifest.Entries.Where(e => e.Kind == EntryKind.Directory).Select(e => e.RelativePath).Reverse().Append("");
        foreach (string relative in directories)
        {
            string from = relative.Length == 0 ? source : Path.Combine(source, relative);
            string to = relative.Length == 0 ? target : Path.Combine(target, relative);
            var src = new DirectoryInfo(from);
            var dst = new DirectoryInfo(to);
            try { CopyAcl(src, dst, whole: relative.Length == 0); } catch (Exception ex) { AclWarn(to, ex); }
            try
            {
                dst.Attributes = (src.Attributes & CopyableDirectoryAttributes) | FileAttributes.Directory;
                dst.CreationTimeUtc = src.CreationTimeUtc;
                dst.LastWriteTimeUtc = src.LastWriteTimeUtc;
            }
            catch (Exception ex) { warn(Loc.F("資料夾屬性或時間未能保留：{0}（{1}）", to, ex.Message)); }
        }
        return new CopyReport(aclWarnings, aclSamples);
    }

    /// <summary>
    /// Inherit-only entries (for example CREATOR OWNER or "Users: read &amp; execute" on a drive root) are stored with generic
    /// rights such as GENERIC_ALL, which <see cref="FileSystemAccessRule"/> refuses. Replaces them by the equivalent file rights.
    /// </summary>
    internal static FileSystemRights MapGenericRights(FileSystemRights rights)
    {
        const int genericAll = 0x10000000, genericExecute = 0x20000000, genericWrite = 0x40000000;
        const uint genericRead = 0x80000000;
        uint mask = unchecked((uint)(int)rights);
        var result = (FileSystemRights)(int)(mask & ~(uint)(genericAll | genericExecute | genericWrite) & ~genericRead);
        if ((mask & genericAll) != 0) result |= FileSystemRights.FullControl;
        if ((mask & genericRead) != 0) result |= FileSystemRights.Read | FileSystemRights.Synchronize;
        if ((mask & genericWrite) != 0) result |= FileSystemRights.Write | FileSystemRights.ReadPermissions | FileSystemRights.Synchronize;
        if ((mask & genericExecute) != 0) result |= FileSystemRights.ExecuteFile | FileSystemRights.ReadAttributes | FileSystemRights.ReadPermissions | FileSystemRights.Synchronize;
        return result;
    }

    /// <summary>
    /// Copies explicit permission entries. With <paramref name="whole"/>, inherited entries are copied too and the
    /// destination stops inheriting, so the top folder ends up with exactly the permissions the source had.
    /// </summary>
    private static void CopyAcl(FileSystemInfo source, FileSystemInfo destination, bool whole)
    {
        FileSystemSecurity from = source is DirectoryInfo sd ? sd.GetAccessControl(AccessControlSections.Access) : ((FileInfo)source).GetAccessControl(AccessControlSections.Access);
        var explicitRules = from.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        if (!whole && explicitRules.Count == 0 && !from.AreAccessRulesProtected) return;

        FileSystemSecurity to = destination is DirectoryInfo dd ? dd.GetAccessControl(AccessControlSections.Access) : ((FileInfo)destination).GetAccessControl(AccessControlSections.Access);
        foreach (FileSystemAccessRule rule in to.GetAccessRules(true, false, typeof(SecurityIdentifier)))
            to.RemoveAccessRuleSpecific(rule);

        var rules = whole ? from.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList() : explicitRules;
        if (whole || from.AreAccessRulesProtected) to.SetAccessRuleProtection(true, false);
        foreach (var rule in rules)
            to.AddAccessRule(new FileSystemAccessRule(rule.IdentityReference, MapGenericRights(rule.FileSystemRights), rule.InheritanceFlags, rule.PropagationFlags, rule.AccessControlType));

        if (destination is DirectoryInfo d) d.SetAccessControl((DirectorySecurity)to);
        else ((FileInfo)destination).SetAccessControl((FileSecurity)to);
    }
}

internal static class TreeVerifier
{
    /// <summary>Compares two manifests: same paths, same kinds, same file sizes and same link targets.</summary>
    public static IReadOnlyList<string> CompareStructure(TreeManifest expected, TreeManifest actual)
    {
        var problems = new List<string>();
        var actualByPath = new Dictionary<string, TreeEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in actual.Entries) actualByPath[e.RelativePath] = e;
        foreach (var e in expected.Entries)
        {
            if (!actualByPath.Remove(e.RelativePath, out var a)) { problems.Add(Loc.F("缺少：{0}", e.RelativePath)); continue; }
            if (a.Kind != e.Kind) problems.Add(Loc.F("類型不同：{0}", e.RelativePath));
            else if (e.Kind == EntryKind.File && a.Length != e.Length) problems.Add(Loc.F("大小不同：{0}（{1:N0} → {2:N0}）", e.RelativePath, e.Length, a.Length));
            else if (e.Kind == EntryKind.File && e.LastWriteUtc != default && a.LastWriteUtc != default
                     && (e.LastWriteUtc - a.LastWriteUtc).Duration() > TimeSpan.FromSeconds(2))
                problems.Add(Loc.F("修改時間不同：{0}", e.RelativePath));
            else if (e.Kind == EntryKind.File && e.Attributes is { } wanted && a.Attributes is { } got && wanted != got)
                problems.Add(Loc.F("檔案屬性不同：{0}（{1} → {2}）", e.RelativePath, wanted, got));
            else if (e.IsLink && !string.Equals(LinkPaths.Normalize(e.LinkTarget ?? ""), LinkPaths.Normalize(a.LinkTarget ?? ""), StringComparison.OrdinalIgnoreCase))
                problems.Add(Loc.F("連結目標不同：{0}", e.RelativePath));
        }
        foreach (var extra in actualByPath.Keys) problems.Add(Loc.F("多出：{0}", extra));
        return problems;
    }

    /// <summary>Compares the SHA-256 of every file in both trees.</summary>
    public static IReadOnlyList<string> CompareContent(TreeManifest expected, string actualRoot, Action<long> onBytes, CancellationToken token)
    {
        var problems = new List<string>();
        foreach (var e in expected.Entries.Where(x => x.Kind == EntryKind.File))
        {
            token.ThrowIfCancellationRequested();
            // Read both files at the same time; they are usually on different drives.
            string sourcePath = Path.Combine(expected.Root, e.RelativePath);
            var sourceHash = Task.Run(() => Hash(sourcePath, _ => { }, token), token);
            byte[] b = Hash(Path.Combine(actualRoot, e.RelativePath), onBytes, token);
            byte[] a = sourceHash.GetAwaiter().GetResult();
            if (!a.AsSpan().SequenceEqual(b)) problems.Add(Loc.F("內容不同：{0}", e.RelativePath));
        }
        return problems;
    }

    private static byte[] Hash(string path, Action<long> onBytes, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            sha.AppendData(buffer, 0, read);
            onBytes(read);
        }
        return sha.GetHashAndReset();
    }
}
