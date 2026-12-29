using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using static KeepPC.Benchmarks.Probes.ProbeProcess;

namespace KeepPC.Benchmarks.Probes;

internal sealed record WindowsToolchain(string Vc, string Kits, string Sdk)
{
    internal string Compiler => Path.Combine(Vc, "bin/Hostx64/x64/cl.exe");

    internal static WindowsToolchain? Find(ProbeRun run, bool graphicsHeaders = false)
    {
        var tools = Locate(graphicsHeaders);
        if (tools == null)
            run.Unavailable("Для проверки нужны MSVC x64 и Windows SDK.");
        else
            run.Record("toolchain", new { Msvc = Path.GetFileName(tools.Vc), tools.Sdk });
        return tools;
    }

    private static WindowsToolchain? Locate(bool graphicsHeaders)
    {
        string locator = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !File.Exists(locator) ||
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows Kits\Installed Roots",
                "KitsRoot10", null) is not string kits) return null;
        string vs = Execute(Command(locator, "-latest", "-products", "*", "-requires",
            "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath", "-utf8")).Trim();
        if (vs.Length == 0 || !Directory.Exists(Path.Combine(kits, "Include"))) return null;
        string version = File.ReadAllText(Path.Combine(vs, "VC/Auxiliary/Build/Microsoft.VCToolsVersion.default.txt")).Trim();
        string vc = Path.Combine(vs, "VC/Tools/MSVC", version);
        var sdk = new DirectoryInfo(Path.Combine(kits, "Include")).EnumerateDirectories()
            .Where(d => Version.TryParse(d.Name, out _) &&
                (!graphicsHeaders || File.Exists(Path.Combine(d.FullName, "shared/d3dkmthk.h"))) &&
                File.Exists(Path.Combine(d.FullName, "um/windows.h")) && File.Exists(Path.Combine(d.FullName, "ucrt/stdio.h")))
            .MaxBy(d => Version.Parse(d.Name));
        return sdk == null ? null : new(vc, kits, sdk.Name);
    }

    internal void Build(ProbeBuild workspace, string directory, string file, params string[] arguments)
    {
        var start = Command(file, arguments);
        start.WorkingDirectory = directory;
        string temporary = Directory.CreateDirectory(Path.Combine(workspace.Folder, "temp")).FullName;
        start.Environment["TEMP"] = temporary;
        start.Environment["TMP"] = temporary;
        start.Environment["UseSharedCompilation"] = "false";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        string include = Path.Combine(Kits, "Include", Sdk);
        string lib = Path.Combine(Kits, "Lib", Sdk);
        start.Environment["PATH"] = string.Join(';', Path.GetDirectoryName(Compiler), Path.Combine(Kits, "bin", Sdk, "x64"),
            Path.GetDirectoryName(Dotnet), start.Environment["PATH"]);
        start.Environment["LIB"] = $@"{Vc}\lib\x64;{lib}\ucrt\x64;{lib}\um\x64";
        start.Environment["INCLUDE"] = $@"{Vc}\include;{include}\ucrt;{include}\um;{include}\shared";
        Console.WriteLine(Execute(start));
    }
}
