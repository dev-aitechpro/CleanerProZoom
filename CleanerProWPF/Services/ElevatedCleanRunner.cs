using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace CleanerProWPF.Services
{
    public class ElevatedCleanTask
    {
        public int Id { get; set; }
        public string Path { get; set; } = "";
        public bool Permanent { get; set; } = true;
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

        public static void Run(string jobsPath)
        {
            var jobs = JsonSerializer.Deserialize<List<ElevatedCleanTask>>(File.ReadAllText(jobsPath)) ?? new List<ElevatedCleanTask>();
            var service = new CleaningService();
            var results = new List<TaskCleanResult>();

            foreach (var job in jobs)
            {
                results.Add(service.Clean(job.Id, job.Path, job.Permanent));
            }

            File.WriteAllText(jobsPath + ResultsSuffix, JsonSerializer.Serialize(results));
        }
    }
}
