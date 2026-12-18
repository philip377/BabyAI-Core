using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BabyAI.Desktop;

// Only process counters and window metadata. No control contents or input.
internal sealed class GingerBaselineWindows : IGingerBaselinePlatform
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint StillActive = 259;
    private const uint GaRoot = 2;

    public GingerProcessSample? ProcessSample(int pid, GingerProbeBudget budget)
    {
        budget.Remaining();
        if (pid <= 0) return null;
        using var handle = OpenProcess(QueryLimitedInformation, false, (uint)pid);
        if (handle.IsInvalid || !LiveProcess(handle, pid, out long creation) ||
            !IsWow64Process(handle, out bool wow64)) return null;

        budget.Remaining();
        var image = new StringBuilder(32768);
        int length = image.Capacity;
        if (!QueryFullProcessImageNameW(handle, 0, image, ref length) ||
            length <= 0 || length >= image.Capacity || image.Length != length) return null;
        string path = image.ToString();
        string name = path[(path.LastIndexOf('\\') + 1)..];
        if (!string.Equals(name, "Ginger4.exe", StringComparison.OrdinalIgnoreCase)) return null;

        bool is32Bit = !Environment.Is64BitOperatingSystem || wow64;
        long virtualBytes = 0;
        if (is32Bit)
        {
            // Process caches counters. Never reuse an earlier sample for the x86 limit.
            budget.Remaining();
            try
            {
                using var target = Process.GetProcessById(pid);
                budget.Remaining();
                virtualBytes = target.VirtualMemorySize64;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                System.ComponentModel.Win32Exception)
            {
                // Zero rejects x86 reads. Attribute it to unavailable metrics
                // only if the original process is still confirmed below.
                virtualBytes = 0;
            }
        }

        // Bracket the PID-based counter query with checks on the original handle.
        budget.Remaining();
        if (!LiveProcess(handle, pid, out long after) || after != creation) return null;
        budget.Remaining();
        return new(pid, DateTime.FromFileTimeUtc(creation).Ticks, name, true, is32Bit, virtualBytes);
    }

    private static bool LiveProcess(SafeProcessHandle handle, int pid, out long creation)
    {
        creation = 0;
        return GetProcessId(handle) == (uint)pid &&
            GetProcessTimes(handle, out creation, out _, out _, out _) && creation > 0 &&
            GetExitCodeProcess(handle, out uint code) && code == StillActive;
    }

    public GingerWindowSample? WindowSample(GingerProcessSample process, long table, GingerProbeBudget budget)
    {
        budget.Remaining();
        int pid = process.ProcessId;
        if (!process.HasReadCapacity || pid <= 0 || table <= 0 || (IntPtr.Size == 4 && table > int.MaxValue)) return null;
        using var handle = OpenProcess(QueryLimitedInformation, false, (uint)pid);
        if (handle.IsInvalid || !LiveProcess(handle, pid, out long creation)) return null;
        if (DateTime.FromFileTimeUtc(creation).Ticks != process.Started)
        {
            budget.Report(GingerReadFailure.ProcessChanged);
            return null;
        }
        budget.Remaining();
        using var target = Process.GetProcessById(pid);
        budget.Remaining();
        var main = target.MainWindowHandle;
        var grid = new IntPtr(table);
        budget.Remaining();
        if (main == IntPtr.Zero || main == grid || GetForegroundWindow() != main || !OwnsWindows(main, grid, pid))
            return null;

        // The supplier grid is not necessarily a native list view. Capture its
        // actual class so the caller can compare independent observations.
        var name = new StringBuilder(512);
        int length = GetClassNameW(grid, name, name.Capacity);
        if (length <= 0 || length >= name.Capacity - 1 || name.Length != length) return null;
        var popup = GetLastActivePopup(main);
        if (popup != main) return null;
        var sample = new GingerWindowSample(main.ToInt64(), grid.ToInt64(), pid, pid,
            GetForegroundWindow().ToInt64(), popup.ToInt64(), IsWindowVisible(main),
            IsWindowEnabled(main), IsIconic(main), IsChild(main, grid),
            IsWindowVisible(grid), IsWindowEnabled(grid), name.ToString());
        budget.Remaining();
        if (!OwnsWindows(main, grid, pid) || GetLastActivePopup(main) != main ||
            !LiveProcess(handle, pid, out long after) || after != creation || GetForegroundWindow() != main)
            return null;
        budget.Remaining();
        return sample;
    }

    private static bool OwnsWindows(IntPtr main, IntPtr grid, int pid) =>
        GetWindowThreadProcessId(main, out uint mainPid) != 0 && mainPid == (uint)pid &&
        GetWindowThreadProcessId(grid, out uint gridPid) != 0 && gridPid == (uint)pid &&
        GetAncestor(main, GaRoot) == main && GetAncestor(grid, GaRoot) == main;

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32.dll")]
    private static extern uint GetProcessId(SafeProcessHandle handle);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle handle, out long creation,
        out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(SafeProcessHandle handle, out uint code);
    [DllImport("kernel32.dll")]
    private static extern bool IsWow64Process(SafeProcessHandle handle, out bool wow64);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, uint flags,
        StringBuilder name, ref int length);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")]
    private static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr window);
}
