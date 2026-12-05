using System;
using System.IO;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Повышенный воркер (v1.4 hotfix): файл заданий живёт в каталоге данных
    /// программы, а НЕ в %TEMP% — очистка «Временные файлы пользователя» раньше
    /// удаляла его до того, как воркер (стартующий после согласия UAC) читал.
    /// Чтение — с повторами; отсутствующий файл — честный отказ без падения.
    /// </summary>
    public class ElevatedRunnerTests
    {
        [Fact]
        public void CreateJobsPath_InAppDataNotInTemp()
        {
            var path = ElevatedCleanRunner.CreateJobsPath();

            Assert.EndsWith(".json", path);
            Assert.Contains("Cleaner Neurocode", path);
            Assert.Contains("jobs", path);
            // ключевой регресс: файл заданий не должен лежать в %TEMP%
            var temp = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Assert.False(path.StartsWith(temp, StringComparison.OrdinalIgnoreCase),
                "файл заданий в %TEMP% стирается собственной очисткой %TEMP% (v1.1-гонка)");
            Assert.True(Directory.Exists(Path.GetDirectoryName(path)), "каталог jobs создан");
        }

        [Fact]
        public void Run_WritesResults_NextToJobsFile()
        {
            var root = Path.Combine(Path.GetTempPath(), "cn-elevrun-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "cache"));
            try
            {
                File.WriteAllBytes(Path.Combine(root, "cache", "junk.bin"), new byte[50]);

                var jobsPath = Path.Combine(root, "jobs.json");
                var jobs = new System.Collections.Generic.List<ElevatedCleanTask>
                {
                    new ElevatedCleanTask { Id = 7, Path = Path.Combine(root, "cache"), Permanent = true }
                };
                File.WriteAllText(jobsPath, System.Text.Json.JsonSerializer.Serialize(jobs));

                // манифест — во временный каталог теста, а не в реальный профиль
                ElevatedCleanRunner.Run(jobsPath, new CleaningService { DeletionDirectory = root });

                var resultsPath = jobsPath + ElevatedCleanRunner.ResultsSuffix;
                Assert.True(File.Exists(resultsPath), "результаты записаны рядом с файлом заданий");
                var results = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.List<TaskCleanResult>>(
                    File.ReadAllText(resultsPath));
                Assert.Single(results);
                Assert.True(results[0].Cleaned);
                Assert.False(File.Exists(Path.Combine(root, "cache", "junk.bin")), "кэш очищен");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        [Fact]
        public void ReadJobs_MissingFile_ReturnsNullWithoutThrow()
        {
            var missing = Path.Combine(Path.GetTempPath(), "cn-elevrun-missing-" + Guid.NewGuid().ToString("N") + ".json");

            var result = ElevatedCleanRunner.ReadJobs(missing);

            Assert.Null(result); // честный отказ: воркер не пишет результаты, окно покажет «не выполнена»
        }
    }
}
