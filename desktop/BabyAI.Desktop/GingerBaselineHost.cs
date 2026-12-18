using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace BabyAI.Desktop;

// Isolated entry point. No desktop action, navigation mode or chat command calls it.
internal static class GingerBaselineHost
{
    private const string Child = "ginger-baseline-host.ps1";
    private const string DocumentChild = "ginger-document-host.ps1";
    private const string GridChild = "ginger-grid-host.ps1";
    private const string TabsChild = "ginger-tabs-host.ps1";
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

    internal static ProcessStartInfo StartInfo(bool use32Bit) => StartInfo(use32Bit, Child);
    internal static ProcessStartInfo DocumentStartInfo(bool use32Bit) => StartInfo(use32Bit, DocumentChild);
    internal static ProcessStartInfo GridStartInfo(bool use32Bit) => StartInfo(use32Bit, GridChild);
    internal static ProcessStartInfo TabsStartInfo(bool use32Bit) => StartInfo(use32Bit, TabsChild);

    private static ProcessStartInfo StartInfo(bool use32Bit, string script)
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
                     "-File", Path.Combine(Folder, script) })
            info.ArgumentList.Add(arg);
        return info;
    }

    private sealed class Package : IDisposable
    {
        internal readonly List<FileStream> Handles = [];
        public void Dispose()
        {
            foreach (var handle in Handles) handle.Dispose();
        }
    }

    internal static IDisposable OpenVerifiedPackage() => OpenVerifiedPackage(Files);
    private static readonly string[] Shared = ["ginger-evidence-channel.cs", "ginger-evidence-windows.cs"];
    internal static IDisposable OpenDocumentPackage() =>
        OpenVerifiedPackage([DocumentChild, "ginger-document-source.cs", .. Shared]);
    internal static IDisposable OpenGridPackage() =>
        OpenVerifiedPackage([GridChild, "ginger-grid-source.cs", .. Shared]);
    internal static IDisposable OpenTabsPackage() =>
        OpenVerifiedPackage([TabsChild, "ginger-tabs-source.cs", "ginger-tab-imaging.ps1", "ginger-tab-ocr.ps1", .. Shared]);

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
                using var expected = typeof(GingerBaselineHost).Assembly.GetManifestResourceStream("UNIX.Ginger." + file);
                if (expected is null || (File.GetAttributes(path) &
                        (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new InvalidDataException();
                var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                package.Handles.Add(input); // Block modification and replacement until the child exits.
                if (input.Length != expected.Length ||
                    !CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), SHA256.HashData(expected)))
                    throw new InvalidDataException();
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
