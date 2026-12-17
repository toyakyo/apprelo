using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace AppRelo.Core;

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
    public static void Copy(TreeManifest manifest, string target, Action<long> onBytes, Action<int> onFileDone,
        Action<string> warn, CancellationToken token)
    {
        string source = manifest.Root;
        Directory.CreateDirectory(target);
        int aclWarnings = 0;
        void AclWarn(string path, Exception ex)
        {
            if (++aclWarnings <= 5) warn($"權限未能複製：{path}（{ex.Message}）");
            else if (aclWarnings == 6) warn("還有更多權限未能複製的項目，不再逐一列出。");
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
            catch (Exception ex) { warn($"資料夾屬性或時間未能保留：{to}（{ex.Message}）"); }
        }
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
            to.AddAccessRule(new FileSystemAccessRule(rule.IdentityReference, rule.FileSystemRights, rule.InheritanceFlags, rule.PropagationFlags, rule.AccessControlType));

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
            if (!actualByPath.Remove(e.RelativePath, out var a)) { problems.Add($"缺少：{e.RelativePath}"); continue; }
            if (a.Kind != e.Kind) problems.Add($"類型不同：{e.RelativePath}");
            else if (e.Kind == EntryKind.File && a.Length != e.Length) problems.Add($"大小不同：{e.RelativePath}（{e.Length:N0} → {a.Length:N0}）");
            else if (e.IsLink && !string.Equals(LinkPaths.Normalize(e.LinkTarget ?? ""), LinkPaths.Normalize(a.LinkTarget ?? ""), StringComparison.OrdinalIgnoreCase))
                problems.Add($"連結目標不同：{e.RelativePath}");
        }
        foreach (var extra in actualByPath.Keys) problems.Add($"多出：{extra}");
        return problems;
    }

    /// <summary>Compares the SHA-256 of every file in both trees.</summary>
    public static IReadOnlyList<string> CompareContent(TreeManifest expected, string actualRoot, Action<long> onBytes, CancellationToken token)
    {
        var problems = new List<string>();
        foreach (var e in expected.Entries.Where(x => x.Kind == EntryKind.File))
        {
            token.ThrowIfCancellationRequested();
            byte[] a = Hash(Path.Combine(expected.Root, e.RelativePath), _ => { }, token);
            byte[] b = Hash(Path.Combine(actualRoot, e.RelativePath), onBytes, token);
            if (!a.AsSpan().SequenceEqual(b)) problems.Add($"內容不同：{e.RelativePath}");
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
