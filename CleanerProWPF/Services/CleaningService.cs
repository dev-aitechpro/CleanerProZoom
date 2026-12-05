using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace CleanerProWPF.Services
{
        /// <summary>
        /// Результат Анализа одной Задачи очистки.
        /// </summary>
        public class TaskAnalysisResult
        {
            public int TaskId { get; init; }
            public long Size { get; init; }
            public bool Failed { get; init; }
            /// <summary>Анализ не удался из-за отказа доступа — нужны права администратора.</summary>
            public bool Denied { get; init; }
            /// <summary>Путь не существует (например, папка удалена).</summary>
            public bool Missing { get; init; }
            /// <summary>Сколько reparse-ссылок (junction, symlink, OneDrive) пропущено при обходе.</summary>
            public int SkippedLinks { get; init; }
            /// <summary>Операция отменена пользователем (размер — обработанная часть).</summary>
            public bool Cancelled { get; init; }
        }

    /// <summary>
    /// Результат Очистки одной Задачи очистки.
    /// </summary>
    public class TaskCleanResult
    {
        public int TaskId { get; init; }
        public bool Cleaned { get; init; }
        public long RemainingBytes { get; init; }
        public int FailedFiles { get; init; }
        /// <summary>Сколько reparse-ссылок (junction, symlink, OneDrive) пропущено при очистке.</summary>
        public int SkippedLinks { get; init; }
        /// <summary>Часть каталога нечитаема (нужны права администратора) — удалено не всё.</summary>
        public bool Denied { get; init; }
        /// <summary>Операция отменена пользователем: удалённое посчитано, остаток виден.</summary>
        public bool Cancelled { get; init; }
    }

    /// <summary>
    /// Данные для блока «Состояние системы».
    /// </summary>
    public class SystemStatusInfo
    {
        public string StatusText { get; init; } = "";
        public string StatusColor { get; init; } = "";
        public string StatusIcon { get; init; } = "";
        public string Details { get; init; } = "";
    }

    /// <summary>
    /// Одна запись манифеста удалений (JSONL): путь + время.
    /// </summary>
    public class DeletionManifestEntry
    {
        public string Path { get; set; }
        public DateTime TimeUtc { get; set; }
    }

    /// <summary>
    /// Инкрементальный JSONL-манифест удалений «насовсем» (v1.2 тикет 05):
    /// каждая запись пишется сразу после удаления файла — отменённая или
    /// частичная очистка фиксирует фактический итог. Сбой журнала
    /// не роняет очистку (очистка важнее журнала).
    /// </summary>
    internal sealed class DeletionManifest : IDisposable
    {
        private readonly StreamWriter _writer;

        private DeletionManifest(StreamWriter writer)
        {
            _writer = writer;
        }

        /// <summary>
        /// Создаёт манифест; overrideDir — каталог для тестов,
        /// null — стандартный каталог в профиле пользователя. null-результат — журнал недоступен.
        /// </summary>
        public static DeletionManifest TryCreate(string overrideDir)
        {
            try
            {
                var dir = string.IsNullOrEmpty(overrideDir)
                    ? Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "Cleaner Neurocode",
                        "deletions")
                    : overrideDir;
                Directory.CreateDirectory(dir);

                var path = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".jsonl");
                int suffix = 1;
                // Гонка двух одновременных очисток в одну секунду: проигравший получает
                // null-манифест молча — приемлемо, очистка важнее журнала
                while (File.Exists(path))
                    path = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + $"-{suffix++}.jsonl");

                var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                return new DeletionManifest(new StreamWriter(stream, new System.Text.UTF8Encoding(false)));
            }
            catch
            {
                return null; // повреждённый/недоступный каталог не роняет очистку
            }
        }

        /// <summary>Фиксирует один фактически удалённый путь (пишется и сбрасывается сразу).</summary>
        public void Record(string path)
        {
            try
            {
                var entry = System.Text.Json.JsonSerializer.Serialize(
                    new DeletionManifestEntry { Path = path, TimeUtc = DateTime.UtcNow });
                _writer.WriteLine(entry);
                _writer.Flush();
            }
            catch
            {
                // Очистка важнее журнала
            }
        }

        public void Dispose()
        {
            try { _writer?.Dispose(); } catch { }
        }
    }

    /// <summary>Одна запись dry-run «что будет удалено» (v1.2 тикет 06).</summary>
    public class DeletionPreviewEntry
    {
        public string Path { get; init; }
        public long Size { get; init; }
        /// <summary>Reparse-ссылка: не удаляется, не раскрывается.</summary>
        public bool IsLink { get; init; }
    }

    /// <summary>
    /// Результат dry-run: список записей (до 200) и полные итоги.
    /// </summary>
    public class DeletionPreview
    {
        public List<DeletionPreviewEntry> Entries { get; init; } = new List<DeletionPreviewEntry>();
        /// <summary>Общее число записей — даже если в списке только часть.</summary>
        public int TotalEntries { get; init; }
        /// <summary>Суммарный размер удаляемого — по всем записям, не только по списку.</summary>
        public long TotalBytes { get; init; }
        public bool Failed { get; init; }
        public bool Missing { get; init; }
    }

    /// <summary>
    /// Один шов для логики Задач очистки: Анализ, Очистка, Состояние системы.
    /// Окно только вызывает методы и рисует результат.
    /// </summary>
    public class CleaningService
    {
        /// <summary>Псевдопуть встроенной Задачи очистки «Очистка корзины».</summary>
        public const string RecycleBinPath = "recycle://";

        // Псевдопути кэшей браузеров (v1.3 тикет 01)
        public const string ChromeCachePath = "chrome-cache://";
        public const string EdgeCachePath = "edge-cache://";
        public const string FirefoxCachePath = "firefox-cache://";

        private static readonly string[] BrowserCacheSubDirs = { "Cache", "Code Cache", "GPUCache" };

        /// <summary>Это псевдопуть кэша браузера?</summary>
        public static bool IsBrowserCacheTask(string path)
        {
            var p = path?.Trim();
            return string.Equals(p, ChromeCachePath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, EdgeCachePath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p, FirefoxCachePath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Это псевдопуть встроенной задачи (корзина или кэш браузера)?</summary>
        public static bool IsBuiltInPseudoPath(string path)
        {
            return IsRecycleBinTask(path) || IsBrowserCacheTask(path);
        }

        /// <summary>Это путь встроенной задачи «Очистка корзины»?</summary>
        public static bool IsRecycleBinTask(string path)
        {
            return string.Equals(path?.Trim(), RecycleBinPath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Анализ: подсчёт размера содержимого пути без удаления.
        /// Отмена (ct) между файлами и каталогами возвращает обработанную часть (Cancelled=true).
        /// </summary>
        public TaskAnalysisResult Analyze(int taskId, string path, CancellationToken ct = default)
        {
            var resolved = ResolvePath(path);

            // Встроенная задача «Очистка корзины»: суммарный размер корзины текущего пользователя
            if (IsRecycleBinTask(resolved))
            {
                if (TryReadRecycleBin(out var binBytes, out _))
                    return new TaskAnalysisResult { TaskId = taskId, Size = binBytes };
                return new TaskAnalysisResult { TaskId = taskId, Size = 0, Failed = true };
            }

            // Кэш браузера: сумма по всем профилям; нет браузера — честное «чисто»
            if (IsBrowserCacheTask(resolved))
            {
                long total = 0;
                int links = 0;
                bool anyDenied = false;
                bool cancelled = false;
                foreach (var dir in GetBrowserCacheDirectories(resolved))
                {
                    var dirWalk = Walk(dir, null, ct);
                    total += dirWalk.Size;
                    links += dirWalk.SkippedLinks;
                    if (dirWalk.Denied)
                        anyDenied = true;
                    if (dirWalk.Cancelled)
                    {
                        cancelled = true;
                        break;
                    }
                }
                return new TaskAnalysisResult
                {
                    TaskId = taskId,
                    Size = total,
                    Failed = false,
                    Denied = anyDenied && total == 0,
                    SkippedLinks = links,
                    Cancelled = cancelled
                };
            }

            if (!Directory.Exists(resolved))
                return new TaskAnalysisResult { TaskId = taskId, Size = 0, Failed = true, Missing = true };

            // Ссылка как сам путь: содержимое цели не перечисляется.
            if (IsReparsePoint(resolved))
                return new TaskAnalysisResult { TaskId = taskId, Size = 0, SkippedLinks = 1 };

            var walk = Walk(resolved, null, ct);
            // Всё, что удалось прочитать, — считаем; «нужны права» только если нечитаемо всё
            var denied = walk.Denied && walk.Size == 0;
            return new TaskAnalysisResult
            {
                TaskId = taskId,
                Size = walk.Size,
                Failed = false,
                Denied = denied,
                SkippedLinks = walk.SkippedLinks,
                Cancelled = walk.Cancelled
            };
        }

        /// <summary>
        /// Очистка: удаление содержимого пути, рекурсивно; сама папка сохраняется.
        /// permanent=true — насовсем (кэши); permanent=false — в корзину (Свои пути по умолчанию).
        /// Возвращает остаток и число неудалённых файлов.
        /// </summary>
        public TaskCleanResult Clean(int taskId, string path, bool permanent = true, CancellationToken ct = default)
        {
            var resolved = ResolvePath(path);

            // Встроенная задача «Очистка корзины»: опустошение без повышения прав,
            // независимо от режима «насовсем/в корзину». Отмена до начала — ничего не делаем.
            if (IsRecycleBinTask(resolved))
            {
                if (ct.IsCancellationRequested)
                    return new TaskCleanResult { TaskId = taskId, Cleaned = false, Cancelled = true };
                if (!EmptyRecycleBin())
                    throw new InvalidOperationException("Не удалось опустошить корзину");
                return new TaskCleanResult { TaskId = taskId, Cleaned = true, RemainingBytes = 0 };
            }

            // Кэш браузера: очистка содержимого кэш-папок всех профилей, один манифест на сеанс
            if (IsBrowserCacheTask(resolved))
                return CleanBrowserCache(taskId, resolved, ct);

            if (!Directory.Exists(resolved))
                return new TaskCleanResult { TaskId = taskId, Cleaned = false };

            // Ссылка как сам путь: не заходим внутрь, цель остаётся нетронутой.
            if (IsReparsePoint(resolved))
                return new TaskCleanResult { TaskId = taskId, Cleaned = false, SkippedLinks = 1 };

            return permanent
                ? CleanPermanent(taskId, resolved, ct)
                : CleanToRecycleBin(taskId, resolved, ct);
        }

        /// <summary>Каталог манифеста удалений; null — стандартный в профиле. Переопределяется в тестах.</summary>
        internal string DeletionDirectory { get; set; }

        /// <summary>База каталогов браузеров (%LOCALAPPDATA%); переопределяется в тестах.</summary>
        internal string BrowserDataDirectory { get; set; }

        /// <summary>
        /// Каталоги кэша браузера по псевдопути: все установленные профили,
        /// только кэш-подкаталоги. Браузер отсутствует — пустой список («чисто»).
        /// </summary>
        private IEnumerable<string> GetBrowserCacheDirectories(string pseudoPath)
        {
            var baseDir = BrowserDataDirectory
                ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            var p = pseudoPath?.Trim() ?? "";
            if (string.Equals(p, FirefoxCachePath, StringComparison.OrdinalIgnoreCase))
            {
                // Firefox: %LOCALAPPDATA%\Mozilla\Firefox\Profiles\<профиль>\cache2
                var profilesRoot = Path.Combine(baseDir, "Mozilla", "Firefox", "Profiles");
                if (Directory.Exists(profilesRoot))
                {
                    foreach (var profile in Directory.EnumerateDirectories(profilesRoot))
                    {
                        var cache2 = Path.Combine(profile, "cache2");
                        if (Directory.Exists(cache2))
                            yield return cache2;
                    }
                }
                yield break;
            }

            string vendor, product;
            if (string.Equals(p, ChromeCachePath, StringComparison.OrdinalIgnoreCase))
            {
                vendor = "Google";
                product = "Chrome";
            }
            else if (string.Equals(p, EdgeCachePath, StringComparison.OrdinalIgnoreCase))
            {
                vendor = "Microsoft";
                product = "Edge";
            }
            else
            {
                yield break;
            }

            var userData = Path.Combine(baseDir, vendor, product, "User Data");
            if (!Directory.Exists(userData))
                yield break;

            foreach (var profile in EnumerateProfileDirs(userData))
            {
                foreach (var sub in BrowserCacheSubDirs)
                {
                    var dir = Path.Combine(profile, sub);
                    if (Directory.Exists(dir))
                        yield return dir;
                }
            }
        }

        /// <summary>Каталоги профилей Chromium: Default и Profile N.</summary>
        private static IEnumerable<string> EnumerateProfileDirs(string userData)
        {
            foreach (var dir in Directory.EnumerateDirectories(userData))
            {
                var name = Path.GetFileName(dir);
                if (string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                    yield return dir;
            }
        }

        /// <summary>Накопитель итогов очистки «насовсем» одного или нескольких каталогов.</summary>
        private sealed class CleanAccumulator
        {
            public long Remaining;
            public int Failed;
            public int Skipped;
            public bool Denied;
            public bool Cancelled;
        }

        /// <summary>
        /// Ядро очистки «насовсем» одного каталога: обход с удалением (запись в манифест
        /// только фактически удалённых) + снос пустых подпапок глубже-раньше.
        /// Остаток при отмене измеряет вызывающий.
        /// </summary>
        private void CleanPermanentPath(string resolved, CancellationToken ct, DeletionManifest manifest, CleanAccumulator acc)
        {
            var walk = Walk(resolved, (file, length) =>
            {
                try
                {
                    File.Delete(file);
                    manifest?.Record(file);
                }
                catch
                {
                    acc.Failed++;
                    acc.Remaining += length;
                }
            }, ct);

            acc.Skipped += walk.SkippedLinks;
            if (walk.Denied)
                acc.Denied = true;

            if (walk.Cancelled)
            {
                acc.Cancelled = true;
                return;
            }

            // Пустые подпапки тоже убираются, корень остаётся; ссылки в SubDirectories
            // не входят — ни цель, ни сама ссылка не затрагиваются.
            foreach (var sub in walk.SubDirectories.OrderByDescending(d => d.Length))
            {
                try
                {
                    Directory.Delete(sub, false);
                }
                catch
                {
                    // Несносимая папка (неснятый файл, блокировка) — считаем отказ (паритет v1.1)
                    acc.Failed++;
                }
            }
        }

        private TaskCleanResult CleanPermanent(int taskId, string resolved, CancellationToken ct)
        {
            using (var manifest = DeletionManifest.TryCreate(DeletionDirectory))
            {
                var acc = new CleanAccumulator();
                CleanPermanentPath(resolved, ct, manifest, acc);

                long remaining;
                if (acc.Cancelled)
                {
                    // Отмена: честный остаток — размер того, что фактически осталось на диске
                    var residual = Walk(resolved);
                    remaining = residual.Size;
                    if (residual.Denied)
                        acc.Denied = true;
                }
                else
                {
                    remaining = acc.Remaining;
                }

                return new TaskCleanResult
                {
                    TaskId = taskId,
                    Cleaned = true,
                    RemainingBytes = remaining,
                    FailedFiles = acc.Failed,
                    SkippedLinks = acc.Skipped,
                    Denied = acc.Denied,
                    Cancelled = acc.Cancelled
                };
            }
        }

        /// <summary>Очистка кэша браузера: все профили за один сеанс, один манифест.</summary>
        private TaskCleanResult CleanBrowserCache(int taskId, string pseudoPath, CancellationToken ct)
        {
            var dirs = GetBrowserCacheDirectories(pseudoPath).ToList();
            using (var manifest = DeletionManifest.TryCreate(DeletionDirectory))
            {
                var acc = new CleanAccumulator();
                foreach (var dir in dirs)
                {
                    CleanPermanentPath(dir, ct, manifest, acc);
                    if (acc.Cancelled)
                        break;
                }

                long remaining;
                if (acc.Cancelled)
                {
                    // Отмена: остаток — фактическое содержимое всех кэш-каталогов после остановки
                    remaining = 0;
                    foreach (var dir in dirs)
                    {
                        var residual = Walk(dir);
                        remaining += residual.Size;
                        if (residual.Denied)
                            acc.Denied = true;
                    }
                }
                else
                {
                    remaining = acc.Remaining;
                }

                return new TaskCleanResult
                {
                    TaskId = taskId,
                    Cleaned = true,
                    RemainingBytes = remaining,
                    FailedFiles = acc.Failed,
                    SkippedLinks = acc.Skipped,
                    Denied = acc.Denied,
                    Cancelled = acc.Cancelled
                };
            }
        }

        private TaskCleanResult CleanToRecycleBin(int taskId, string resolved, CancellationToken ct)
        {
            long remaining = 0;
            int failedFiles = 0;
            int skippedLinks = 0;
            bool denied = false;
            bool cancelled = false;

            var entries = Directory.GetFileSystemEntries(resolved);
            for (int i = 0; i < entries.Length; i++)
            {
                // Отмена между элементами: остаток — размер ещё не обработанных
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    for (int j = i; j < entries.Length; j++)
                    {
                        if (IsReparsePoint(entries[j]))
                        {
                            skippedLinks++;
                            continue;
                        }
                        var (restSize, restDenied) = GetEntrySize(entries[j]);
                        if (restDenied)
                            denied = true;
                        remaining += restSize;
                    }
                    break;
                }

                // Ссылка не удаляется (цель должна уцелеть) и учитывается отдельно.
                if (IsReparsePoint(entries[i]))
                {
                    skippedLinks++;
                    continue;
                }

                var (size, entryDenied) = GetEntrySize(entries[i]);
                if (entryDenied)
                    denied = true;
                if (!SendToRecycleBin(entries[i]))
                {
                    failedFiles++;
                    remaining += size;
                }
            }

            return new TaskCleanResult
            {
                TaskId = taskId,
                Cleaned = true,
                RemainingBytes = remaining,
                FailedFiles = failedFiles,
                SkippedLinks = skippedLinks,
                Denied = denied,
                Cancelled = cancelled
            };
        }

        /// <summary>
        /// Опасен ли путь для очистки: корень диска, каталог Windows, Program Files,
        /// корень профиля пользователя и известные личные папки (Документы, Рабочий стол и т.п.).
        /// AppData (кэши) опасным не считается. Не запрещает — предупреждает.
        /// </summary>
        public bool ClassifyDanger(string path)
        {
            var resolved = ResolvePath(path);

            // Опустошение корзины и кэши браузеров не считаются опасными действиями
            if (IsBuiltInPseudoPath(resolved))
                return false;

            if (string.IsNullOrWhiteSpace(resolved))
                return true;

            try
            {
                var full = Path.GetFullPath(resolved.TrimEnd('"')).TrimEnd(Path.DirectorySeparatorChar);
                if (string.IsNullOrEmpty(full))
                    return true;

                var root = Path.GetPathRoot(full);
                if (!string.IsNullOrEmpty(root) && string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    return true;

                if (IsUnder(full, Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
                    return true;
                if (IsUnder(full, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)))
                    return true;
                if (IsUnder(full, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)))
                    return true;

                // Известные личные папки и корень профиля; AppData (кэши) опасным не считается
                var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(profile)
                    && string.Equals(full, profile.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    return true;

                var personalFolders = new[]
                {
                    Environment.SpecialFolder.Desktop,
                    Environment.SpecialFolder.MyDocuments,
                    Environment.SpecialFolder.MyPictures,
                    Environment.SpecialFolder.MyMusic,
                    Environment.SpecialFolder.MyVideos,
                };
                foreach (var folder in personalFolders)
                {
                    if (IsUnder(full, Environment.GetFolderPath(folder)))
                        return true;
                }

                if (IsUnder(full, Path.Combine(profile, "Downloads")))
                    return true;

                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool IsUnder(string full, string root)
        {
            if (string.IsNullOrEmpty(root))
                return false;
            var rootUri = new Uri(EnsureTrailingSeparator(Path.GetFullPath(root)));
            var candidateUri = new Uri(EnsureTrailingSeparator(full));
            return rootUri.IsBaseOf(candidateUri);
        }

        /// <summary>
        /// Размер элемента перед отправкой в корзину; папка — через единый обход
        /// (reparse-ссылки не раскрываются, их содержимое не считается).
        /// </summary>
        private static (long Size, bool Denied) GetEntrySize(string entry)
        {
            try
            {
                var fi = new FileInfo(entry);
                if (!fi.Attributes.HasFlag(FileAttributes.Directory))
                    return (fi.Length, false);

                var walk = Walk(entry);
                return (walk.Size, walk.Denied);
            }
            catch
            {
                // Сбой чтения размера — не «нужны права»; корзина сама сообщит неудачу
                return (0, false);
            }
        }

        /// <summary>
        /// Метрики корзины текущего пользователя: суммарный размер и число элементов.
        /// false — запрос не удался (честная ошибка, не «пустая корзина»).
        /// </summary>
        public bool TryReadRecycleBin(out long bytes, out int items)
        {
            bytes = 0;
            items = 0;
            try
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                if (SHQueryRecycleBin(null, ref info) == 0)
                {
                    bytes = info.i64Size;
                    items = (int)info.i64NumItems;
                    return true;
                }

                // Резервный путь: суммируем фиксированные диски по одному
                bool anyOk = false;
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed)
                        continue;
                    var driveInfo = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                    if (SHQueryRecycleBin(drive.Name, ref driveInfo) == 0)
                    {
                        bytes += driveInfo.i64Size;
                        items += (int)driveInfo.i64NumItems;
                        anyOk = true;
                    }
                }
                return anyOk;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Опустошает корзину текущего пользователя; false — не удалось.</summary>
        public bool EmptyRecycleBin()
        {
            try
            {
                const uint flags = SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND;
                return SHEmptyRecycleBin(IntPtr.Zero, null, flags) == 0;
            }
            catch
            {
                return false;
            }
        }

        // ---------- Отправка в корзину (shell32, без внешних зависимостей) ----------

        private const uint FO_DELETE = 3;
        private const ushort FOF_SILENT = 0x0004;
        private const ushort FOF_NOCONFIRMATION = 0x0010;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOERRORUI = 0x0400;

        // ---------- Корзина: метрики и опустошение (shell32) ----------

        [StructLayout(LayoutKind.Sequential)]
        private struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        private const uint SHERB_NOCONFIRMATION = 0x00000001;
        private const uint SHERB_NOPROGRESSUI = 0x00000002;
        private const uint SHERB_NOSOUND = 0x00000004;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        private static bool SendToRecycleBin(string path)
        {
            var op = new SHFILEOPSTRUCT
            {
                hwnd = IntPtr.Zero,
                wFunc = FO_DELETE,
                pFrom = path + "\0",
                fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI)
            };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
        }

        /// <summary>
        /// Требует ли задача очистки прав администратора: путь под системным каталогом Windows.
        /// </summary>
        public bool NeedsElevation(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            // Корзина и кэши браузеров — без повышения прав (v1.2/v1.3)
            if (IsBuiltInPseudoPath(path))
                return false;

            var resolved = ResolvePath(path);
            if (string.IsNullOrWhiteSpace(resolved))
                return false;

            try
            {
                var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (string.IsNullOrEmpty(systemRoot))
                    return false;

                return IsUnder(Path.GetFullPath(resolved.TrimEnd('"')), systemRoot);
            }
            catch
            {
                return false;
            }
        }

        private static string EnsureTrailingSeparator(string path)
        {
            return path.EndsWith(Path.DirectorySeparatorChar.ToString()) ? path : path + Path.DirectorySeparatorChar;
        }

        /// <summary>
        /// Метрики системного диска; null, если диск недоступен.
        /// </summary>
        public (long FreeBytes, long TotalBytes)? ReadSystemDriveMetrics()
        {
            try
            {
                var drives = DriveInfo.GetDrives();
                var systemDrive = drives.FirstOrDefault(d => d.Name == Environment.SystemDirectory.Substring(0, 3));
                if (systemDrive == null || !systemDrive.IsReady)
                    return null;
                return (systemDrive.TotalFreeSpace, systemDrive.TotalSize);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Состояние системы по метрикам системного диска.
        /// </summary>
        public SystemStatusInfo ComputeSystemStatus()
        {
            var metrics = ReadSystemDriveMetrics();
            if (metrics == null)
                return new SystemStatusInfo
                {
                    StatusText = "Не удалось определить",
                    StatusColor = "#f59e0b",
                    StatusIcon = "🔶",
                    Details = "Не удалось получить данные о системном диске"
                };

            return ComputeSystemStatus(metrics.Value.FreeBytes, metrics.Value.TotalBytes);
        }

        // Честные пороги: Критично — меньше 2 ГБ или меньше 5% свободного;
        // Требуется внимание — меньше 10 ГБ; иначе зелёный (спека v1.1, тикет 05).
        private const long MinCriticalFreeBytes = 2L * 1024 * 1024 * 1024;
        private const long MinWarningFreeBytes = 10L * 1024 * 1024 * 1024;
        private const double MinCriticalFreePercent = 5.0;

        public SystemStatusInfo ComputeSystemStatus(long freeBytes, long totalBytes)
        {
            var freePercent = totalBytes > 0 ? (double)freeBytes / totalBytes * 100 : 0;

            if (totalBytes <= 0 || freeBytes < MinCriticalFreeBytes || freePercent < MinCriticalFreePercent)
            {
                return new SystemStatusInfo
                {
                    StatusText = "Критично!",
                    StatusColor = "#ef4444",
                    StatusIcon = "⚠️",
                    Details = DetailsFor(freeBytes, totalBytes, freePercent)
                };
            }

            if (freeBytes < MinWarningFreeBytes)
            {
                return new SystemStatusInfo
                {
                    StatusText = "Требуется внимание",
                    StatusColor = "#f59e0b",
                    StatusIcon = "🔶",
                    Details = DetailsFor(freeBytes, totalBytes, freePercent)
                };
            }

            return new SystemStatusInfo
            {
                StatusText = "Отлично",
                StatusColor = "#2ab674",
                StatusIcon = "🛡️",
                Details = DetailsFor(freeBytes, totalBytes, freePercent)
            };
        }

        public static string FormatSize(long bytes)
        {
            string[] sizes = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
            double len = bytes;
            int order = 0;
            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len = len / 1024;
            }
            return $"{len:0.#} {sizes[order]}";
        }

        private static string DetailsFor(long freeBytes, long totalBytes, double freePercent)
        {
            return $"Свободно {FormatSize(freeBytes)} из {FormatSize(totalBytes)} ({freePercent:F0}%)";
        }

        private static string ResolvePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            return path.Contains("%") ? Environment.ExpandEnvironmentVariables(path) : path;
        }

        // Dry-run «Показать, что будет удалено» (v1.2 тикет 06)

        private const int MaxPreviewEntries = 200;

        /// <summary>
        /// Dry-run: до 200 записей (путь + размер; ссылки — с пометкой, не раскрываются)
        /// и полные итоги по всем записям. Ничего не удаляет.
        /// </summary>
        /// <param name="maxEntries">Сколько записей вернуть в списке; по умолчанию 200 (итоги всегда полные).</param>
        public DeletionPreview EnumerateDeletions(string path, int maxEntries = MaxPreviewEntries)
        {
            var resolved = ResolvePath(path);
            if (IsRecycleBinTask(resolved))
                return new DeletionPreview { Failed = true };
            if (!Directory.Exists(resolved))
                return new DeletionPreview { Failed = true, Missing = true };

            // Ссылка как сам путь: не раскрываем — очистка её не трогает (симметрично Clean)
            if (IsReparsePoint(resolved))
            {
                return new DeletionPreview
                {
                    Entries = new List<DeletionPreviewEntry>
                    {
                        new DeletionPreviewEntry { Path = resolved, IsLink = true }
                    },
                    TotalEntries = 1
                };
            }

            var entries = new List<DeletionPreviewEntry>();
            int totalEntries = 0;
            long totalBytes = 0;
            var stack = new Stack<string>();
            stack.Push(resolved);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        var info = new FileInfo(file);
                        bool isLink = false;
                        try
                        {
                            isLink = info.Attributes.HasFlag(FileAttributes.ReparsePoint);
                        }
                        catch { }
                        var length = 0L;
                        if (!isLink)
                        {
                            try
                            {
                                length = info.Length;
                            }
                            catch { }
                        }
                        totalEntries++;
                        totalBytes += length;
                        if (entries.Count < maxEntries)
                            entries.Add(new DeletionPreviewEntry { Path = file, Size = length, IsLink = isLink });
                    }
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        // Ссылка: запись с пометкой, внутрь не заходим
                        if (IsReparsePoint(sub))
                        {
                            totalEntries++;
                            if (entries.Count < maxEntries)
                                entries.Add(new DeletionPreviewEntry { Path = sub, IsLink = true });
                            continue;
                        }
                        stack.Push(sub);
                    }
                }
                catch
                {
                    // Нечитаемые подкаталоги пропускаем — превью best-effort, ничего не удаляется
                }
            }

            return new DeletionPreview
            {
                Entries = entries,
                TotalEntries = totalEntries,
                TotalBytes = totalBytes
            };
        }

        // ---------- Единый ручной обход каталогов (v1.2 тикет 01) ----------

        private sealed class WalkStats
        {
            public long Size;
            public int SkippedLinks;
            public bool Denied;
            public bool Cancelled;
            public List<string> SubDirectories = new List<string>();
        }

        /// <summary>
        /// Единый обход каталога (стек каталогов) — используется и Анализом, и Очисткой.
        /// Элементы с атрибутом ReparsePoint (junction, symlink, OneDrive-плейсхолдер)
        /// не перечисляются и не удаляются: цель ссылки не затрагивается,
        /// ссылка считается в SkippedLinks.
        /// onFile — действие над каждым файлом (удаление при Очистке);
        /// null — только подсчёт размеров (Анализ).
        /// ct проверяется между каталогами и файлами: отмена возвращает
        /// частично собранную статистику (Cancelled=true), исключения нет.
        /// </summary>
        private static WalkStats Walk(string root, Action<string, long> onFile = null, CancellationToken ct = default)
        {
            var stats = new WalkStats();
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                if (ct.IsCancellationRequested)
                {
                    stats.Cancelled = true;
                    return stats;
                }

                var dir = stack.Pop();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            stats.Cancelled = true;
                            return stats;
                        }

                        var info = new FileInfo(file);
                        // Ссылка-файл (плейсхолдер OneDrive, symlink): не размер, не удаление
                        try
                        {
                            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                            {
                                stats.SkippedLinks++;
                                continue;
                            }
                        }
                        catch { }
                        var length = 0L;
                        try
                        {
                            length = info.Length;
                        }
                        catch { }
                        stats.Size += length;
                        if (onFile != null)
                            onFile(file, length);
                    }
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        if (IsReparsePoint(sub))
                        {
                            stats.SkippedLinks++;
                            continue;
                        }
                        stats.SubDirectories.Add(sub);
                        stack.Push(sub);
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    stats.Denied = true;
                }
                catch
                {
                    stats.Denied = true;
                }
            }
            return stats;
        }

        /// <summary>Junction, symlink, OneDrive-плейсхолдер — элемент с reparse-точкой.</summary>
        private static bool IsReparsePoint(string path)
        {
            try
            {
                return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
            }
            catch
            {
                return false;
            }
        }
    }
}
