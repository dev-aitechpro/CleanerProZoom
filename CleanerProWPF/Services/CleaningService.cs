using System;
using System.IO;
using System.Linq;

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
                return new TaskAnalysisResult { TaskId = taskId, Size = 0, Failed = true };

            var size = GetDirectorySize(resolved, out var failed);
            return new TaskAnalysisResult { TaskId = taskId, Size = size, Failed = failed };
        }

        /// <summary>
        /// Очистка: удаление содержимого пути, рекурсивно; сама папка сохраняется.
        /// Возвращает остаток и число неудалённых файлов.
        /// </summary>
        public TaskCleanResult Clean(int taskId, string path)
        {
            var resolved = ResolvePath(path);
            if (!Directory.Exists(resolved))
                return new TaskCleanResult { TaskId = taskId, Cleaned = false };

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

            return new TaskCleanResult
            {
                TaskId = taskId,
                Cleaned = true,
                RemainingBytes = remaining,
                FailedFiles = failedFiles
            };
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

                var fullCandidate = Path.GetFullPath(resolved.TrimEnd('"'));
                var fullRoot = Path.GetFullPath(systemRoot);

                var candidateUri = new Uri(EnsureTrailingSeparator(fullCandidate));
                var rootUri = new Uri(EnsureTrailingSeparator(fullRoot));
                return rootUri.IsBaseOf(candidateUri);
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
                    StatusText = "Отлично",
                    StatusColor = "#2ab674",
                    StatusIcon = "🛡️",
                    Details = "Система чиста и оптимизирована"
                };

            return ComputeSystemStatus(metrics.Value.FreeBytes, metrics.Value.TotalBytes);
        }

        // Пороги и цвета — паритет с текущим поведением; пересматриваются в тикете 05.
        public SystemStatusInfo ComputeSystemStatus(long freeBytes, long totalBytes)
        {
            var freePercent = totalBytes > 0 ? (double)freeBytes / totalBytes * 100 : 0;
            var usedPercent = totalBytes > 0 ? 100 - freePercent : 0;

            if (freeBytes < 5L * 1024 * 1024 * 1024)
            {
                return new SystemStatusInfo
                {
                    StatusText = "Критично!",
                    StatusColor = "#ef4444",
                    StatusIcon = "⚠️",
                    Details = DetailsFor(freeBytes, totalBytes, freePercent)
                };
            }

            if (freeBytes < 20L * 1024 * 1024 * 1024)
            {
                return new SystemStatusInfo
                {
                    StatusText = "Требуется внимание",
                    StatusColor = "#f59e0b",
                    StatusIcon = "🔶",
                    Details = DetailsFor(freeBytes, totalBytes, freePercent)
                };
            }

            if (usedPercent > 85)
            {
                return new SystemStatusInfo
                {
                    StatusText = "Хорошо",
                    StatusColor = "#2ab674",
                    StatusIcon = "✅",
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

        private static long GetDirectorySize(string path, out bool failed)
        {
            long size = 0;
            failed = false;
            try
            {
                var files = Directory.GetFiles(path, "*", SearchOption.AllDirectories);
                foreach (var file in files)
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        size += fi.Length;
                    }
                    catch { }
                }
            }
            catch
            {
                failed = true;
            }
            return size;
        }
    }
}
