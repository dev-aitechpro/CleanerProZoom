using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    public class ElevationTests : IDisposable
    {
        private readonly CleaningService _service = new CleaningService();
        private readonly string _dir;
        // манифесты удаления «насовсем» — во временную папку, а не в реальный профиль
        private readonly string _manifestDir = Path.Combine(Path.GetTempPath(), "cn-manifest-" + Guid.NewGuid().ToString("N"));

        public ElevationTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "cn-elev-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _service.DeletionDirectory = _manifestDir;
        }

        public void Dispose()
        {
            try { Directory.Delete(_manifestDir, true); } catch { }
            try { Directory.Delete(_dir, true); } catch { }
        }

        // ---------- NeedsElevation ----------

        [Fact]
        public void NeedsElevation_SystemPaths_True()
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            Assert.True(_service.NeedsElevation(Path.Combine(windows, "Temp")));
            Assert.True(_service.NeedsElevation(Path.Combine(windows, "SoftwareDistribution", "Download")));
            Assert.True(_service.NeedsElevation(Path.Combine(windows, "Prefetch")));
            Assert.True(_service.NeedsElevation("%SystemRoot%\\Temp"));
            Assert.True(_service.NeedsElevation(windows), "сам корень Windows тоже требует прав");
        }

        [Fact]
        public void NeedsElevation_UserPaths_False()
        {
            Assert.False(_service.NeedsElevation(_dir));
            Assert.False(_service.NeedsElevation(null));
            Assert.False(_service.NeedsElevation(""));
            Assert.False(_service.NeedsElevation("C:\\Users\\someone\\cache"));
            Assert.False(_service.NeedsElevation("%TEMP%"));
            Assert.False(_service.NeedsElevation("cmd://ipconfig /flushdns"), "Действие не требует прав");
            Assert.False(_service.NeedsElevation("cmd://cleanmgr"), "Действие не требует прав");
        }

        // ---------- ElevatedCleanRunner ----------

        [Fact]
        public void ElevatedCleanRunner_RoundTrip()
        {
            var dir1 = Path.Combine(_dir, "sys1");
            var dir2 = Path.Combine(_dir, "sys2");
            Directory.CreateDirectory(dir1);
            Directory.CreateDirectory(dir2);
            File.WriteAllBytes(Path.Combine(dir1, "f.bin"), new byte[100]);
            File.WriteAllBytes(Path.Combine(dir2, "g.bin"), new byte[50]);

            var jobsPath = Path.Combine(_dir, "jobs.json");
            File.WriteAllText(jobsPath, JsonSerializer.Serialize(new List<ElevatedCleanTask>
            {
                new ElevatedCleanTask { Id = 2, Path = dir1 },
                new ElevatedCleanTask { Id = 3, Path = dir2 }
            }));

            ElevatedCleanRunner.Run(jobsPath, new CleaningService { DeletionDirectory = _manifestDir });

            var resultsPath = jobsPath + ElevatedCleanRunner.ResultsSuffix;
            Assert.True(File.Exists(resultsPath), "файл результатов должен быть создан");

            var results = JsonSerializer.Deserialize<List<TaskCleanResult>>(File.ReadAllText(resultsPath));
            Assert.NotNull(results);
            Assert.Equal(2, results.Count);
            Assert.All(results, r => Assert.True(r.Cleaned));
            Assert.All(results, r => Assert.Equal(0, r.RemainingBytes));
            Assert.All(results, r => Assert.Equal(0, r.FailedFiles));
            Assert.Empty(Directory.GetFiles(dir1));
            Assert.Empty(Directory.GetFiles(dir2));
        }

        [Fact]
        public void ElevatedCleanRunner_MissingPath_ReportsNotCleaned()
        {
            var jobsPath = Path.Combine(_dir, "jobs2.json");
            File.WriteAllText(jobsPath, JsonSerializer.Serialize(new List<ElevatedCleanTask>
            {
                new ElevatedCleanTask { Id = 9, Path = Path.Combine(_dir, "no-such-dir") }
            }));

            ElevatedCleanRunner.Run(jobsPath, new CleaningService { DeletionDirectory = _manifestDir });

            var results = JsonSerializer.Deserialize<List<TaskCleanResult>>(File.ReadAllText(jobsPath + ElevatedCleanRunner.ResultsSuffix));
            var single = Assert.Single(results);
            Assert.False(single.Cleaned);
        }
    }
}
