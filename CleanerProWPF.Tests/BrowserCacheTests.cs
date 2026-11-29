using System;
using System.IO;
using System.Linq;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Кэши браузеров (v1.3 тикет 01): псевдопути chrome/edge/firefox-cache://
    /// маршрутизируются в сервисе; анализ считает кэш всех профилей,
    /// очистка удаляет содержимое кэш-папок (папки и не-кэш данные остаются).
    /// Фейковая структура строится через шов BrowserDataDirectory.
    /// </summary>
    public class BrowserCacheTests : IDisposable
    {
        private readonly CleaningService _service = new CleaningService();
        private readonly string _baseDir;
        private readonly string _manifestDir;

        public BrowserCacheTests()
        {
            _baseDir = Path.Combine(Path.GetTempPath(), "cn-browser-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_baseDir);
            _manifestDir = _baseDir + "-manifests";
            _service.BrowserDataDirectory = _baseDir;
            _service.DeletionDirectory = _manifestDir;
        }

        public void Dispose()
        {
            try { Directory.Delete(_baseDir, true); } catch { }
            try { Directory.Delete(_manifestDir, true); } catch { }
        }

        private string WriteFile(string relativePath, int byteCount)
        {
            var full = Path.Combine(_baseDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, new byte[byteCount]);
            return full;
        }

        [Fact]
        public void Analyze_Chrome_SumsAllProfilesOnlyCacheDirs()
        {
            WriteFile(@"Google\Chrome\User Data\Default\Cache\a.bin", 100);
            WriteFile(@"Google\Chrome\User Data\Profile 1\Code Cache\b.bin", 50);
            // не-кэш данные и не-профильные каталоги не считаются
            WriteFile(@"Google\Chrome\User Data\Default\Local Storage\keep.bin", 500);
            WriteFile(@"Google\Chrome\User Data\System Profile\GPUCache\skip.bin", 700);

            var result = _service.Analyze(11, CleaningService.ChromeCachePath);

            Assert.False(result.Failed);
            Assert.Equal(150, result.Size);
        }

        [Fact]
        public void Analyze_EdgeMissingBrowser_HonestZero()
        {
            var result = _service.Analyze(12, CleaningService.EdgeCachePath);

            Assert.False(result.Failed, "нет браузера — это «чисто», а не ошибка");
            Assert.Equal(0, result.Size);
        }

        [Fact]
        public void Analyze_Firefox_SumsCache2AcrossProfiles()
        {
            WriteFile(@"Mozilla\Firefox\Profiles\xyz.default-release\cache2\a.bin", 200);
            WriteFile(@"Mozilla\Firefox\Profiles\abc.default\cache2\sub\b.bin", 30);
            // не-кэш каталог профиля не считается
            WriteFile(@"Mozilla\Firefox\Profiles\xyz.default-release\storage\keep.bin", 400);

            var result = _service.Analyze(13, CleaningService.FirefoxCachePath);

            Assert.False(result.Failed);
            Assert.Equal(230, result.Size);
        }

        [Fact]
        public void Clean_Chrome_RemovesCacheContent_KeepsFoldersAndOtherData()
        {
            var cacheFile = WriteFile(@"Google\Chrome\User Data\Default\Cache\a.bin", 100);
            var keepFile = WriteFile(@"Google\Chrome\User Data\Default\Local Storage\keep.bin", 500);

            var result = _service.Clean(11, CleaningService.ChromeCachePath, permanent: true);

            Assert.True(result.Cleaned);
            Assert.Equal(0, result.FailedFiles);
            Assert.False(File.Exists(cacheFile), "кэш удалён");
            Assert.True(File.Exists(keepFile), "не-кэш данные не тронуты");
            Assert.True(Directory.Exists(Path.Combine(_baseDir, @"Google\Chrome\User Data\Default\Cache")), "сама папка кэша сохраняется");
        }

        [Fact]
        public void Clean_Chrome_OneManifestPerSession()
        {
            WriteFile(@"Google\Chrome\User Data\Default\Cache\a.bin", 100);
            WriteFile(@"Google\Chrome\User Data\Profile 1\Code Cache\b.bin", 50);

            var result = _service.Clean(11, CleaningService.ChromeCachePath, permanent: true);

            Assert.True(result.Cleaned);
            var files = Directory.GetFiles(_manifestDir, "*.jsonl");
            Assert.Single(files); // один манифест на сеанс, а не на каталог
            var paths = File.ReadAllLines(files[0])
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement.GetProperty("Path").GetString())
                .ToList();
            Assert.Equal(2, paths.Count); // оба файла — в одном манифесте
        }

        [Fact]
        public void Analyze_Chrome_CancelledToken_PropagatesCancelled()
        {
            WriteFile(@"Google\Chrome\User Data\Default\Cache\a.bin", 100);

            using (var cts = new System.Threading.CancellationTokenSource())
            {
                cts.Cancel();
                var result = _service.Analyze(11, CleaningService.ChromeCachePath, cts.Token);

                Assert.True(result.Cancelled, "отмена кэша браузера не теряется");
                Assert.Equal(0, result.Size);
            }
        }

        [Fact]
        public void NeedsElevation_BrowserCaches_False()
        {
            Assert.False(_service.NeedsElevation(CleaningService.ChromeCachePath));
            Assert.False(_service.NeedsElevation(CleaningService.EdgeCachePath));
            Assert.False(_service.NeedsElevation(CleaningService.FirefoxCachePath));
        }
    }
}
