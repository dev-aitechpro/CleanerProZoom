using System;
using System.IO;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    public class CleaningServiceTests : IDisposable
    {
        private readonly CleaningService _service = new CleaningService();
        private readonly string _dir;
        // манифесты удаления «насовсем» — во временную папку, а не в реальный профиль
        private readonly string _manifestDir = Path.Combine(Path.GetTempPath(), "cn-manifest-" + Guid.NewGuid().ToString("N"));

        public CleaningServiceTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "cn-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _service.DeletionDirectory = _manifestDir;
        }

        public void Dispose()
        {
            try { Directory.Delete(_manifestDir, true); } catch { }
            try { Directory.Delete(_dir, true); } catch { }
        }

        private void WriteFile(string relativePath, int byteCount)
        {
            var full = Path.Combine(_dir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, new byte[byteCount]);
        }

        // ---------- Analyze ----------

        [Fact]
        public void Analyze_SumsFilesRecursively()
        {
            WriteFile("a.bin", 100);
            WriteFile(Path.Combine("sub", "b.bin"), 200);

            var result = _service.Analyze(1, _dir);

            Assert.False(result.Failed);
            Assert.Equal(300, result.Size);
        }

        [Fact]
        public void Analyze_EmptyDirectory_ZeroWithoutFailure()
        {
            var result = _service.Analyze(1, _dir);

            Assert.False(result.Failed);
            Assert.Equal(0, result.Size);
        }

        [Fact]
        public void Analyze_MissingPath_MarksMissing()
        {
            var result = _service.Analyze(1, Path.Combine(_dir, "no-such-dir"));

            Assert.True(result.Failed);
            Assert.True(result.Missing);
            Assert.False(result.Denied);
            Assert.Equal(0, result.Size);
        }

        [Fact]
        public void Analyze_ExpandsEnvironmentVariables()
        {
            Environment.SetEnvironmentVariable("CN_TEST_DIR", _dir);
            try
            {
                WriteFile("x.bin", 42);

                var result = _service.Analyze(1, "%CN_TEST_DIR%");

                Assert.False(result.Failed);
                Assert.Equal(42, result.Size);
            }
            finally
            {
                Environment.SetEnvironmentVariable("CN_TEST_DIR", null);
            }
        }

        // ---------- Clean ----------

        [Fact]
        public void Clean_RemovesContentKeepsRoot()
        {
            WriteFile("a.bin", 100);
            WriteFile(Path.Combine("sub", "nested", "b.bin"), 200);

            var result = _service.Clean(1, _dir);

            Assert.True(result.Cleaned);
            Assert.Equal(0, result.FailedFiles);
            Assert.Equal(0, result.RemainingBytes);
            Assert.True(Directory.Exists(_dir), "корневая папка должна сохраниться");
            Assert.Empty(Directory.GetFiles(_dir, "*", SearchOption.AllDirectories));
        }

        [Fact]
        public void Clean_CountsLockedFileAsFailed()
        {
            var lockedPath = Path.Combine(_dir, "locked.bin");
            File.WriteAllBytes(lockedPath, new byte[500]);
            WriteFile("free.bin", 10);

            using (File.Open(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var result = _service.Clean(1, _dir);

                Assert.True(result.Cleaned);
                Assert.Equal(1, result.FailedFiles);
                Assert.Equal(500, result.RemainingBytes);
                Assert.True(File.Exists(lockedPath), "занятый файл должен остаться");
                Assert.False(File.Exists(Path.Combine(_dir, "free.bin")), "свободный файл удаляется");
            }
        }

        [Fact]
        public void Clean_MissingDir_NotCleanedNoThrow()
        {
            var result = _service.Clean(1, Path.Combine(_dir, "no-such-dir"));

            Assert.False(result.Cleaned);
            Assert.Equal(0, result.FailedFiles);
        }

        // ---------- ComputeSystemStatus (пороги-паритет, пересматриваются в тикете 05) ----------

        private const long GB = 1024L * 1024 * 1024;

        [Theory]
        [InlineData(1L * GB, 256L * GB, "Критично!", "#ef4444")]           // < 2 ГБ
        [InlineData(2L * GB, 256L * GB, "Критично!", "#ef4444")]           // ровно 2 ГБ: 0.8% < 5%
        [InlineData(3L * GB, 100L * GB, "Критично!", "#ef4444")]           // 3% < 5%
        [InlineData(5L * GB, 50L * GB, "Требуется внимание", "#f59e0b")]   // 10%, но < 10 ГБ
        [InlineData(9L * GB, 100L * GB, "Требуется внимание", "#f59e0b")]
        [InlineData(10L * GB, 100L * GB, "Отлично", "#2ab674")]            // ровно 10 ГБ
        [InlineData(50L * GB, 256L * GB, "Отлично", "#2ab674")]
        public void ComputeSystemStatus_ThresholdTable(long freeBytes, long totalBytes, string expectedText, string expectedColor)
        {
            var status = _service.ComputeSystemStatus(freeBytes, totalBytes);

            Assert.Equal(expectedText, status.StatusText);
            Assert.Equal(expectedColor, status.StatusColor);
            Assert.Contains("Свободно", status.Details);
        }

        [Fact]
        public void ComputeSystemStatus_ReturnsSomethingOnRealMachine()
        {
            var status = _service.ComputeSystemStatus();

            Assert.False(string.IsNullOrEmpty(status.StatusText));
            Assert.False(string.IsNullOrEmpty(status.Details));
        }

        // ---------- FormatSize ----------

        [Theory]
        [InlineData(0, "0 Б")]
        [InlineData(1024, "1 КБ")]
        [InlineData(1024L * 1024, "1 МБ")]
        [InlineData(1024L * 1024 * 1024, "1 ГБ")]
        public void FormatSize_Units(long bytes, string expected)
        {
            Assert.Equal(expected, CleaningService.FormatSize(bytes));
        }
    }
}
