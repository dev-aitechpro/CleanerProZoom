using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Манифест удалений «насовсем» (v1.2 тикет 05): JSONL в отдельном каталоге,
    /// пишется инкрементально, содержит ровно фактически удалённые записи.
    /// Режим корзины манифест не создаёт; сбой журнала не роняет очистку.
    /// </summary>
    public class DeletionManifestTests : IDisposable
    {
        private readonly CleaningService _service = new CleaningService();
        private readonly string _dir;
        private readonly string _manifestDir;

        public DeletionManifestTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "cn-manifest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            // Каталог манифестов ВНЕ очищаемого пути (как в реальности: %AppData%)
            _manifestDir = _dir + "-manifests";
            _service.DeletionDirectory = _manifestDir;
        }

        public void Dispose()
        {
            // Сразу после удаления junction внутри каталога удаление самого каталога
            // может не удаться — повторяем попытку для опустевшего каталога
            try { Directory.Delete(_dir, true); } catch { }
            try { Directory.Delete(_dir, false); } catch { }
            try { Directory.Delete(_manifestDir, true); } catch { }
            try { Directory.Delete(_manifestDir, false); } catch { }
        }

        private void WriteFile(string relativePath, int byteCount)
        {
            var full = Path.Combine(_dir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, new byte[byteCount]);
        }

        private static string[] ManifestPaths(string manifestDir)
        {
            var files = Directory.GetFiles(manifestDir, "*.jsonl");
            Assert.Single(files);
            return File.ReadAllLines(files[0])
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Select(l => JsonDocument.Parse(l).RootElement.GetProperty("Path").GetString())
                .ToArray();
        }

        [Fact]
        public void CleanPermanent_ManifestRecordsExactlyDeleted()
        {
            WriteFile("a.bin", 10);
            WriteFile(Path.Combine("sub", "b.bin"), 20);
            WriteFile(Path.Combine("sub", "nested", "c.bin"), 30);
            // занятый файл останется — его в манифесте быть не должно
            var lockedPath = Path.Combine(_dir, "locked.bin");
            File.WriteAllBytes(lockedPath, new byte[40]);

            using (File.Open(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var result = _service.Clean(1, _dir, permanent: true);
                Assert.True(result.Cleaned);
                Assert.Equal(1, result.FailedFiles);
            }

            var paths = ManifestPaths(_manifestDir);
            Assert.Equal(3, paths.Length); // a.bin, sub\b.bin, sub\nested\c.bin
            Assert.Contains(paths, p => p.EndsWith("a.bin"));
            Assert.Contains(paths, p => p.Contains("sub") && p.EndsWith("b.bin"));
            Assert.Contains(paths, p => p.Contains("nested") && p.EndsWith("c.bin"));
            Assert.DoesNotContain(paths, p => p.EndsWith("locked.bin"));
            // каждая запись — валидный JSON с временем
            var lines = File.ReadAllLines(Directory.GetFiles(_manifestDir, "*.jsonl").Single());
            foreach (var line in lines)
            {
                var time = JsonDocument.Parse(line).RootElement.GetProperty("TimeUtc").GetDateTime();
                Assert.True(time <= DateTime.UtcNow.AddMinutes(1));
            }
        }

        [Fact]
        public void CleanPermanent_CancelledBeforeStart_ManifestEmpty()
        {
            WriteFile("a.bin", 10);

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var result = _service.Clean(1, _dir, permanent: true, cts.Token);
                Assert.True(result.Cancelled);
            }

            Assert.True(File.Exists(Path.Combine(_dir, "a.bin")), "ничего не удалено");
            Assert.Empty(ManifestPaths(_manifestDir));
        }

        [Fact]
        public void CleanToRecycleBin_NoManifestCreated()
        {
            WriteFile("a.bin", 10);

            var result = _service.Clean(1, _dir, permanent: false);

            Assert.True(result.Cleaned);
            Assert.False(Directory.Exists(_manifestDir), "режим корзины манифест не создаёт");
        }

        [Fact]
        public void CleanPermanent_LinkInside_NotInManifest()
        {
            var external = Path.Combine(Path.GetTempPath(), "cn-manifest-ext-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(external);
            File.WriteAllBytes(Path.Combine(external, "target.bin"), new byte[10]);
            try
            {
                WriteFile("a.bin", 10);
                TestJunction.Create(Path.Combine(_dir, "link"), external);

                var result = _service.Clean(1, _dir, permanent: true);

                Assert.True(result.Cleaned);
                Assert.Equal(1, result.SkippedLinks);
                var paths = ManifestPaths(_manifestDir);
                Assert.Contains(paths, p => p.EndsWith("a.bin"));
                Assert.DoesNotContain(paths, p => p.Contains("link")); // ссылка не удалена
                Assert.DoesNotContain(paths, p => p.Contains("target.bin")); // цель не тронута
            }
            finally
            {
                try { Directory.Delete(external, true); } catch { }
            }
        }

        [Fact]
        public void CleanPermanent_BrokenManifestDir_CleaningStillWorks()
        {
            // Путь каталога манифестов занят ФАЙЛОМ — журнал невозможен
            File.WriteAllBytes(_manifestDir, new byte[1]);
            WriteFile("a.bin", 10);

            try
            {
                var result = _service.Clean(1, _dir, permanent: true);

                Assert.True(result.Cleaned, "очистка важнее журнала");
                Assert.False(File.Exists(Path.Combine(_dir, "a.bin")));
            }
            finally
            {
                // файл-заглушку нельзя оставлять в Temp после прогона
                try { File.Delete(_manifestDir); } catch { }
            }
        }
    }
}
