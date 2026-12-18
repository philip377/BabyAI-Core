using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using BabyAI.Desktop;

// Inspect the binaries as data first. Never start an image from a damaged
// package, even to prove that the package guard would have blocked it.
internal static class BaselineDocumentPackageTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Ginger");
    private static string Image(bool x86) =>
        Path.Combine("Document", x86 ? "GingerDocument.x86.exe" : "GingerDocument.x64.exe");

    internal static readonly string[] Images =
        [Image(true), Image(true) + ".config", Image(false), Image(false) + ".config"];

    internal static void CheckLaunch(ProcessStartInfo info, bool x86)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string system = Path.Combine(windows, "System32");
        if (!Path.IsPathFullyQualified(info.FileName) ||
            !Path.GetFullPath(info.FileName).Equals(Path.Combine(Folder, Image(x86)), StringComparison.OrdinalIgnoreCase) ||
            !info.WorkingDirectory.Equals(system, StringComparison.OrdinalIgnoreCase) ||
            info.ArgumentList.Count != 0 || info.Arguments.Length != 0 || info.UseShellExecute ||
            !info.CreateNoWindow || !info.RedirectStandardInput || !info.RedirectStandardOutput ||
            !info.RedirectStandardError || info.Environment.Count != 3 ||
            !string.Equals(info.Environment["SystemRoot"], windows, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(info.Environment["WINDIR"], windows, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(info.Environment["PATH"], system, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Document launch is not fixed, private and isolated");
    }

    private static void CheckImage(bool x86)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Folder, Image(x86)));
        using var pe = new PEReader(new MemoryStream(bytes, writable: false));
        if (!pe.HasMetadata || pe.PEHeaders.CoffHeader.Machine != (x86 ? Machine.I386 : Machine.Amd64) ||
            pe.PEHeaders.CorHeader is not { EntryPointTokenOrRelativeVirtualAddress: > 0 } header ||
            header.Flags.HasFlag(CorFlags.Requires32Bit) != x86 ||
            bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes("synthetic-document-secret")) < 0)
            throw new Exception("Wrong architecture or missing synthetic document worker");
        var metadata = pe.GetMetadataReader();
        bool syntheticPlatform = false;
        foreach (var handle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(handle);
            if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                throw new Exception("Native calls are forbidden in the synthetic worker");
            if (metadata.GetString(method.Name) == "StopCheckpoint" &&
                metadata.GetString(metadata.GetTypeDefinition(method.GetDeclaringType()).Name) == "GingerEvidenceWindows")
                syntheticPlatform = true;
        }
        if (!syntheticPlatform || metadata.AssemblyReferences.Any(reference =>
            metadata.GetString(metadata.GetAssemblyReference(reference).Name) is not ("mscorlib" or "System" or "System.Core")))
            throw new Exception("Unexpected testing platform or document worker dependency");
    }

    internal static void CheckLocked()
    {
        foreach (string file in Images)
        {
            try { using var other = File.Open(Path.Combine(Folder, file), FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (IOException ex) when ((uint)ex.HResult == 0x80070020u) { continue; }
            throw new Exception("Document package was released during the blocked read");
        }
    }

    private static void MustReject(string scenario)
    {
        try { using var unexpected = GingerBaselineHost.OpenDocumentPackage(); }
        catch (InvalidDataException ex) when (ex.InnerException is null && !ex.Message.Contains(Folder)) { return; }
        throw new Exception("Document verification accepted " + scenario);
    }

    private static void ReplaceCopy(string name, string? other)
    {
        string path = Path.Combine(Folder, name);
        // Move the original out of the closed package directory. Only write
        // newly created files, never a build output hard-linked to a source.
        string saved = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".saved");
        File.Move(path, saved);
        try
        {
            MustReject("missing file");
            byte[] altered = File.ReadAllBytes(saved);
            altered[^1] ^= 1;
            using (var copy = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) copy.Write(altered);
            MustReject("same-length change");
            if (other is not null)
            {
                File.Delete(path);
                File.Copy(Path.Combine(Folder, other), path);
                MustReject("other architecture");
            }
        }
        finally { File.Move(saved, path, overwrite: true); }
        using var restored = GingerBaselineHost.OpenDocumentPackage();
    }

    internal static void Run()
    {
        using (GingerBaselineHost.OpenDocumentPackage())
        {
            foreach (bool x86 in new[] { true, false })
            {
                CheckLaunch(GingerBaselineHost.DocumentStartInfo(x86), x86);
                CheckImage(x86);
            }
        }
        foreach (bool x86 in new[] { true, false })
        {
            ReplaceCopy(Image(x86), Image(!x86));
            ReplaceCopy(Image(x86) + ".config", null);
        }
        foreach (string extra in new[] { "System.dll", "GingerDocument.x86.exe.local", "GingerDocument.x64.exe.manifest" })
        {
            string path = Path.Combine(Folder, "Document", extra);
            using (var unexpected = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                unexpected.Write("fixture"u8);
            try { MustReject("unlisted dependency"); }
            finally { File.Delete(path); }
        }
        using var verified = GingerBaselineHost.OpenDocumentPackage();
        Console.WriteLine("PASS: synthetic x86/x64 PE identity, private launch, missing, corrupt, swapped and extra document files");
    }
}
