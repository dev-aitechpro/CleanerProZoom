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

        public CleaningServiceTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "cn-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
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

            Assert.False(result.ScanFailed);
            Assert.Equal(300, result.Size);
        }

        [Fact]
        public void Analyze_EmptyDirectory_ZeroWithoutFailure()
        {
            var result = _service.Analyze(1, _dir);

            Assert.False(result.ScanFailed);
            Assert.Equal(0, result.Size);
        }

        [Fact]
        public void Analyze_MissingPath_MarksFailed()
        {
            var result = _service.Analyze(1, Path.Combine(_dir, "no-such-dir"));

            Assert.True(result.ScanFailed);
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

                Assert.False(result.ScanFailed);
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
        [InlineData(1L * GB, 256L * GB, "Критично!", "#ef4444")]
        [InlineData(4L * GB, 1024L * GB, "Критично!", "#ef4444")]
        [InlineData(10L * GB, 256L * GB, "Требуется внимание", "#f59e0b")]
        [InlineData(19L * GB, 256L * GB, "Требуется внимание", "#f59e0b")]
        [InlineData(25L * GB, 256L * GB, "Хорошо", "#2ab674")]   // занято > 85%
        [InlineData(100L * GB, 500L * GB, "Отлично", "#2ab674")] // занято 80%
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
