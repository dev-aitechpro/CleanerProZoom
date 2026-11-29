# Cleaner Neurocode

![CI](https://github.com/dev-aitechpro/CleanerProZoom/actions/workflows/ci.yml/badge.svg)

Утилита очистки Windows с честными статусами: анализ размеров, очистка кэшей и временных папок, свои пути с защитой от случайных потерь.

![Главное окно Cleaner Neurocode](docs/screenshot-main.png)

## Возможности

- **13 встроенных задач очистки**: временные файлы пользователя и Windows, кэш обновлений, Prefetch, кэши шейдеров NVIDIA/AMD, история Проводника, сброс DNS, cleanmgr, очистка корзины, кэши браузеров Chrome/Edge/Firefox.
- **Свои пути**: любая папка; по умолчанию удаляется **в корзину** (восстановимо), «насовсем» — по явному переключению с подтверждением.
- **Показать, что будет удалено** (dry-run): список файлов с размерами и итогами до запуска очистки.
- **Манифест удалений**: режим «насовсем» ведёт журнал фактически удалённых файлов (JSONL) — видно, что именно исчезло, даже если очистку отменили.
- **Отмена операций**: долгий анализ или очистку можно остановить кнопкой «■ ОТМЕНА» — обработанная часть фиксируется честно.
- **Reparse-безопасный обход**: junction, symlink и OneDrive-плейсхолдеры не раскрываются и не удаляются — файлы вне очищаемой папки не пострадают.
- **Честные статусы**: «можно очистить», «чисто», «нужны права администратора», «⏹ отменено», «очищено частично (N не удалено)» — без приукрашивания.
- **История очисток**: журнал сеансов в профиле — когда, сколько освобождено, был ли сеанс отменён.
- **Проверка обновлений**: тихая фоновая сверка с релизами GitHub, пометка со ссылкой при новой версии.
- **Обычная установка**: ставится в профиль пользователя без UAC и без скачивания рантайма (self-contained .NET 8).

## Установка

### Инсталлятор (рекомендуется)

1. Скачайте `CleanerNeurocode_<версия>_Setup.exe` из [Releases](https://github.com/dev-aitechpro/CleanerProZoom/releases).
2. Запустите — установка пройдёт в профиль пользователя (`%LOCALAPPDATA%\Programs\Cleaner Neurocode`), ярлык появится в меню «Пуск».

### Портативная версия

1. Скачайте `CleanerNeurocode_<версия>_Portable.zip` из [Releases](https://github.com/dev-aitechpro/CleanerProZoom/releases).
2. Распакуйте в любую папку и запустите `CleanerNeurocode.exe`.

## Требования

- Windows 10 или новее (x64).
- Ничего устанавливать дополнительно не нужно — .NET 8 встроен в поставку.

## Сборка из исходников

```bash
dotnet build CleanerProWPF/CleanerProWPF.csproj -c Release
dotnet test CleanerProWPF.Tests/CleanerProWPF.Tests.csproj -c Release
```

Артефакты (нужен [NSIS](https://nsis.sourceforge.io/)):

```bash
powershell -File installer/build-installer.ps1   # инсталлятор
powershell -File Build-Portable.ps1              # портативка (после build-installer)
```

## Ссылки

- [Telegram](https://t.me/dev_aitech)
- [GitHub](https://github.com/dev-aitechpro)
- [Boosty — поддержать](https://boosty.to/kpavels1997/donate)

---

## Лицензия

[MIT](LICENSE) © 2026 Нейрокод (Dev_Ai Tech)
