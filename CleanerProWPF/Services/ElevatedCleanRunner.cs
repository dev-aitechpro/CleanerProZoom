using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace CleanerProWPF.Services
{
    public class ElevatedJob
    {
        public int Id { get; set; }
        public string Path { get; set; } = "";
    }

    public class ElevatedJobResult
    {
        public int Id { get; set; }
        public bool Cleaned { get; set; }
        public long RemainingBytes { get; set; }
        public int FailedFiles { get; set; }
    }

    /// <summary>
    /// Headless-воркер очистки системных задач: выполняется в экземпляре приложения,
    /// запущенном с правами администратора (--elevated-clean &lt;файл заданий&gt;).
    /// Читает задания из JSON-файла, чистит через CleaningService, пишет результаты рядом.
    /// </summary>
    public static class ElevatedCleanRunner
    {
        public static void Run(string jobsPath)
        {
            var jobs = JsonSerializer.Deserialize<List<ElevatedJob>>(File.ReadAllText(jobsPath)) ?? new List<ElevatedJob>();
            var service = new CleaningService();
            var results = new List<ElevatedJobResult>();

            foreach (var job in jobs)
            {
                var outcome = service.Clean(job.Id, job.Path);
                results.Add(new ElevatedJobResult
                {
                    Id = outcome.TaskId,
                    Cleaned = outcome.Cleaned,
                    RemainingBytes = outcome.RemainingBytes,
                    FailedFiles = outcome.FailedFiles
                });
            }

            File.WriteAllText(jobsPath + ".results.json", JsonSerializer.Serialize(results));
        }
    }
}
