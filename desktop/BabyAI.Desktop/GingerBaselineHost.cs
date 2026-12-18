using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace BabyAI.Desktop;

// Isolated entry point. No desktop action, navigation mode or chat command calls it.
internal static class GingerBaselineHost
{
    private const string Child = "ginger-baseline-host.ps1";
    // Closed set of compiled readers. Neither the request nor the caller
    // supplies a path, a command-line operation, or an assembly name.
    private sealed record CompiledReader(string FolderName, string X86, string X64, string Host, string Source)
    {
        internal string[] Components { get; } = [X86, X64, X86 + ".config", X64 + ".config"];
    }

    private static readonly CompiledReader Document = new("Document", "GingerDocument.x86.exe",
        "GingerDocument.x64.exe", "ginger-document-host.cs", "ginger-document-source.cs");
    private static readonly CompiledReader Grid = new("Grid", "GingerGrid.x86.exe",
        "GingerGrid.x64.exe", "ginger-grid-host.cs", "ginger-grid-source.cs");
    private static readonly CompiledReader Tabs = new("Tabs", "GingerTabs.x86.exe",
        "GingerTabs.x64.exe", "ginger-tabs-host.cs", "ginger-tabs-source.cs");
    private static readonly string[] Files = [Child, "ginger-navigation.ps1",
        "ginger-baseline-input.ps1", "ginger-baseline-window.ps1", "ginger-baseline-reader.ps1",
        "ginger-tab-imaging.ps1", "ginger-tab-ocr.ps1"];
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Ginger");

    internal static async Task<byte[]> RunAsync(GingerBaselineRequest request, bool use32Bit,
        TimeSpan timeout, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        var packet = await GingerDiagnostics.RunBaselineAsync(StartInfo(use32Bit), timeout, token, request,
            verifyPackage: OpenVerifiedPackage).ConfigureAwait(false);
        if (packet.Length < 2 || packet[0] != '{' || packet[^1] != '}' ||
            packet.AsSpan().IndexOfAnyInRange((byte)0, (byte)31) >= 0)
            throw new InvalidDataException("Считыватель Ginger вернул ответ в неверном формате.");
        // The store independently checks the JSON schema, session and two complete snapshots.
        return packet;
    }

    internal static ProcessStartInfo DocumentStartInfo(bool use32Bit) => CompiledStartInfo(use32Bit, Document);
    internal static ProcessStartInfo GridStartInfo(bool use32Bit) => CompiledStartInfo(use32Bit, Grid);
    internal static ProcessStartInfo TabsStartInfo(bool use32Bit) => CompiledStartInfo(use32Bit, Tabs);

    private static ProcessStartInfo CompiledStartInfo(bool use32Bit, CompiledReader reader)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new PlatformNotSupportedException();
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string system = Environment.SystemDirectory;
        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(Folder, reader.FolderName, use32Bit ? reader.X86 : reader.X64),
            WorkingDirectory = system, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false, true),
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        // Do not inherit profiler, runtime override, or custom search paths.
        info.Environment.Clear();
        info.Environment["SystemRoot"] = info.Environment["WINDIR"] = windows;
        info.Environment["PATH"] = system;
        return info;
    }

    internal static ProcessStartInfo StartInfo(bool use32Bit)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new PlatformNotSupportedException();
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            use32Bit ? "SysWOW64" : "System32", "WindowsPowerShell", "v1.0");
        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(home, "powershell.exe"), WorkingDirectory = home,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false, true),
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        info.Environment["PSModulePath"] = Path.Combine(home, "Modules");
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                     "-File", Path.Combine(Folder, Child) })
            info.ArgumentList.Add(arg);
        return info;
    }

    private sealed class Package : IDisposable
    {
        internal readonly List<IDisposable> Handles = [];
        public void Dispose()
        {
            for (int i = Handles.Count - 1; i >= 0; --i) Handles[i].Dispose();
        }
    }

    internal static IDisposable OpenVerifiedPackage() => OpenVerifiedPackage(Files);
    private static readonly string[] Shared = ["ginger-evidence-channel.cs", "ginger-evidence-windows.cs"];
    internal static IDisposable OpenDocumentPackage() => OpenCompiledPackage(Document);
    internal static IDisposable OpenGridPackage() => OpenCompiledPackage(Grid);
    internal static IDisposable OpenTabsPackage() => OpenCompiledPackage(Tabs);

    private static IDisposable OpenCompiledPackage(CompiledReader reader)
    {
        var package = new Package();
        try
        {
            string directory = Path.Combine(Folder, reader.FolderName);
            string root = Path.GetPathRoot(directory)!;
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess || root.Length != 3 ||
                new DriveInfo(root).DriveType != DriveType.Fixed || directory != Path.GetFullPath(directory))
                throw new InvalidDataException();
            string path = root;
            foreach (string part in directory[root.Length..].Split(Path.DirectorySeparatorChar))
            {
                path = Path.Combine(path, part);
                package.Handles.Add(GingerBaselineFileLock.PinPackageComponent(path, directory: true));
            }
            string[] sources = reader == Tabs
                ? [reader.Host, reader.Source, "ginger-tab-imaging.ps1", "ginger-tab-ocr.ps1", .. Shared]
                : [reader.Host, reader.Source, .. Shared];
            package.Handles.Add(OpenVerifiedPackage(sources));
            foreach (string name in reader.Components)
            {
                var handle = GingerBaselineFileLock.PinPackageComponent(Path.Combine(directory, name), directory: false);
                package.Handles.Add(handle);
                var file = new FileStream(handle, FileAccess.Read);
                package.Handles.Add(file);
                Verify(file, reader.FolderName + "." + name);
            }
            // Reject local redirection, probing directories, manifests, DLLs
            // or any other unpinned dependency next to either executable.
            if (!Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName)
                    .Order(StringComparer.Ordinal).SequenceEqual(reader.Components.Order(StringComparer.Ordinal)))
                throw new InvalidDataException();
            return package;
        }
        catch
        {
            package.Dispose();
            if (reader == Tabs)
                throw new InvalidDataException("Комплект считывателя вкладок Ginger не подтверждён.");
            throw new InvalidDataException(reader == Grid
                ? "Комплект считывателя структуры таблицы Ginger не подтверждён."
                : "Комплект считывателя полей Ginger не подтверждён.");
        }
    }

    private static void Verify(FileStream input, string name)
    {
        using var expected = typeof(GingerBaselineHost).Assembly.GetManifestResourceStream("UNIX.Ginger." + name);
        if (expected is null || input.Length != expected.Length ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), SHA256.HashData(expected)))
            throw new InvalidDataException();
    }

    private static IDisposable OpenVerifiedPackage(string[] files)
    {
        var package = new Package();
        try
        {
            // Fixed local files only. A matching name or a writable manifest next to
            // the scripts would not establish that they belong to the running build.
            if (new DriveInfo(Path.GetPathRoot(Folder)!).DriveType != DriveType.Fixed)
                throw new InvalidDataException();
            for (var dir = new DirectoryInfo(Folder); dir != null; dir = dir.Parent)
                if ((dir.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new InvalidDataException();
            foreach (string file in files)
            {
                string path = Path.Combine(Folder, file);
                if ((File.GetAttributes(path) &
                        (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new InvalidDataException();
                var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                package.Handles.Add(input); // Block modification and replacement until the child exits.
                Verify(input, file);
            }
            return package;
        }
        catch
        {
            package.Dispose();
            throw new InvalidDataException("Комплект считывателя Ginger не соответствует сборке UNIX.");
        }
    }
}
