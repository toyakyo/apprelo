using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AppRelo.Core;

/// <summary>Win32 calls that .NET does not expose directly.</summary>
internal static class Native
{
    public const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;
    public const uint IO_REPARSE_TAG_SYMLINK = 0xA000000C;

    private const int ERROR_REQUEST_ABORTED = 1235;
    private const uint COPY_FILE_FAIL_IF_EXISTS = 0x00000001;
    private const uint PROGRESS_CONTINUE = 0;
    private const uint PROGRESS_CANCEL = 1;

    private const uint GENERIC_WRITE = 0x40000000;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;

    /// <summary>Adds the \\?\ prefix so Win32 calls accept paths longer than MAX_PATH.</summary>
    public static string LongPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path[2..];
        return @"\\?\" + path;
    }

    // ---------------------------------------------------------------- CopyFileEx

    private delegate uint CopyProgressRoutine(long totalFileSize, long totalBytesTransferred, long streamSize,
        long streamBytesTransferred, uint streamNumber, uint callbackReason, IntPtr sourceFile, IntPtr destinationFile, IntPtr data);

    [DllImport("kernel32.dll", EntryPoint = "CopyFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileEx(string existingFileName, string newFileName, CopyProgressRoutine? progressRoutine,
        IntPtr data, IntPtr cancel, uint copyFlags);

    /// <summary>
    /// Copies one file with CopyFileEx, which also copies attributes, the last-write time and alternate data streams.
    /// <paramref name="onBytes"/> receives the number of new bytes copied since the previous call.
    /// </summary>
    public static void CopyFile(string source, string destination, Action<long> onBytes, CancellationToken token)
    {
        long previous = 0;
        CopyProgressRoutine routine = (total, transferred, _, _, _, _, _, _, _) =>
        {
            long delta = transferred - previous;
            previous = transferred;
            if (delta > 0) onBytes(delta);
            return token.IsCancellationRequested ? PROGRESS_CANCEL : PROGRESS_CONTINUE;
        };
        bool ok = CopyFileEx(LongPath(source), LongPath(destination), routine, IntPtr.Zero, IntPtr.Zero, COPY_FILE_FAIL_IF_EXISTS);
        int error = Marshal.GetLastWin32Error();
        GC.KeepAlive(routine);
        if (ok) return;
        if (error == ERROR_REQUEST_ABORTED || token.IsCancellationRequested) throw new OperationCanceledException(token);
        throw new IOException(Loc.F("無法複製「{0}」：{1}", source, new Win32Exception(error).Message), new Win32Exception(error));
    }

    // ---------------------------------------------------------------- reparse tag

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WIN32_FIND_DATA
    {
        public FileAttributes dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFile(string fileName, out WIN32_FIND_DATA data);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);

    /// <summary>Returns the reparse tag of a path, or 0 when it is not a reparse point.</summary>
    public static uint GetReparseTag(string path)
    {
        IntPtr handle = FindFirstFile(LongPath(path.TrimEnd('\\')), out var data);
        if (handle == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error(), Loc.F("無法讀取「{0}」的屬性", path));
        FindClose(handle);
        return (data.dwFileAttributes & FileAttributes.ReparsePoint) != 0 ? data.dwReserved0 : 0;
    }

    // ---------------------------------------------------------------- short (8.3) path

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferLength);

    /// <summary>The 8.3 spelling of an existing path (for example <c>C:\PROGRA~1\App</c>), or null when there is none.</summary>
    public static string? GetShortPath(string path)
    {
        var sb = new StringBuilder(520);
        int n = GetShortPathName(path, sb, sb.Capacity);
        return n > 0 && n < sb.Capacity ? sb.ToString() : null;
    }

    // ---------------------------------------------------------------- drive bus type

    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

    /// <summary>
    /// The storage bus a drive sits on (STORAGE_BUS_TYPE: 7 = USB, 4 = IEEE 1394, 0xC = SD, 0xD = MMC, 0xB = SATA, 0x11 = NVMe …),
    /// or null when it cannot be read. Windows reports many USB hard disks as "fixed", so the drive type alone does not show them.
    /// </summary>
    public static uint? GetBusType(string drive)
    {
        string letter = drive.TrimEnd('\\');
        if (letter.Length != 2 || letter[1] != ':') return null;
        using var handle = CreateFile(@"\\.\" + letter, 0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        var query = new byte[12]; // STORAGE_PROPERTY_QUERY: PropertyId = StorageDeviceProperty (0), QueryType = PropertyStandardQuery (0)
        IntPtr buffer = Marshal.AllocHGlobal(1024);
        try
        {
            if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, query, query.Length, buffer, 1024, out int returned, IntPtr.Zero) || returned < 32)
                return null;
            return (uint)Marshal.ReadInt32(buffer, 28); // STORAGE_DEVICE_DESCRIPTOR.BusType
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    // ---------------------------------------------------------------- junction creation

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, byte[] inBuffer, int inBufferSize,
        IntPtr outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

    /// <summary>
    /// Creates a directory junction at <paramref name="link"/> pointing to the absolute path <paramref name="target"/>.
    /// Built directly with FSCTL_SET_REPARSE_POINT so paths with spaces or quotes never pass through cmd.exe.
    /// </summary>
    public static void CreateJunction(string link, string target, string? displayTarget = null)
    {
        string substitute = ToSubstituteName(target);
        string print = displayTarget is null ? substitute[4..] : Path.GetFullPath(displayTarget).TrimEnd('\\');
        byte[] substituteBytes = Encoding.Unicode.GetBytes(substitute);
        byte[] printBytes = Encoding.Unicode.GetBytes(print);
        int pathBufferLength = substituteBytes.Length + 2 + printBytes.Length + 2;
        int dataLength = 8 + pathBufferLength;
        if (dataLength > ushort.MaxValue) throw new PathTooLongException(Loc.T("連結目標路徑過長。"));

        var buffer = new byte[8 + dataLength];
        using (var writer = new BinaryWriter(new MemoryStream(buffer)))
        {
            writer.Write(IO_REPARSE_TAG_MOUNT_POINT);
            writer.Write((ushort)dataLength);
            writer.Write((ushort)0);
            writer.Write((ushort)0);                              // SubstituteNameOffset
            writer.Write((ushort)substituteBytes.Length);         // SubstituteNameLength
            writer.Write((ushort)(substituteBytes.Length + 2));   // PrintNameOffset
            writer.Write((ushort)printBytes.Length);              // PrintNameLength
            writer.Write(substituteBytes);
            writer.Write((ushort)0);
            writer.Write(printBytes);
            writer.Write((ushort)0);
        }

        CreateDirectoryExclusive(link);
        try
        {
            using var handle = CreateFile(LongPath(link), GENERIC_WRITE, 0, IntPtr.Zero, OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), Loc.F("無法開啟「{0}」", link));
            if (!DeviceIoControl(handle, FSCTL_SET_REPARSE_POINT, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), Loc.F("無法在「{0}」建立 Junction", link));
        }
        catch
        {
            try { Directory.Delete(link, false); } catch { /* leave it; caller reports the original error */ }
            throw;
        }
    }

    private static readonly System.Text.RegularExpressions.Regex VolumeRoot =
        new(@"^\\\?\?\\Volume\{[^}]+\}\\?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Turns a drive path (<c>D:\Apps\X</c>), a Win32 volume path (<c>\\?\Volume{guid}\Apps\X</c>) or an NT path into the
    /// <c>\??\...</c> form stored in a junction. Volume paths survive drive-letter changes.
    /// </summary>
    internal static string ToSubstituteName(string target)
    {
        string t;
        if (target.StartsWith(@"\??\", StringComparison.Ordinal)) t = target;
        else if (target.StartsWith(@"\\?\", StringComparison.Ordinal)) t = @"\??\" + target[4..];
        else if (target.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase)) t = @"\??\" + target;
        else t = @"\??\" + Path.GetFullPath(target);
        return VolumeRoot.IsMatch(t) || t.Length <= 7 ? t : t.TrimEnd('\\');
    }

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNamesForVolumeNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNamesForVolumeName(string volumeName, char[] pathNames, int bufferLength, out int returnLength);

    /// <summary>
    /// Returns <paramref name="path"/> as <c>\\?\Volume{guid}\relative\path</c>, which keeps working when the volume's
    /// drive letter changes, or null when Windows cannot name the volume (subst drive, network share).
    /// </summary>
    public static string? GetVolumeTargetPath(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.Length > 3) full = full.TrimEnd('\\');
        string probe = full;
        while (!Directory.Exists(probe) && Path.GetDirectoryName(probe) is { } parent) probe = parent;
        var mount = new StringBuilder(1024);
        if (!GetVolumePathName(probe, mount, mount.Capacity)) return null;
        string mountPath = mount.ToString().TrimEnd('\\');
        var name = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPoint(mount.ToString(), name, name.Capacity)) return null;
        if (!full.StartsWith(mountPath, StringComparison.OrdinalIgnoreCase)) return null;
        return name + full[mountPath.Length..].TrimStart('\\');
    }

    /// <summary>Maps a volume path (<c>\\?\Volume{guid}\rel</c> or <c>Volume{guid}\rel</c>) to a drive path (<c>D:\rel</c>) if the volume has one now.</summary>
    public static string? ToDrivePath(string volumePath)
    {
        string v = volumePath.StartsWith(@"\\?\", StringComparison.Ordinal) ? volumePath : @"\\?\" + volumePath;
        int end = v.IndexOf('\\', @"\\?\Volume{".Length);
        string volume = end < 0 ? v + @"\" : v[..(end + 1)];
        string rel = end < 0 ? "" : v[(end + 1)..];
        var buffer = new char[1024];
        if (!GetVolumePathNamesForVolumeName(volume, buffer, buffer.Length, out _)) return null;
        string first = new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return first.Length == 0 ? null : Path.Combine(first, rel);
    }

    // ---------------------------------------------------------------- exclusive creation and folder identity

    private const int ERROR_ALREADY_EXISTS = 183;
    private const uint FILE_READ_ATTRIBUTES = 0x80;
    private const uint FILE_SHARE_ALL = 0x7;

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string pathName, IntPtr securityAttributes);

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION information);

    /// <summary>
    /// Creates <paramref name="path"/> and fails if it already exists, unlike Directory.CreateDirectory which
    /// silently succeeds. Missing parent folders are created normally; AppRelo never deletes those.
    /// </summary>
    public static void CreateDirectoryExclusive(string path)
    {
        path = Path.GetFullPath(path).TrimEnd('\\');
        string? parent = Path.GetDirectoryName(path);
        if (parent is not null) Directory.CreateDirectory(parent);
        if (CreateDirectoryW(LongPath(path), IntPtr.Zero)) return;
        int error = Marshal.GetLastWin32Error();
        if (error == ERROR_ALREADY_EXISTS)
            throw new IOException(Loc.F("「{0}」已經存在（可能是別的程式剛建立的），為了不動到既有資料，已停止。", path));
        throw new Win32Exception(error, Loc.F("無法建立「{0}」", path));
    }

    /// <summary>
    /// Returns an identity for the folder itself (volume serial and NTFS file index), or null if it cannot be read.
    /// A folder that is deleted and re-created at the same path gets a different identity, so recording it right
    /// after creation lets cleanup prove a folder is still the one AppRelo made.
    /// </summary>
    public static string? GetDirectoryId(string path)
    {
        using var handle = CreateFile(LongPath(Path.GetFullPath(path).TrimEnd('\\')), FILE_READ_ATTRIBUTES, FILE_SHARE_ALL,
            IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        if (!GetFileInformationByHandle(handle, out var info)) return null;
        if ((info.FileAttributes & (uint)FileAttributes.Directory) == 0) return null;
        if ((info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0) return null;
        return $"{info.VolumeSerialNumber:X8}-{info.FileIndexHigh:X8}{info.FileIndexLow:X8}";
    }

    /// <summary>True only when <paramref name="path"/> is a real folder whose identity matches <paramref name="expectedId"/>.</summary>
    public static bool IsSameDirectory(string path, string? expectedId)
        => expectedId is not null && GetDirectoryId(path) is { } id && string.Equals(id, expectedId, StringComparison.Ordinal);

    // ---------------------------------------------------------------- volume identity

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathName(string fileName, StringBuilder volumePathName, int bufferLength);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string volumeMountPoint, StringBuilder volumeName, int bufferLength);

    /// <summary>
    /// Returns the volume GUID path (\\?\Volume{...}\) that holds <paramref name="path"/> or its nearest existing parent,
    /// or null when Windows cannot name it (for example a subst drive or a network share).
    /// </summary>
    public static string? GetVolumeId(string path)
    {
        string probe = Path.GetFullPath(path);
        while (!Directory.Exists(probe) && Path.GetDirectoryName(probe) is { } parent) probe = parent;
        var mount = new StringBuilder(1024);
        if (!GetVolumePathName(probe, mount, mount.Capacity)) return null;
        var name = new StringBuilder(64);
        return GetVolumeNameForVolumeMountPoint(mount.ToString(), name, name.Capacity) ? name.ToString() : null;
    }

    [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string deviceName, StringBuilder targetPath, int max);

    /// <summary>True when the drive letter of <paramref name="path"/> was made with subst (it maps to a folder, not a volume).</summary>
    public static bool IsSubstDrive(string path)
    {
        string root = Path.GetPathRoot(Path.GetFullPath(path)) ?? "";
        if (root.Length < 2 || root[1] != ':') return false;
        var target = new StringBuilder(1024);
        return QueryDosDevice(root[..2], target, target.Capacity) > 0 && target.ToString().StartsWith(@"\??\", StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- Restart Manager

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
    }

    private const int ERROR_MORE_DATA = 234;

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint sessionHandle, int sessionFlags, StringBuilder sessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint sessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint sessionHandle, uint files, string[] fileNames, uint applications,
        IntPtr processes, uint services, string[]? serviceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint sessionHandle, out uint procInfoNeeded, ref uint procInfo,
        [In, Out] RM_PROCESS_INFO[]? affectedApps, ref uint rebootReasons);

    /// <summary>
    /// Lists running processes and services that hold any of the given files open.
    /// Returns null when Restart Manager could not perform the check.
    /// </summary>
    public static IReadOnlyList<(int Pid, string Name)>? FindLockingProcesses(IReadOnlyList<string> files, CancellationToken token = default)
    {
        // Restart Manager gets slow and fragile with very large resource lists, so ask in sessions of a few thousand
        // files and merge the answers. Any session that cannot run makes the whole answer "unknown".
        const int perSession = 5000;
        var merged = new Dictionary<int, string>();
        for (int i = 0; i < files.Count; i += perSession)
        {
            token.ThrowIfCancellationRequested();
            var part = FindLockingProcessesInOneSession(files.Skip(i).Take(perSession).ToList());
            if (part is null) return null;
            foreach (var (pid, name) in part) merged.TryAdd(pid, name);
        }
        return merged.Select(p => (p.Key, p.Value)).ToList();
    }

    private static IReadOnlyList<(int Pid, string Name)>? FindLockingProcessesInOneSession(IReadOnlyList<string> files)
    {
        var result = new List<(int, string)>();
        if (files.Count == 0) return result;
        var key = new StringBuilder(33);
        if (RmStartSession(out uint session, 0, key) != 0) return null;
        try
        {
            const int batch = 1000;
            for (int i = 0; i < files.Count; i += batch)
            {
                var chunk = files.Skip(i).Take(batch).ToArray();
                if (RmRegisterResources(session, (uint)chunk.Length, chunk, 0, IntPtr.Zero, 0, null) != 0) return null;
            }
            uint needed = 0, count = 0, reasons = 0;
            int rc = RmGetList(session, out needed, ref count, null, ref reasons);
            for (int attempt = 0; rc == ERROR_MORE_DATA && attempt < 3; attempt++)
            {
                // The list can grow between calls, so ask again with a little headroom.
                var info = new RM_PROCESS_INFO[needed + 8];
                count = (uint)info.Length;
                rc = RmGetList(session, out needed, ref count, info, ref reasons);
                if (rc == 0)
                    for (int i = 0; i < count; i++)
                        result.Add((info[i].Process.dwProcessId,
                            string.IsNullOrWhiteSpace(info[i].strServiceShortName) ? info[i].strAppName : Loc.F("{0}（服務 {1}）", info[i].strAppName, info[i].strServiceShortName)));
            }
            if (rc != 0) return null;
        }
        finally { RmEndSession(session); }
        return result;
    }
}
