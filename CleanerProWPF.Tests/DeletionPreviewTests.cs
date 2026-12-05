using System;
using System.IO;
using System.Linq;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Dry-run «Показать, что будет удалено» (v1.2 тикет 06): EnumerateDeletions
    /// возвращает до 200 записей (путь + размер) и полные итоги, reparse-ссылки
    /// помечаются и не раскрываются, ничего не удаляет.
    /// </summary>
    public class DeletionPreviewTests : IDisposable
    {
        private readonly CleaningService _service = new CleaningService();
        private readonly string _dir;

        public DeletionPreviewTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "cn-preview-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
            // после удаления junction внутри каталога рекурсивное удаление иногда
            // оставляет сам пустой каталог — убираем и его
            try { Directory.Delete(_dir, false); } catch { }
        }

        private string WriteFile(string relativePath, int byteCount)
        {
            var full = Path.Combine(_dir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, new byte[byteCount]);
            return full;
        }

        [Fact]
        public void EnumerateDeletions_FilesAndNested_TotalsCountEverything()
        {
            WriteFile("a.bin", 100);
            WriteFile(Path.Combine("sub", "b.bin"), 200);
            WriteFile(Path.Combine("sub", "nested", "c.bin"), 300);

            var preview = _service.EnumerateDeletions(_dir);

            Assert.False(preview.Failed);
            Assert.Equal(3, preview.TotalEntries);
            Assert.Equal(600, preview.TotalBytes);
            Assert.Equal(3, preview.Entries.Count);
            Assert.All(preview.Entries, e => Assert.False(e.IsLink));
        }

        [Fact]
        public void EnumerateDeletions_Limit200_TotalsBeyondLimit()
        {
            for (int i = 0; i < 210; i++)
                WriteFile("f" + i.ToString("D3") + ".bin", 10);

            var preview = _service.EnumerateDeletions(_dir);

            Assert.Equal(200, preview.Entries.Count);
            Assert.Equal(210, preview.TotalEntries);
            Assert.Equal(2100, preview.TotalBytes);
        }

        [Fact]
        public void EnumerateDeletions_ExplicitLimit_ReturnsUpToIt()
        {
            // удаление переносимой программы показывает полный список содержимого (v1.6 тикет 06)
            for (int i = 0; i < 210; i++)
                WriteFile("f" + i.ToString("D3") + ".bin", 10);

            var preview = _service.EnumerateDeletions(_dir, maxEntries: int.MaxValue);

            Assert.Equal(210, preview.Entries.Count);
            Assert.Equal(210, preview.TotalEntries);
        }

        [Fact]
        public void EnumerateDeletions_LinkMarkedAndNotExpanded()
        {
            var external = Path.Combine(Path.GetTempPath(), "cn-preview-ext-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(external);
            File.WriteAllBytes(Path.Combine(external, "target.bin"), new byte[500]);
            try
            {
                WriteFile("a.bin", 100);
                TestJunction.Create(Path.Combine(_dir, "link"), external);

                var preview = _service.EnumerateDeletions(_dir);

                Assert.Equal(2, preview.TotalEntries); // файл + сама ссылка, цель не раскрывается
                Assert.Equal(100, preview.TotalBytes); // размер цели не считается
                var link = preview.Entries.Single(e => e.IsLink);
                Assert.EndsWith("link", link.Path);
                Assert.True(link.Size == 0);
                Assert.Single(preview.Entries, e => !e.IsLink);
            }
            finally
            {
                try { Directory.Delete(external, true); } catch { }
            }
        }

        [Fact]
        public void EnumerateDeletions_EmptyFolder_ZeroEntriesNotFailed()
        {
            var preview = _service.EnumerateDeletions(_dir);

            Assert.False(preview.Failed);
            Assert.Empty(preview.Entries);
            Assert.Equal(0, preview.TotalEntries);
            Assert.Equal(0, preview.TotalBytes);
        }

        [Fact]
        public void EnumerateDeletions_LinkRoot_MarkedNotEntered()
        {
            var external = Path.Combine(Path.GetTempPath(), "cn-preview-root-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(external);
            File.WriteAllBytes(Path.Combine(external, "target.bin"), new byte[500]);
            try
            {
                TestJunction.Create(Path.Combine(_dir, "rootlink"), external);

                var preview = _service.EnumerateDeletions(Path.Combine(_dir, "rootlink"));

                Assert.False(preview.Failed);
                Assert.Equal(1, preview.TotalEntries);
                // цель ссылки не считается — она не будет удалена
                Assert.Equal(0, preview.TotalBytes);
                var link = Assert.Single(preview.Entries);
                Assert.True(link.IsLink);
                Assert.EndsWith("rootlink", link.Path);
            }
            finally
            {
                try { Directory.Delete(external, true); } catch { }
            }
        }

        [Fact]
        public void EnumerateDeletions_MissingPath_Failed()
        {
            var preview = _service.EnumerateDeletions(Path.Combine(_dir, "no-such-dir"));

            Assert.True(preview.Failed);
            Assert.True(preview.Missing);
        }

        [Fact]
        public void EnumerateDeletions_DeletesNothing()
        {
            var file = WriteFile("a.bin", 100);

            _service.EnumerateDeletions(_dir);

            Assert.True(File.Exists(file), "dry-run ничего не удаляет");
        }
    }
}
