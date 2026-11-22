using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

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
    /// Один шов для логики Задач очистки: Анализ, Очистка, Состояние системы.
    /// Окно только вызывает методы и рисует результат.
    /// </summary>
    public class CleaningService
    {
        /// <summary>
        /// Анализ: подсчёт размера содержимого пути без удаления.
        /// </summary>
        public TaskAnalysisResult Analyze(int taskId, string path)
        {
            var resolved = ResolvePath(path);
            if (!Directory.Exists(resolved))
                return new TaskAnalysisResult { TaskId = taskId, Size = 0, Failed = true, Missing = true };

            var size = GetDirectorySize(resolved, out var failed, out var denied);
            return new TaskAnalysisResult { TaskId = taskId, Size = size, Failed = failed, Denied = denied };
        }

        /// <summary>
        /// Очистка: удаление содержимого пути, рекурсивно; сама папка сохраняется.
        /// permanent=true — насовсем (кэши); permanent=false — в корзину (Свои пути по умолчанию).
        /// Возвращает остаток и число неудалённых файлов.
        /// </summary>
        public TaskCleanResult Clean(int taskId, string path, bool permanent = true)
        {
            var resolved = ResolvePath(path);
            if (!Directory.Exists(resolved))
                return new TaskCleanResult { TaskId = taskId, Cleaned = false };

            return permanent
                ? CleanPermanent(taskId, resolved)
                : CleanToRecycleBin(taskId, resolved);
        }

        private TaskCleanResult CleanPermanent(int taskId, string resolved)
        {
            long remaining = 0;
            int failedFiles = 0;
            var files = Directory.GetFiles(resolved, "*", SearchOption.AllDirectories);
            foreach (var file in files)
            {
                long length = 0;
                try
                {
                    length = new FileInfo(file).Length;
                    File.Delete(file);
                }
                catch
                {
                    failedFiles++;
                    remaining += length;
                }
            }

            // Симметрично режиму корзины: пустые подпапки тоже убираются, корень остаётся.
            foreach (var subDir in Directory.GetDirectories(resolved))
            {
                try
                {
                    Directory.Delete(subDir, true);
                }
                catch
                {
                    failedFiles++;
                }
            }

            return new TaskCleanResult
            {
                TaskId = taskId,
                Cleaned = true,
                RemainingBytes = remaining,
                FailedFiles = failedFiles
            };
        }

        private TaskCleanResult CleanToRecycleBin(int taskId, string resolved)
        {
            long remaining = 0;
            int failedFiles = 0;

            foreach (var entry in Directory.GetFileSystemEntries(resolved))
            {
                var size = GetEntrySize(entry);
                if (!SendToRecycleBin(entry))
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
                FailedFiles = failedFiles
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

        private static long GetEntrySize(string entry)
        {
            try
            {
                var fi = new FileInfo(entry);
                if (fi.Attributes.HasFlag(FileAttributes.Directory))
                    return new DirectoryInfo(entry)
                        .EnumerateFiles("*", SearchOption.AllDirectories)
                        .Sum(f => { try { return f.Length; } catch { return 0L; } });
                return fi.Length;
            }
            catch
            {
                return 0;
            }
        }

        // ---------- Отправка в корзину (shell32, без внешних зависимостей) ----------

        private const uint FO_DELETE = 3;
        private const ushort FOF_SILENT = 0x0004;
        private const ushort FOF_NOCONFIRMATION = 0x0010;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOERRORUI = 0x0400;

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

        /// <summary>
        /// Best-effort подсчёт: защищённые подпапки пропускаются (denied=true),
        /// размер всего доступного считается.
        /// </summary>
        private static long GetDirectorySize(string path, out bool failed, out bool denied)
        {
            long size = 0;
            failed = false;
            denied = false;
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        try
                        {
                            size += new FileInfo(file).Length;
                        }
                        catch { }
                    }
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                        stack.Push(sub);
                }
                catch (UnauthorizedAccessException)
                {
                    denied = true;
                }
                catch
                {
                    denied = true;
                }
            }
            // Всё, что удалось прочитать, — считаем; «нужны права» только если нечитаемо всё
            if (size > 0)
                denied = false;
            return size;
        }
    }
}
