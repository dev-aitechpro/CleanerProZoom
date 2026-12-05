using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace CleanerProWPF.Services
{
    public class ElevatedCleanTask
    {
        public int Id { get; set; }
        public string Path { get; set; } = "";
        public bool Permanent { get; set; } = true;
        /// <summary>Ключи реестра для удаления (v1.5 тикет 05): воркер — администратор, HKLM доступен.</summary>
        public List<string> RegistryKeys { get; set; }
    }

    /// <summary>
    /// Headless-воркер очистки задач, требующих прав администратора: выполняется в экземпляре
    /// приложения, запущенном с правами администратора (--elevated-clean &lt;файл заданий&gt;).
    /// Читает задания из JSON-файла, чистит через CleaningService, пишет результаты рядом.
    /// </summary>
    public static class ElevatedCleanRunner
    {
        /// <summary>Флаг командной строки, включающий режим воркера.</summary>
        public const string CommandLineFlag = "--elevated-clean";

        /// <summary>Суффикс файла результатов рядом с файлом заданий.</summary>
        public const string ResultsSuffix = ".results.json";

        /// <summary>
        /// Путь нового файла заданий: каталог данных программы (%APPDATA%\Cleaner Neurocode\jobs).
        /// НЕ %TEMP% — очистка «Временные файлы пользователя» удаляла файл раньше, чем воркер
        /// (стартующий после согласия UAC) успевал его прочитать (v1.1-гонка, hotfix v1.4.1).
        /// </summary>
        public static string CreateJobsPath()
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Cleaner Neurocode",
                "jobs");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "cn-elevated-" + Guid.NewGuid().ToString("N") + ".json");
        }

        public static void Run(string jobsPath)
        {
            Run(jobsPath, new CleaningService());
        }

        /// <summary>Та же работа заданным сервисом очистки — тесты подменяют каталог манифеста.</summary>
        internal static void Run(string jobsPath, CleaningService service)
        {
            var jobs = ReadJobs(jobsPath);
            if (jobs == null)
                return; // файла заданий нет — результаты не пишутся, окно покажет «очистка не выполнена»

            var results = new List<TaskCleanResult>();

            foreach (var job in jobs)
            {
                if (!string.IsNullOrWhiteSpace(job.Path))
                    results.Add(service.Clean(job.Id, job.Path, job.Permanent));

                // Ключи реестра: воркер — администратор, удаляет напрямую (без маршрутизации)
                foreach (var keyPath in job.RegistryKeys ?? new List<string>())
                {
                    try
                    {
                        UninstallService.DeleteKeyDirect(keyPath);
                    }
                    catch
                    {
                        // недоступный ключ — не блокирует остальные
                    }
                }
            }

            File.WriteAllText(jobsPath + ResultsSuffix, JsonSerializer.Serialize(results));
        }

        /// <summary>
        /// Чтение заданий с повторами: воркер стартует после согласия UAC, файл уже записан окном;
        /// короткое ожидание закрывает лаги запуска. Отсутствие файла после ~5 с — null (не исключение).
        /// </summary>
        internal static List<ElevatedCleanTask> ReadJobs(string jobsPath)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    if (File.Exists(jobsPath))
                        return JsonSerializer.Deserialize<List<ElevatedCleanTask>>(File.ReadAllText(jobsPath))
                            ?? new List<ElevatedCleanTask>();
                }
                catch (IOException)
                {
                    // файл мог быть занят в момент записи — повтор
                }
                Thread.Sleep(250);
            }
            return null;
        }
    }
}
