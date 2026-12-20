using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace KeepPC.Tests;

public sealed class EmbeddedCliTests
{
    [Test]
    public async Task FrameworkExecutableContainsTheReleasedCli()
    {
        var package = await ReleasePackage.LoadAsync(portable: false);
        string managed = Path.GetFullPath("../../desktop-framework/bin/KeepPC.Wpf/release_win-x64/KeepPC.Desktop.dll",
            package.Folder);
        if (!File.Exists(managed)) { Skip.Test("Requires the local framework build from publish.ps1 -Package."); return; }

        string name = Path.ChangeExtension(package.Variant.AssetName, ".exe");
        var executable = await File.ReadAllBytesAsync(Path.Combine(package.Folder, name));
        var assembly = await File.ReadAllBytesAsync(managed);
        int start = executable.AsSpan().IndexOf(assembly);
        await Assert.That(start).IsGreaterThan(0);

        // Inspect the exact module inside the single-file app without loading executable code.
        using var module = new MemoryStream(executable, start, assembly.Length, writable: false);
        using var pe = new PEReader(module);
        var metadata = pe.GetMetadataReader();
        var resource = metadata.ManifestResources.Select(metadata.GetManifestResource)
            .Single(r => r.Implementation.IsNil && metadata.GetString(r.Name) == "keeppc.exe.br");
        var resources = pe.PEHeaders.CorHeader!.ResourcesDirectory;
        var section = pe.GetSectionData(checked(resources.RelativeVirtualAddress + (int)resource.Offset));
        var reader = section.GetReader();
        int length = reader.ReadInt32();
        using var compressed = new MemoryStream(reader.ReadBytes(length), writable: false);
        using var embedded = new BrotliStream(compressed, CompressionMode.Decompress);
        using var cli = File.OpenRead(Path.Combine(package.Folder, "keeppc.exe"));
        var actual = await SHA256.HashDataAsync(embedded);
        var expected = await SHA256.HashDataAsync(cli);
        await Assert.That(Convert.ToHexString(actual)).IsEqualTo(Convert.ToHexString(expected))
            .Because("The embedded CLI must match the standalone keeppc.exe from the same package");
    }
}
