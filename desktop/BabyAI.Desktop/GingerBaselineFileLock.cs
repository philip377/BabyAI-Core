using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BabyAI.Desktop;

// The only proof of ownership is our original exclusive handle. No file
// contents, sharing failures or paths supplied by the child grant access.
internal sealed class GingerBaselineFileLock : IDisposable
{
    private const uint ReadWrite = 0xC0000000, ReadAttributes = 0x80, Traverse = 0x20;
    private const uint ShareReadWrite = 3, ShareAll = 7, OpenExisting = 3, OpenAlways = 4;
    private const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private readonly List<SafeFileHandle> parents = [];
    private readonly string path;
    private readonly SafeFileHandle handle;
    private readonly FileId identity;

    private static InvalidDataException Invalid() => new("Блокировка сеанса Ginger не подтверждена.");

    internal static GingerBaselineFileLock Acquire(string directory, GingerProbeBudget budget)
    {
        budget.Remaining();
        try { return new(directory, budget); }
        catch (OperationCanceledException) { throw; }
        catch (TimeoutException) { throw; }
        catch (Exception) { throw Invalid(); }
    }

    private GingerBaselineFileLock(string directory, GingerProbeBudget budget)
    {
        if (!OperatingSystem.IsWindows() || directory.Length < 4 || !char.IsAsciiLetter(directory[0]) ||
            directory[1] != ':' || directory[2] != '\\' || directory != Path.GetFullPath(directory) ||
            directory.IndexOfAny([':', '/', '*', '?', '"', '|', '<', '>'], 3) >= 0 || directory.Any(char.IsControl) ||
            new DriveInfo(directory[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw Invalid();
        path = Path.Combine(directory, "ginger-desktop.lock");
        try
        {
            // Pin each existing path component before descending. No sharing
            // of DELETE access, no traversal through a junction or symlink.
            string current = directory[..3];
            foreach (string part in directory[3..].Split('\\'))
            {
                budget.Remaining();
                if (part.Length == 0 || part[^1] is ' ' or '.' ||
                    System.Text.RegularExpressions.Regex.IsMatch(part,
                        @"^(?:CON|NUL|AUX|PRN|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$) *(?:\.|$)",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase |
                        System.Text.RegularExpressions.RegexOptions.CultureInvariant)) throw Invalid();
                current = Path.Combine(current, part);
                var parent = Open(current, Traverse | ReadAttributes, ShareReadWrite, OpenExisting,
                    OpenReparsePoint | BackupSemantics);
                parents.Add(parent);
                Check(parent, true);
            }
            budget.Remaining();
            handle = Open(path, ReadWrite, 0, OpenAlways, OpenReparsePoint);
            identity = Identify(handle);
            if (!IsHeld(budget)) throw Invalid();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal bool IsHeld(GingerProbeBudget budget)
    {
        budget.Remaining();
        try
        {
            foreach (var parent in parents)
            {
                budget.Remaining();
                Check(parent, true);
            }
            if (Identify(handle) != identity) return false;
            budget.Remaining();
            // Attribute-only access is compatible with the exclusive data
            // handle. Resolve the name again without following a reparse point.
            using var named = Open(path, ReadAttributes, ShareAll, OpenExisting, OpenReparsePoint);
            bool held = Identify(named) == identity && Identify(handle) == identity;
            budget.Remaining();
            return held;
        }
        catch (OperationCanceledException) { throw; }
        catch (TimeoutException) { throw; }
        catch (Exception) { return false; }
    }

    private static void Check(SafeFileHandle file, bool directory)
    {
        if (file.IsClosed || file.IsInvalid ||
            !GetAttributes(file, 9, out var info, (uint)Marshal.SizeOf<AttributeTag>()) ||
            (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) !=
                (directory ? FileAttributes.Directory : 0) ||
            !GetStandard(file, 1, out var state, (uint)Marshal.SizeOf<StandardInfo>()) ||
            state.DeletePending != 0 || (state.Directory != 0) != directory ||
            (!directory && state.Links != 1)) throw Invalid();
    }

    // Read-only package pins share the same no-follow handle checks, but
    // never acquire a session lock, create anything or authorize a probe.
    internal static SafeFileHandle PinPackageComponent(string path, bool directory)
    {
        var file = directory
            ? Open(path, Traverse | ReadAttributes, ShareReadWrite, OpenExisting, OpenReparsePoint | BackupSemantics)
            : Open(path, 0x80000000, 1, OpenExisting, OpenReparsePoint);
        try { Check(file, directory); return file; }
        catch { file.Dispose(); throw; }
    }

    private static FileId Identify(SafeFileHandle file)
    {
        Check(file, false);
        if (!GetIdentity(file, 18, out var id, (uint)Marshal.SizeOf<FileId>()) ||
            (id.Low == 0 && id.High == 0)) throw Invalid();
        return id;
    }

    public void Dispose()
    {
        handle?.Dispose();
        for (int i = parents.Count - 1; i >= 0; --i) parents[i].Dispose();
    }

    private static SafeFileHandle Open(string path, uint access, uint share, uint mode, uint flags) =>
        CreateFileW(path, access, share, IntPtr.Zero, mode, flags, IntPtr.Zero);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FileId(ulong Volume, ulong Low, ulong High);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct AttributeTag(FileAttributes Attributes, uint Tag);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct StandardInfo(long Allocation, long End, uint Links, byte DeletePending, byte Directory);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share,
        IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true)]
    private static extern bool GetIdentity(SafeFileHandle file, int kind, out FileId id, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true)]
    private static extern bool GetAttributes(SafeFileHandle file, int kind, out AttributeTag info, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true)]
    private static extern bool GetStandard(SafeFileHandle file, int kind, out StandardInfo info, uint size);
}
