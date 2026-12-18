using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using BabyAI.Desktop;

// Inspect the binaries as data first. Never start an image from a damaged
// package, even to prove that the package guard would have blocked it.
internal sealed class BaselineReaderPackageTests
{
    internal static readonly BaselineReaderPackageTests Document = new("Document",
        GingerBaselineHost.OpenDocumentPackage, GingerBaselineHost.DocumentStartInfo);
    internal static readonly BaselineReaderPackageTests Grid = new("Grid",
        GingerBaselineHost.OpenGridPackage, GingerBaselineHost.GridStartInfo);
    internal static readonly BaselineReaderPackageTests Tabs = new("Tabs",
        GingerBaselineHost.OpenTabsPackage, GingerBaselineHost.TabsStartInfo);
    private static readonly BaselineReaderPackageTests[] Readers = [Document, Grid, Tabs];

    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Ginger");
    private readonly string name;
    private readonly Func<IDisposable> open;
    private readonly Func<bool, ProcessStartInfo> launch;
    private string Image(bool x86) =>
        Path.Combine(name, $"Ginger{name}.{(x86 ? "x86" : "x64")}.exe");

    private BaselineReaderPackageTests(string name, Func<IDisposable> open, Func<bool, ProcessStartInfo> launch)
    {
        this.name = name;
        this.open = open;
        this.launch = launch;
    }

    internal string[] Images =>
        [Image(true), Image(true) + ".config", Image(false), Image(false) + ".config"];

    private void CheckLaunch(ProcessStartInfo info, bool x86)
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
            throw new Exception($"{name} launch is not fixed, private and isolated");
    }

    private void CheckImage(bool x86)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Folder, Image(x86)));
        using var pe = new PEReader(new MemoryStream(bytes, writable: false));
        if (!pe.HasMetadata || pe.PEHeaders.CoffHeader.Machine != (x86 ? Machine.I386 : Machine.Amd64) ||
            pe.PEHeaders.CorHeader is not { EntryPointTokenOrRelativeVirtualAddress: > 0 } header ||
            header.Flags.HasFlag(CorFlags.Requires32Bit) != x86 ||
            bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes($"synthetic-{name.ToLowerInvariant()}-secret")) < 0)
            throw new Exception($"Wrong architecture or missing synthetic {name} worker");
        var metadata = pe.GetMetadataReader();
        if (metadata.GetString(metadata.GetAssemblyDefinition().Name) != Path.GetFileNameWithoutExtension(Image(x86)))
            throw new Exception($"Wrong assembly identity for {name}");
        var types = metadata.TypeDefinitions.Select(handle =>
            metadata.GetString(metadata.GetTypeDefinition(handle).Name)).ToHashSet(StringComparer.Ordinal);
        foreach (var reader in Readers)
            foreach (string suffix in new[] { "Worker", "Source", "Reply" })
                if (types.Contains($"Ginger{reader.name}{suffix}") != (reader == this))
                    throw new Exception($"Mixed or incomplete providers in {name}");
        if (types.Contains("GingerTabOcr") != (this == Tabs) ||
            types.Contains("GingerTabImageSource") != (this == Tabs))
            throw new Exception($"Unexpected image processing dependency in {name}");
        bool syntheticPlatform = false, fixedEntry = false, syntheticDecoder = false;
        foreach (var handle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(handle);
            if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                throw new Exception("Native calls are forbidden in the synthetic worker");
            if (MetadataTokens.GetToken(handle) == header.EntryPointTokenOrRelativeVirtualAddress &&
                metadata.GetString(method.Name) == "Main" &&
                metadata.GetString(metadata.GetTypeDefinition(method.GetDeclaringType()).Name) == $"Ginger{name}Worker")
                fixedEntry = true;
            if (metadata.GetString(method.Name) == "StopCheckpoint" &&
                metadata.GetString(metadata.GetTypeDefinition(method.GetDeclaringType()).Name) == "GingerEvidenceWindows")
                syntheticPlatform = true;
            if (metadata.GetString(method.Name) == "Decode" &&
                metadata.GetString(metadata.GetTypeDefinition(method.GetDeclaringType()).Name) == "GingerTabOcr")
                syntheticDecoder = true;
        }
        var references = metadata.AssemblyReferences.Select(reference =>
            metadata.GetString(metadata.GetAssemblyReference(reference).Name)).ToHashSet(StringComparer.Ordinal);
        if (!fixedEntry || !syntheticPlatform || syntheticDecoder != (this == Tabs) ||
            references.Remove("System.Drawing") != (this == Tabs) ||
            references.Any(reference => reference is not ("mscorlib" or "System" or "System.Core")))
            throw new Exception($"Unexpected testing platform, entry point or {name} worker dependency");
    }

    internal void CheckLocked()
    {
        foreach (string file in Images)
        {
            try { using var other = File.Open(Path.Combine(Folder, file), FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (IOException ex) when ((uint)ex.HResult == 0x80070020u) { continue; }
            throw new Exception($"{name} package was released during the blocked read");
        }
    }

    private void MustReject(string scenario)
    {
        try { using var unexpected = open(); }
        catch (InvalidDataException ex) when (ex.InnerException is null && !ex.Message.Contains(Folder)) { return; }
        throw new Exception($"{name} verification accepted " + scenario);
    }

    private void ReplaceCopy(string file, params string[] substitutes)
    {
        string path = Path.Combine(Folder, file);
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
            foreach (string other in substitutes)
            {
                File.Delete(path);
                File.Copy(Path.Combine(Folder, other), path);
                MustReject("other architecture or reader");
            }
        }
        finally { File.Move(saved, path, overwrite: true); }
        using var restored = open();
    }

    private void Verify()
    {
        using var package = open();
        foreach (bool x86 in new[] { true, false })
        {
            CheckLaunch(launch(x86), x86);
            CheckImage(x86);
        }
    }

    private void Tamper()
    {
        foreach (bool x86 in new[] { true, false })
        {
            ReplaceCopy(Image(x86), [Image(!x86), .. Readers.Where(reader => reader != this)
                .Select(reader => reader.Image(x86))]);
            ReplaceCopy(Image(x86) + ".config");
        }
        foreach (string extra in new[] { "System.dll", $"Ginger{name}.x86.exe.local", $"Ginger{name}.x64.exe.manifest" })
        {
            string path = Path.Combine(Folder, name, extra);
            using (var unexpected = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                unexpected.Write("fixture"u8);
            try { MustReject("unlisted dependency"); }
            finally { File.Delete(path); }
        }
        Verify();
        Console.WriteLine($"PASS: synthetic x86/x64 PE identity, private launch, missing, corrupt, swapped and extra {name.ToLowerInvariant()} files");
    }

    internal async Task RejectInputs(bool x86, TimeSpan timeout, Func<CancellationToken, GingerReadFrame> create)
    {
        foreach (string fault in new[] { "stale-parent", "architecture", "empty-nonce", "checksum", "truncated", "trailing" })
            await RejectInput(x86, fault, timeout, create);
        foreach (var other in Readers)
            if (other != this) await RejectInput(x86, "other-reader", timeout, create, other);
    }

    private async Task RejectInput(bool x86, string fault, TimeSpan timeout,
        Func<CancellationToken, GingerReadFrame> create, BaselineReaderPackageTests? other = null)
    {
        using var package = open();
        using var lease = new CancellationTokenSource();
        var request = create(lease.Token);
        using var buffer = new MemoryStream();
        request.Claim(timeout);
        await request.SendAsync(new StreamWriter(buffer, new UTF8Encoding(false, true)), default);
        byte[] frame = buffer.ToArray();
        if (frame.Length != 105 || Encoding.ASCII.GetString(frame, 0, 8) != $"UNIXG{name[0]}01")
            throw new Exception($"Invalid initial {name} request");
        switch (fault)
        {
            case "stale-parent": frame[65] ^= 1; break;
            case "architecture": frame[52] ^= 1; break;
            case "empty-nonce": Array.Clear(frame, 8, 16); break;
            case "other-reader": frame[5] = (byte)other!.name[0]; break;
            case "checksum": frame[^1] ^= 1; break;
            case "truncated": frame = frame[..^1]; break;
            case "trailing": frame = [.. frame, 0]; break;
        }
        if (fault is "other-reader" or "stale-parent" or "architecture" or "empty-nonce")
            SHA256.HashData(frame.AsSpan(0, 73)).CopyTo(frame, 73);
        var info = launch(x86);
        CheckLaunch(info, x86);
        using var child = Process.Start(info) ?? throw new Exception("Worker did not start");
        using var limit = new CancellationTokenSource(timeout);
        try
        {
            var output = child.StandardOutput.ReadToEndAsync(limit.Token);
            var error = child.StandardError.ReadToEndAsync(limit.Token);
            await child.StandardInput.BaseStream.WriteAsync(frame, limit.Token);
            child.StandardInput.Close();
            await child.WaitForExitAsync(limit.Token);
            string label = this == Tabs ? "tab" : name.ToLowerInvariant();
            if (child.ExitCode != 1 || (await output).Length != 0 || await error != $"Ginger {label} read failed")
                throw new Exception("Unexpected child response to " + fault);
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
        }
    }

    internal static void Run()
    {
        foreach (var reader in Readers) reader.Verify();
        foreach (var reader in Readers) reader.Tamper();
    }
}
