using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using KeepPC.Updates;
using KeepShell.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace KeepPC.Cli;

internal static class UpdateCommand
{
    public static async Task<int> RunAsync(string[] args, bool json)
    {
        if (args is not [_, "status" or "check" or "install", ..] ||
            args.Length > 3 || (args.Length == 3 && !json))
            throw new ArgumentException("Используйте keeppc update status, check или install с необязательным --json.", nameof(args));

        var path = Environment.ProcessPath ?? throw new InvalidOperationException("Не найден файл CLI.");
        var installation = ProductInstallation.FromCli(path);
        var desktop = ProductInstallation.VersionOf(installation.Desktop);
        var cli = RuntimeFeature.IsDynamicCodeSupported
            ? UpdateEnvironment.ResolveCurrentVersion(typeof(UpdateCommand).Assembly)
            : ProductInstallation.VersionOf(path)!;
        var current = desktop != null && desktop > cli ? desktop : cli;
        var services = new ServiceCollection();
        installation.Register(services, new UpdateEnvironment(desktop == null ? UpdateKind.SingleFile : UpdateKind.Directory,
            installation.SelfContained, current, executablePath: path));
        using var provider = services.BuildServiceProvider();
        var installer = provider.GetRequiredService<ComponentInstaller>();
        var pending = installer.ReadPending();
        var result = new UpdateStatus(cli.ToString(3), desktop?.ToString(3),
            desktop == null || UpdateVersioning.Normalize(desktop) == UpdateVersioning.Normalize(cli),
            PendingVersion(pending), null, "status");

        if (args[1] == "status") return Print(result, json);
        if (args[1] == "install" && RuntimeFeature.IsDynamicCodeSupported)
            throw new InvalidOperationException("Для установки используйте автономный CLI из выпуска KeepPC.");

        if (args[1] == "install") installer.FinalizeInstallation();
        if (pending == null || args[1] == "check")
        {
            var checker = provider.GetRequiredService<UpdateChecker>();
            var candidate = await checker.CheckAsync(null, CancellationToken.None).ConfigureAwait(false);
            result = result with { Available = candidate?.Version.ToString(3), State = candidate == null ? "no-update" : "available" };
            if (candidate == null || args[1] == "check") return Print(result, json);
            pending = await provider.GetRequiredService<IUpdateInstaller>().PrepareAsync(candidate, null, CancellationToken.None).ConfigureAwait(false);
        }

        if (!installer.Apply())
        {
            var remaining = installer.ReadPending();
            return Print(result with { Pending = PendingVersion(remaining), State = remaining == null ? "no-update" : "pending" }, json);
        }

        // Windows can still return version resources from the running, renamed image.
        var installed = UpdateVersioning.FormatForDisplay(pending.Version);
        return Print(result with
        {
            State = "installed",
            Pending = null,
            Compatible = true,
            Available = null,
            Desktop = desktop == null ? null : installed,
            Cli = installed
        }, json);
    }

    private static string? PendingVersion(PendingUpdate? pending) =>
        pending == null ? null : UpdateVersioning.FormatForDisplay(pending.Version);

    private static int Print(UpdateStatus result, bool json)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, UpdateJson.Default.UpdateStatus));
            return 0;
        }
        Console.WriteLine($"CLI {result.Cli}  ·  Окно {result.Desktop ?? "не установлено"}");
        if (!result.Compatible) Console.WriteLine("Версии компонентов различаются.");
        if (result.Pending != null) Console.WriteLine($"Подготовлено обновление {result.Pending}. Закройте окно KeepPC для установки.");
        if (result.Available != null) Console.WriteLine($"Доступна версия {result.Available}.");
        if (result.State == "no-update") Console.WriteLine("Новых выпусков не найдено.");
        if (result.State == "installed") Console.WriteLine("Обновление установлено.");
        return 0;
    }
}

internal sealed record UpdateStatus(string Cli, string? Desktop, bool Compatible, string? Pending, string? Available, string State);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(UpdateStatus))]
internal sealed partial class UpdateJson : JsonSerializerContext;
