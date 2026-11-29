using System;
using System.Diagnostics;
using System.IO;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Reparse-безопасный обход (тикет v1.2 №01): junction внутри очищаемого пути
    /// не перечисляется и не удаляется, цель ссылки остаётся нетронутой.
    /// Junction создаётся через mklink /J — прав администратора не требует.
    /// </summary>
    public class ReparseTraversalTests : IDisposable
    {
        private readonly CleaningService _service = new CleaningService();
        private readonly string _root;      // очищаемый каталог
        private readonly string _external;  // каталог ВНЕ очищаемого — цель junction

        public ReparseTraversalTests()
        {
            var baseDir = Path.Combine(Path.GetTempPath(), "cn-reparse-" + Guid.NewGuid().ToString("N"));
            _root = Path.Combine(baseDir, "root");
            _external = Path.Combine(baseDir, "external");
            Directory.CreateDirectory(_root);
            Directory.CreateDirectory(_external);
        }

        public void Dispose()
        {
            // Сначала сносим сами ссылки (только link, не цель), затем каталоги.
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
                {
                    if (new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
                        Directory.Delete(dir, false);
                }
            }
            catch { }
            try { Directory.Delete(_root, true); } catch { }
            try { Directory.Delete(_external, true); } catch { }
        }

        private void WriteInRoot(string relativePath, int byteCount)
        {
            var full = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, new byte[byteCount]);
        }

        private static void MakeJunction(string link, string target)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var process = Process.Start(psi))
            {
                var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                if (!process.WaitForExit(10000))
                    process.Kill();
                Assert.True(Directory.Exists(link), $"junction не создалась: {output.Trim()}");
            }
        }

        // ---------- Анализ ----------

        [Fact]
        public void Analyze_DoesNotFollowJunction_CountsItAsSkippedLink()
        {
            File.WriteAllBytes(Path.Combine(_external, "target.bin"), new byte[123]);
            WriteInRoot("junk.bin", 100);
            WriteInRoot(Path.Combine("sub", "deep.bin"), 200);
            MakeJunction(Path.Combine(_root, "link"), _external);

            var result = _service.Analyze(1, _root);

            Assert.Equal(300, result.Size); // 100 + 200, без 123 из цели ссылки
            Assert.Equal(1, result.SkippedLinks);
            Assert.False(result.Failed);
        }

        [Fact]
        public void Analyze_NestedJunction_IsSkippedToo()
        {
            WriteInRoot(Path.Combine("sub", "real.bin"), 50);
            File.WriteAllBytes(Path.Combine(_external, "target.bin"), new byte[123]);
            MakeJunction(Path.Combine(_root, "sub", "link"), _external);

            var result = _service.Analyze(1, _root);

            Assert.Equal(50, result.Size);
            Assert.Equal(1, result.SkippedLinks);
        }

        [Fact]
        public void Analyze_NormalDirectory_NoSkippedLinks()
        {
            WriteInRoot("a.bin", 10);

            var result = _service.Analyze(1, _root);

            Assert.Equal(10, result.Size);
            Assert.Equal(0, result.SkippedLinks);
        }

        // ---------- Очистка «насовсем» ----------

        [Fact]
        public void CleanPermanent_JunctionTargetSurvives_LinkCountedAsSkipped()
        {
            var externalFile = Path.Combine(_external, "precious.bin");
            File.WriteAllBytes(externalFile, new byte[123]);
            WriteInRoot("junk.bin", 100);
            WriteInRoot(Path.Combine("sub", "deep.bin"), 200);
            var junction = Path.Combine(_root, "link");
            MakeJunction(junction, _external);

            var result = _service.Clean(1, _root, permanent: true);

            Assert.True(result.Cleaned);
            Assert.Equal(1, result.SkippedLinks);
            Assert.Equal(0, result.FailedFiles);
            Assert.True(File.Exists(externalFile), "цель ссылки должна уцелеть");
            Assert.True(Directory.Exists(junction), "сама ссылка не удаляется");
            Assert.False(File.Exists(Path.Combine(_root, "junk.bin")), "обычное содержимое удаляется");
            Assert.True(Directory.Exists(_root), "корневая папка сохраняется");
        }

        [Fact]
        public void CleanPermanent_RemovesEmptySubdirectories_KeepsRoot()
        {
            WriteInRoot(Path.Combine("sub", "nested", "deep.bin"), 200);

            var result = _service.Clean(1, _root, permanent: true);

            Assert.True(result.Cleaned);
            Assert.True(Directory.Exists(_root), "корень сохраняется");
            Assert.False(Directory.Exists(Path.Combine(_root, "sub")), "пустые подпапки убираются (паритет v1.1)");
        }

        [Fact]
        public void CleanPermanent_LockedFileInSubdir_CountsFileAndDir()
        {
            var sub = Path.Combine(_root, "sub");
            Directory.CreateDirectory(sub);
            var lockedPath = Path.Combine(sub, "locked.bin");
            File.WriteAllBytes(lockedPath, new byte[500]);

            using (File.Open(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var result = _service.Clean(1, _root, permanent: true);

                Assert.True(result.Cleaned);
                Assert.True(File.Exists(lockedPath), "занятый файл остаётся");
                Assert.True(Directory.Exists(sub), "подпапка с занятым файлом не сносится");
                Assert.Equal(2, result.FailedFiles); // файл + несносимая папка (паритет v1.1)
                Assert.Equal(500, result.RemainingBytes);
            }
        }

        [Fact]
        public void CleanPermanent_UnreadableSubdirectory_ReportsDenied()
        {
            WriteInRoot("free.bin", 10);
            var sub = Path.Combine(_root, "locked-dir");
            Directory.CreateDirectory(sub);

            var denySid = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            var denyRule = new System.Security.AccessControl.FileSystemAccessRule(
                denySid, System.Security.AccessControl.FileSystemRights.ListDirectory,
                System.Security.AccessControl.AccessControlType.Deny);
            var subInfo = new DirectoryInfo(sub);
            var security = subInfo.GetAccessControl();
            security.AddAccessRule(denyRule);
            subInfo.SetAccessControl(security);
            try
            {
                var result = _service.Clean(1, _root, permanent: true);

                Assert.True(result.Denied, "нечитаемая подпапка — честный отказ в результате");
                Assert.False(File.Exists(Path.Combine(_root, "free.bin")), "читаемая часть удаляется");
            }
            finally
            {
                // Папка могла быть снесена очисткой (пустая, DELETE-право не запрещено)
                if (Directory.Exists(sub))
                {
                    var restored = new DirectoryInfo(sub).GetAccessControl();
                    restored.RemoveAccessRuleSpecific(denyRule);
                    new DirectoryInfo(sub).SetAccessControl(restored);
                }
            }
        }

        // ---------- Очистка в корзину ----------

        [Fact]
        public void CleanToRecycleBin_JunctionNotSentToBin_TargetSurvives()
        {
            var externalFile = Path.Combine(_external, "precious.bin");
            File.WriteAllBytes(externalFile, new byte[123]);
            WriteInRoot("junk.bin", 100);
            var junction = Path.Combine(_root, "link");
            MakeJunction(junction, _external);

            var result = _service.Clean(1, _root, permanent: false);

            Assert.True(result.Cleaned);
            Assert.Equal(1, result.SkippedLinks);
            Assert.True(Directory.Exists(junction), "ссылка не отправляется в корзину");
            Assert.True(File.Exists(externalFile), "цель ссылки уцелела");
            Assert.False(File.Exists(Path.Combine(_root, "junk.bin")), "обычный файл уходит в корзину");
        }

        // ---------- Ссылка как сам очищаемый путь ----------

        [Fact]
        public void Analyze_ReparseRoot_IsNotEntered()
        {
            File.WriteAllBytes(Path.Combine(_external, "target.bin"), new byte[123]);
            var junction = Path.Combine(_root, "link");
            MakeJunction(junction, _external);

            var result = _service.Analyze(1, junction);

            Assert.Equal(0, result.Size);
            Assert.Equal(1, result.SkippedLinks);
            Assert.False(result.Failed);
        }

        [Fact]
        public void Clean_ReparseRoot_NothingDeleted()
        {
            var externalFile = Path.Combine(_external, "precious.bin");
            File.WriteAllBytes(externalFile, new byte[123]);
            var junction = Path.Combine(_root, "link");
            MakeJunction(junction, _external);

            var result = _service.Clean(1, junction, permanent: true);

            Assert.False(result.Cleaned, "ссылка как путь не очищается");
            Assert.Equal(1, result.SkippedLinks);
            Assert.True(File.Exists(externalFile), "цель ссылки уцелела");
        }
    }
}
