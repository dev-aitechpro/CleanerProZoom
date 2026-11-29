using System;
using System.IO;
using System.Linq;
using System.Threading;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Отменяемые Анализ и Очистка (v1.2 тикет 04): CancellationToken проверяется
    /// между файлами и каталогами; отмена возвращает флаг и честный остаток,
    /// исключений нет. Отменённый до начала токен ничего не удаляет.
    /// </summary>
    public class CancellationTests : IDisposable
    {
        private readonly CleaningService _service = new CleaningService();
        private readonly string _dir;

        public CancellationTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "cn-cancel-" + Guid.NewGuid().ToString("N"));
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

        [Fact]
        public void Clean_CancelledToken_NothingDeletedNoException()
        {
            WriteFile("a.bin", 100);
            WriteFile(Path.Combine("sub", "b.bin"), 200);

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var result = _service.Clean(1, _dir, permanent: true, cts.Token);

                Assert.True(result.Cancelled);
                // остаток — всё, что не удалено
                Assert.Equal(300, result.RemainingBytes);
            }

            Assert.True(File.Exists(Path.Combine(_dir, "a.bin")), "отмена до начала ничего не удаляет");
            Assert.True(Directory.Exists(_dir), "корень сохраняется");
        }

        [Fact]
        public void Analyze_CancelledToken_ZeroSizeNoException()
        {
            WriteFile("a.bin", 100);

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var result = _service.Analyze(1, _dir, cts.Token);

                Assert.True(result.Cancelled);
                Assert.Equal(0, result.Size);
            }
        }

        [Fact]
        public void Clean_CancelledMidWalk_PartialResultNoException()
        {
            // Широкое дерево: обход заметно дольше таймера отмены
            const int dirs = 3000;
            for (int i = 0; i < dirs; i++)
                WriteFile(Path.Combine("d" + i.ToString("D4"), "f.bin"), 1024);

            using (var cts = new CancellationTokenSource())
            {
                cts.CancelAfter(150);
                var result = _service.Clean(1, _dir, permanent: true, cts.Token);

                Assert.True(result.Cancelled, "обход 3000 каталогов дольше 150 мс — отмена должна сработать");
                Assert.True(result.RemainingBytes > 0, "остаток виден: не всё успело удалиться");
            }

            Assert.True(Directory.Exists(_dir), "корень сохраняется");
            // Часть файлов осталась (обход прерван), корень и структура целы
            Assert.Contains(Directory.GetDirectories(_dir), d => Directory.EnumerateFileSystemEntries(d).Any());
        }

        [Fact]
        public void Analyze_CancelledMidWalk_KeepsPartialSizes()
        {
            const int dirs = 3000;
            for (int i = 0; i < dirs; i++)
                WriteFile(Path.Combine("d" + i.ToString("D4"), "f.bin"), 1024);

            using (var cts = new CancellationTokenSource())
            {
                cts.CancelAfter(150);
                var result = _service.Analyze(1, _dir, cts.Token);

                Assert.True(result.Cancelled);
                Assert.True(result.Size > 0, "уже посчитанные размеры не теряются");
            }
        }

        [Fact]
        public void Clean_FreshToken_NotCancelled()
        {
            WriteFile("a.bin", 100);

            using (var cts = new CancellationTokenSource())
            {
                var result = _service.Clean(1, _dir, permanent: true, cts.Token);

                Assert.False(result.Cancelled);
                Assert.True(result.Cleaned);
            }
        }

        [Fact]
        public void Analyze_FreshToken_NotCancelled()
        {
            WriteFile("a.bin", 100);

            using (var cts = new CancellationTokenSource())
            {
                var result = _service.Analyze(1, _dir, cts.Token);

                Assert.False(result.Cancelled);
                Assert.Equal(100, result.Size);
            }
        }
    }
}
