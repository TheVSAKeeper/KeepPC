## Скачать

**Для большинства пользователей** подойдёт Portable ZIP. Распакуй архив в отдельную папку и запусти `KeepPC.Desktop.exe`. Оба ZIP подходят и для установки, и для автоматического обновления.

| Windows x64 | Скачать | Что входит |
| --- | --- | --- |
| **KeepPC Portable** | [![Portable ZIP](https://img.shields.io/badge/Portable_ZIP-8957e5)](__REPO__/releases/download/v__VERSION__/KeepPC-v__VERSION__-win-x64-portable.zip) | Окно, CLI и .NET 11 |
| KeepPC · .NET 11 | [![EXE](https://img.shields.io/badge/EXE-2ea44f)](__REPO__/releases/download/v__VERSION__/KeepPC-v__VERSION__-win-x64.exe) | При первом запуске извлекает CLI в профиль пользователя |
| KeepPC · .NET 11 | [![ZIP](https://img.shields.io/badge/ZIP-1f6feb)](__REPO__/releases/download/v__VERSION__/KeepPC-v__VERSION__-win-x64.zip) | Окно и CLI рядом в одной папке |
| CLI · NativeAOT | [![CLI EXE](https://img.shields.io/badge/CLI_EXE-2ea44f)](__REPO__/releases/download/v__VERSION__/keeppc.exe) | Автономный инструмент для терминала и агентов |

Для обычных EXE и ZIP нужен [.NET 11 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/11.0). Для EXE выбери папку с правом записи. Portable ZIP и отдельный CLI работают без установки .NET.

[Контрольные суммы SHA-256](__REPO__/releases/download/v__VERSION__/SHA256SUMS.txt) · [Манифест](__REPO__/releases/download/v__VERSION__/update-manifest.json) · [Руководство](__REPO__/blob/v__VERSION__/GUIDE.md)

Сверь вывод `Get-FileHash .\KeepPC* -Algorithm SHA256` с файлом сумм. Перед закрытием монитора сохрани нужную историю.

## Статистика

Этот выпуск [![Загрузки версии](https://img.shields.io/github/downloads/__SLUG__/v__VERSION__/total?label=&color=2ea44f)](__REPO__/releases/tag/v__VERSION__) · Все версии [![Всего загрузок](https://img.shields.io/github/downloads/__SLUG__/total?label=&color=1f6feb)](__REPO__/releases)
