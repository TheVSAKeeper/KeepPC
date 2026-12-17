# Как помочь KeepPC

Для описания ошибки укажи версию Windows, версию KeepPC, выбранный интервал и шаги воспроизведения.
Для расхождений в показаниях сравни один и тот же интервал и подпиши единицы.
Удали из примеров имена пользователей, адреса, ключи и полные командные строки.
Об уязвимостях читай в [SECURITY.md](SECURITY.md).

## Лицензия

Собственные исходники KeepPC распространяются по [лицензии MIT](LICENSE).
Для пакетов KeepShell и других зависимостей действуют их собственные лицензии.

## Сборка

Используй Windows x64, PowerShell 7 и .NET SDK 11 из [global.json](global.json).
Для NativeAOT нужны MSVC x64 и Windows SDK. Запускай команды из корня проекта.

```powershell
./verify.ps1
dotnet msbuild tools/quality.proj -t:NativeAot
./publish.ps1 -Package
```

Первая команда проверяет зафиксированные зависимости, сборку, тесты TUnit, справку CLI и форматирование.
Вторая проверяет нативную сборку на снимке и сравнении. Третья создаёт комплект в `bin/releases/`.
Для создания локальных ярлыков служит `./publish.ps1 -Shortcut`. Предварительно сохрани историю и закрой окно.

## Изменения

Вместе с каждой новой функцией добавь строку в [реестр](FEATURES.md). При изменении поведения обнови существующую запись. Сохрани уникальный код, опиши результат для пользователя и укажи «В разработке». При выпуске замени этот статус номером версии. Для команд и выбираемых столбцов используй `cli.<имя>` и `column.<ключ>`. `verify.ps1` сверяет эти группы с кодом. Остальные разделы проверь при ревью.

- В `KeepPC.Core` находятся расчёты, в `KeepPC.Windows` – сбор данных Windows.
- `KeepPC.Monitor` отвечает за историю и обмен между процессами.
- `KeepPC.Updates` определяет состав установки. Механизм замены файлов предоставляет KeepShell.
- `KeepPC.Cli` и `KeepPC.Wpf` отвечают за представление одних и тех же измерений.

Добавь проверку воспроизводимого случая. Для нового счётчика проверь первый замер, пропуски и ноль.
Для изменения окна приложи обезличенный снимок. Проверь узкое окно и увеличенный текст.
В описании PR укажи, что наблюдал пользователь, что теперь происходит и как это проверено.

## Проверка интерфейса

Собери демонстрационный файл истории без личных данных. При работающем сборщике
`./publish/keeppc.exe history --json` показывает его структуру.
Не добавляй исходную выгрузку компьютера в Git.

```powershell
./publish/desktop/KeepPC.Desktop.exe --gallery demo.json bin/gallery --themes keeppc --size 530x620 --font-scale 1.25
```

Проверь `gallery.html`, `smoke-checks.json` и `binding-errors.json`.
Для замера нагрузки доступен режим `--measure <секунды> <новый-файл.json>`.
Убедись, что номер замера увеличивается, и укажи, какое приложение владело сборщиком.

## Зависимости и анализаторы

Версии пакетов хранятся в `Directory.Packages.props`, локальные пакеты KeepShell – в `packages/`.
Для изменений используй `dotnet package add` и `dotnet package update`.
С SDK 11.0.101 проверен Roslyn 5.12.0 для анализатора. Версия 5.13.0 вызывает CS9057.

```powershell
dotnet package list --project KeepPC.slnx --outdated
dotnet package list --project KeepPC.slnx --vulnerable --include-transitive
dotnet restore src/KeepPC.Cli -r win-x64 -p:KeepPCNative=true --artifacts-path bin/native
dotnet restore src/KeepPC.Wpf -r win-x64 -p:KeepPCRelease=true --artifacts-path bin/desktop
```

Для автоматических исправлений запусти `dotnet msbuild tools/quality.proj -t:Fix` и проверь разницу.
Рукописный C# ограничен 500 строками на файл. Выделяй отдельные обязанности в типы.
Анализатор отличает сгенерированные части XAML и JSON от ручного разделения одного типа.

Цель `Check` вызывает `verify.ps1`. Для сравнения затрат процессора и памяти используй `dotnet msbuild tools/quality.proj -t:Benchmark`. Результаты BenchmarkDotNet сохраняются в `bin/benchmarks/`.

## Подготовка выпуска

1. Согласуй `VersionPrefix` в `Directory.Build.props` с заголовками в [CHANGELOG.md](CHANGELOG.md) и [CHANGELOG.en.md](CHANGELOG.en.md).
2. Выполни `./verify.ps1` и `./publish.ps1 -Package`.
3. Запусти `./.github/release-notes.ps1`. Проверь `bin/release-body.md`, имена файлов и SHA-256.
4. Для заранее подготовленного тега `vX.Y.Z` владелец может вручную запустить workflow Release с ветки `master`. Он создаёт черновик. Перед публикацией проверь обе языковые версии и ссылки.
