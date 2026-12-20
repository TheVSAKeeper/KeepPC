using KeepPC.Wpf;

namespace KeepPC.Tests;

public sealed class LaunchPurposeTests
{
    [Test]
    [Arguments("dotnet", @"""C:\Program Files\dotnet\dotnet.exe"" build ""D:\source\My Tool\My Tool.csproj"" -c Release", "My Tool · Сборка")]
    [Arguments("dotnet", @"dotnet run --project C:\dev\Editor.fsproj -- --token hidden", "Editor · Запуск")]
    [Arguments("dotnet", "dotnet test -c Release tests/Tool.Tests.csproj --filter secret", "Tool.Tests · Тесты")]
    [Arguments("dotnet", "dotnet watch run --project=src/Работа.csproj -- --password secret", "Работа · Автозапуск")]
    [Arguments("dotnet", @"dotnet publish --solution=C:\src\Example.slnx", "Example · Публикация")]
    [Arguments("dotnet", @"dotnet exec --depsfile C:\dev\app.deps.json C:\dev\App.dll private", "App.dll · Запуск")]
    [Arguments("dotnet", @"dotnet C:\dev\Server.dll --key secret", "Server.dll · Запуск")]
    [Arguments("dotnet", @"dotnet build --property:Value=secret.csproj", "Сборка")]
    [Arguments("dotnet", "dotnet run -- --project hidden.csproj", "Запуск")]
    [Arguments("dotnet", "dotnet run --password hidden.csproj", "Запуск")]
    [Arguments("dotnet", "dotnet run --project .", "Запуск")]
    [Arguments("node", @"node --enable-source-maps ""D:\dir\my server.mjs"" --key hidden", "my server.mjs · Запуск")]
    [Arguments("python", @"PYTHON.EXE -u D:\tests\reader.py --file hidden.py", "reader.py · Запуск")]
    [Arguments("python", "python -m http.server 1234", "http.server · Модуль")]
    [Arguments("pwsh", @"pwsh -NoLogo -NoProfile -File C:\work\verify.ps1 -Token hidden", "verify.ps1 · Запуск")]
    [Arguments("powershell", @"powershell.exe -nop -file .\sync.ps1 -Password hidden", "sync.ps1 · Запуск")]
    [Arguments("java", @"java -jar C:\Tools\runner.jar secret", "runner.jar · Запуск")]
    public async Task OnlyRecognizedTargetAndActivityAreKept(string host, string line, string expected)
    {
        await Assert.That(LaunchPurpose.Read(host, line)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("cmd", "cmd /c echo hidden.cmd")]
    [Arguments("dotnet", "dotnet --flag hidden.dll")]
    [Arguments("dotnet", "dotnet --info")]
    [Arguments("dotnet", "other.exe hidden.dll")]
    [Arguments("dotnet", "dotnet --token=hidden.dll")]
    [Arguments("dotnet", @"dotnet ""C:\private\password=hidden.dll""")]
    [Arguments("dotnet", "dotnet https://host/private/App.dll")]
    [Arguments("dotnet", @"dotnet @C:\private\response.dll")]
    [Arguments("pwsh", "pwsh -Command hidden.ps1")]
    [Arguments("pwsh", "pwsh -EncodedCommand secret")]
    [Arguments("pwsh", "pwsh -file hidden.ps1?key=secret")]
    [Arguments("node", "node -e hidden.js")]
    [Arguments("node", "node --auth secret.js")]
    [Arguments("python", "python -c hidden.py")]
    [Arguments("python", "python -m http?key=hidden")]
    [Arguments("python", "python -m")]
    [Arguments("python", "python -")]
    [Arguments("python", "python a\u202eb.py")]
    [Arguments("python", "python a.py\0ignored")]
    [Arguments("java", "java -Dsecret=hidden.jar")]
    public async Task UnknownOrInlineArgumentsNeverBecomeLabels(string host, string line)
    {
        await Assert.That(LaunchPurpose.Read(host, line)).IsNull();
    }
}
