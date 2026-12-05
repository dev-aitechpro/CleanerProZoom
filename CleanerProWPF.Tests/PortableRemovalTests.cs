using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Удаление Зарегистрированной переносимой программы (v1.6 тикет 06).
    /// Красная линия (Q9): сначала папка фактически исчезла — потом ищем хвосты.
    /// </summary>
    public class PortableRemovalTests : IDisposable
    {
        private readonly List<string> _tempDirs = new List<string>();

        public void Dispose()
        {
            foreach (var dir in _tempDirs)
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private string TempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cn-remove-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            _tempDirs.Add(dir);
            return dir;
        }

        private static PortableProgram Portable(string name, string folder)
        {
            return new PortableProgram { Name = name, FolderPath = folder };
        }

        private UninstallService NewService(string scanRoot)
        {
            // манифесты удаления «насовсем» — во временную папку, а не в реальный профиль
            var manifestDir = Path.Combine(TempDir(), "manifests");
            return new UninstallService(new[] { scanRoot }) { DeletionDirectory = manifestDir };
        }

        [Fact]
        public void RemovePortableProgram_FolderDeleted_LeftoversScanned()
        {
            var scanRoot = TempDir();
            var leftover = Path.Combine(scanRoot, "cn-rm-game");
            Directory.CreateDirectory(leftover);
            File.WriteAllBytes(Path.Combine(leftover, "cfg.ini"), new byte[30]);

            var folder = Path.Combine(TempDir(), "cn-rm-game");
            Directory.CreateDirectory(Path.Combine(folder, "bin"));
            File.WriteAllBytes(Path.Combine(folder, "bin", "game.exe"), new byte[500]);

            var service = NewService(scanRoot);
            var result = service.RemovePortableProgram(Portable("cn-rm-game", folder), permanent: true);

            Assert.True(result.Removed);
            Assert.False(Directory.Exists(folder), "папка переносимой программы удалена целиком");
            Assert.NotNull(result.Leftovers);
            Assert.Contains(result.Leftovers.Files, f => f.Path == leftover);
        }

        [Fact]
        public void RemovePortableProgram_FileInUse_FolderStays_NoLeftoverScan()
        {
            var scanRoot = TempDir();
            var folder = Path.Combine(TempDir(), "cn-rm-locked");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "other.bin"), new byte[10]);
            var lockedPath = Path.Combine(folder, "locked.bin");
            File.WriteAllBytes(lockedPath, new byte[10]);

            var service = NewService(scanRoot);
            using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var result = service.RemovePortableProgram(Portable("cn-rm-locked", folder), permanent: true);

                Assert.False(result.Removed, "занятый файл не удаётся — папка осталась");
                Assert.Null(result.Leftovers); // «программа ещё не удалена» — хвосты не предлагаются
            }
            Assert.True(Directory.Exists(folder));
            Assert.True(File.Exists(lockedPath));
        }

        [Fact]
        public void RemovePortableProgram_MissingFolder_NoLeftoverScan()
        {
            var scanRoot = TempDir();
            var service = NewService(scanRoot);

            var result = service.RemovePortableProgram(
                Portable("cn-rm-gone", Path.Combine(scanRoot, "cn-nowhere-" + Guid.NewGuid().ToString("N"))), permanent: true);

            Assert.False(result.Removed);
            Assert.Null(result.Leftovers);
        }

        [Fact]
        public void RemovePortableProgram_OwnNameAmongProtectedNames_OwnLeftoversStillFound()
        {
            var scanRoot = TempDir();
            var leftover = Path.Combine(scanRoot, "cn-rm-self");
            Directory.CreateDirectory(leftover);

            var folder = Path.Combine(TempDir(), "cn-rm-self");
            Directory.CreateDirectory(folder);

            var service = NewService(scanRoot);
            // интерфейс передаёт имена всех переносимых, включая удаляемую, — своя не защищается от себя
            var result = service.RemovePortableProgram(Portable("cn-rm-self", folder), permanent: true,
                protectedNames: new[] { "cn-rm-self", "Other Portable" });

            Assert.True(result.Removed);
            Assert.Contains(result.Leftovers.Files, f => f.Path == leftover);
        }

        [Fact]
        public void RemovePortableProgram_JunctionInside_TargetSurvives()
        {
            var scanRoot = TempDir();
            var external = TempDir();
            File.WriteAllBytes(Path.Combine(external, "target.bin"), new byte[400]);
            var folder = Path.Combine(TempDir(), "cn-rm-link");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "a.bin"), new byte[10]);

            var service = NewService(scanRoot);
            TestJunction.Create(Path.Combine(folder, "link"), external);

            var result = service.RemovePortableProgram(Portable("cn-rm-link", folder), permanent: true);

            Assert.True(result.Removed);
            Assert.True(File.Exists(Path.Combine(external, "target.bin")), "цель ссылки внутри папки не затронута");
        }
    }
}
