using System;
using System.IO;
using System.Linq;
using CleanerProWPF.Services;
using Xunit;
using Microsoft.Win32;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Инвентарь установленных программ (v1.5 тикет 01): реестр Uninstall
    /// трёх кустов; временные ключи создаются в HKCU и убираются тестом.
    /// </summary>
    public class UninstallServiceInventoryTests : IDisposable
    {
        private const string TestPrefix = "cn-test-";
        private readonly UninstallService _service = new UninstallService();
        private readonly string _manifestDir = Path.Combine(Path.GetTempPath(), "cn-manifest-" + Guid.NewGuid().ToString("N"));

        public UninstallServiceInventoryTests()
        {
            // манифесты удаления «насовсем» — во временную папку, а не в реальный профиль
            Directory.CreateDirectory(_manifestDir);
            _service.DeletionDirectory = _manifestDir;
        }

        public void Dispose()
        {
            try { Directory.Delete(_manifestDir, true); } catch { }
            try
            {
                using var uninstall = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", writable: true);
                if (uninstall == null)
                    return;
                foreach (var name in uninstall.GetSubKeyNames().Where(n => n.StartsWith(TestPrefix, StringComparison.OrdinalIgnoreCase)))
                    uninstall.DeleteSubKeyTree(name);
            }
            catch { }
            try
            {
                // ключ теста «находит ключ реестра HKCU» — не оставлять в реальном реестре
                Registry.CurrentUser.DeleteSubKeyTree(@"SOFTWARE\cn-leftover-test-key", false);
            }
            catch { }
        }

        private RegistryKey CreateTestEntry(string suffix, string displayName, string uninstallString = "cmd /c echo test", string publisher = "CN Test", int sizeKb = 1024)
        {
            using var uninstall = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            var key = uninstall.CreateSubKey(TestPrefix + suffix);
            if (displayName != null) key.SetValue("DisplayName", displayName);
            if (uninstallString != null) key.SetValue("UninstallString", uninstallString);
            if (publisher != null) key.SetValue("Publisher", publisher);
            key.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
            return key;
        }

        private static string NewTempRoot()
        {
            var root = Path.Combine(Path.GetTempPath(), "cn-scanroot-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static void DeleteTempRoot(string root)
        {
            try { Directory.Delete(root, true); } catch { }
        }

        [Fact]
        public void ListInstalledPrograms_FindsTempEntry_WithFields()
        {
            CreateTestEntry("full", "CN Тестовая Программа", publisher: "CN Издатель", sizeKb: 2048);

            var programs = _service.ListInstalledPrograms();

            var found = programs.FirstOrDefault(p => p.Name == "CN Тестовая Программа");
            Assert.NotNull(found);
            Assert.Equal("CN Издатель", found.Publisher);
            Assert.True(found.HasUninstaller);
            Assert.True(found.EstimatedSizeBytes > 0);
            Assert.False(string.IsNullOrEmpty(found.RegistryKeyPath));
        }

        [Fact]
        public void ListInstalledPrograms_EntryWithoutUninstaller_Marked()
        {
            CreateTestEntry("nouninst", "CN Без Деинсталлятора", uninstallString: null);

            var programs = _service.ListInstalledPrograms();

            var found = programs.FirstOrDefault(p => p.Name == "CN Без Деинсталлятора");
            Assert.NotNull(found);
            Assert.False(found.HasUninstaller);
        }

        [Fact]
        public void IsProgramGone_WithKey_False()
        {
            CreateTestEntry("gone1", "CN Ещё Тут");
            var program = _service.ListInstalledPrograms().FirstOrDefault(p => p.Name == "CN Ещё Тут");
            Assert.NotNull(program);

            Assert.False(_service.IsProgramGone(program), "ключ на месте — деинсталляция не завершена");
        }

        [Fact]
        public void IsProgramGone_AfterKeyDeleted_True()
        {
            var key = CreateTestEntry("gone2", "CN Уже Удалена");
            var program = _service.ListInstalledPrograms().FirstOrDefault(p => p.Name == "CN Уже Удалена");
            Assert.NotNull(program);
            key.Close();

            using var uninstall = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", writable: true);
            uninstall.DeleteSubKeyTree(TestPrefix + "gone2");

            Assert.True(_service.IsProgramGone(program), "запись исчезла — деинсталляция завершена");
        }

        [Fact]
        public void LaunchUninstaller_CmdExit_ReturnsProcess()
        {
            var proc = _service.LaunchUninstaller("cmd /c exit");

            Assert.NotNull(proc);
            proc.WaitForExit(10000);
        }

        [Theory]
        [InlineData("\"C:\\apps\\unins000.exe\" /S", "C:\\apps\\unins000.exe", "/S")]
        [InlineData("MsiExec.exe /I{GUID}", "MsiExec.exe", "/I{GUID}")]
        [InlineData("C:\\apps\\unins.exe", "C:\\apps\\unins.exe", "")]
        public void SplitUninstallCommand_ParsesQuotesAndArgs(string input, string exe, string args)
        {
            var (parsedExe, parsedArgs) = UninstallService.SplitUninstallCommand(input);
            Assert.Equal(exe, parsedExe);
            Assert.Equal(args, parsedArgs);
        }

        // ---------- Остатки (v1.5 тикет 03) ----------

        [Fact]
        public void FindLeftovers_FindsExactNameFolder_InScanRoot()
        {
            var root = NewTempRoot();
            var dir = Path.Combine(root, "cn-leftover-test-program");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "config.ini"), new byte[100]);
            try
            {
                var service = new UninstallService(new[] { root });
                var program = new InstalledProgram
                {
                    Name = "cn-leftover-test-program",
                    Publisher = "CN",
                    RegistryKeyPath = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\cn-test-none",
                    HasUninstaller = true
                };

                var leftovers = service.FindLeftovers(program);

                Assert.Contains(leftovers.Files, f => f.Path == dir);
                Assert.True(leftovers.Files.First(f => f.Path == dir).SizeBytes >= 100);
            }
            finally
            {
                DeleteTempRoot(root);
            }
        }

        [Fact]
        public void FindLeftovers_PrefixOnlyName_NotFound()
        {
            // «Mozilla Firefox» не должна находить папку «Mozilla»: приставка без слова —
            // не совпадение ни на одном уровне (ADR-0006)
            var root = NewTempRoot();
            var dir = Path.Combine(root, "cn-leftover-partial");
            Directory.CreateDirectory(dir);
            try
            {
                var service = new UninstallService(new[] { root });
                var program = new InstalledProgram
                {
                    Name = "cn-leftover-partial-test-program",
                    RegistryKeyPath = @"HKEY_CURRENT_USER\SOFTWARE\cn-test-none"
                };

                var leftovers = service.FindLeftovers(program);

                Assert.Empty(leftovers.Files);
            }
            finally
            {
                DeleteTempRoot(root);
            }
        }

        [Fact]
        public void FindLeftovers_ExcludesOtherInstalledProgramNames()
        {
            // временная запись-двойник: имя папки-кандидата совпадает с DisplayName другой программы
            var key = CreateTestEntry("twin", "CN Двойник Программа");
            key.Close();

            var root = NewTempRoot();
            var dir = Path.Combine(root, "CN Двойник Программа");
            Directory.CreateDirectory(dir);
            try
            {
                var service = new UninstallService(new[] { root });
                var program = new InstalledProgram
                {
                    Name = "совершенно-другая-программа",
                    RegistryKeyPath = @"HKEY_CURRENT_USER\SOFTWARE\cn-test-none"
                };

                var leftovers = service.FindLeftovers(program);

                Assert.DoesNotContain(leftovers.Files, f => f.Path == dir);
            }
            finally
            {
                DeleteTempRoot(root);
            }
        }

        [Fact]
        public void FindLeftovers_FindsRegistryKey_Hkcu()
        {
            using (var root = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\cn-leftover-test-key"))
            {
                root.SetValue("marker", 1);
            }

            var program = new InstalledProgram
            {
                Name = "cn-leftover-test-key",
                RegistryKeyPath = @"HKEY_CURRENT_USER\SOFTWARE\cn-test-none"
            };

            var leftovers = _service.FindLeftovers(program);

            Assert.Contains(leftovers.RegistryKeys, k => k.Path.Contains("cn-leftover-test-key"));
        }

        [Fact]
        public void FindLeftovers_NothingFound_ReportsEmpty()
        {
            var program = new InstalledProgram
            {
                Name = "cn-nothing-matches-this-name-xyz",
                RegistryKeyPath = @"HKEY_CURRENT_USER\SOFTWARE\cn-test-none"
            };

            var leftovers = _service.FindLeftovers(program);

            Assert.Empty(leftovers.Files);
            Assert.Empty(leftovers.RegistryKeys);
        }

        // ---------- Честный пустой результат (v1.6 тикет 01) ----------

        [Fact]
        public void FindLeftovers_NothingFound_ReportsSearchedLocations()
        {
            var root = NewTempRoot();
            try
            {
                var service = new UninstallService(new[] { root });
                var program = new InstalledProgram
                {
                    Name = "cn-nothing-matches-this-name-xyz",
                    RegistryKeyPath = @"HKEY_CURRENT_USER\SOFTWARE\cn-test-none"
                };

                var leftovers = service.FindLeftovers(program);

                Assert.Empty(leftovers.Files);
                Assert.Contains(root, leftovers.SearchedLocations);
                Assert.Contains(leftovers.SearchedLocations, l => l.StartsWith(@"HKEY_CURRENT_USER\Software\"));
                Assert.Contains(leftovers.SearchedLocations, l => l.StartsWith(@"HKEY_LOCAL_MACHINE\Software\"));
            }
            finally
            {
                DeleteTempRoot(root);
            }
        }

        [Fact]
        public void FindLeftovers_ScansOnlyGivenRoots_NotSystemAppData()
        {
            // Папка лежит в реальном AppData, но сервису передан другой корень — не найдена
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var dir = Path.Combine(appData, "cn-foreign-root-program");
            Directory.CreateDirectory(dir);
            var root = NewTempRoot();
            try
            {
                var service = new UninstallService(new[] { root });
                var program = new InstalledProgram
                {
                    Name = "cn-foreign-root-program",
                    RegistryKeyPath = @"HKEY_CURRENT_USER\SOFTWARE\cn-test-none"
                };

                var leftovers = service.FindLeftovers(program);

                Assert.Empty(leftovers.Files);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
                DeleteTempRoot(root);
            }
        }

        // ---------- Удаление остатков-файлов (v1.5 тикет 04) ----------

        [Fact]
        public void DeleteLeftoverFiles_Permanent_RemovesWholeFolder()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cn-del-leftover-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            File.WriteAllBytes(Path.Combine(dir, "a.bin"), new byte[10]);
            File.WriteAllBytes(Path.Combine(dir, "sub", "b.bin"), new byte[20]);
            try
            {
                _service.DeleteLeftoverFiles(dir, permanent: true);

                Assert.False(Directory.Exists(dir), "папка остатка удаляется ЦЕЛИКОМ (не содержимое)");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Fact]
        public void DeleteLeftoverFiles_ToRecycleBin_FolderGoneButRestorable()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cn-del-recycle-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "a.bin"), new byte[10]);
            try
            {
                _service.DeleteLeftoverFiles(dir, permanent: false);

                Assert.False(Directory.Exists(dir), "папка убрана с места");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Fact]
        public void DeleteLeftoverFiles_JunctionInside_TargetSurvives()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cn-del-junc-" + Guid.NewGuid().ToString("N"));
            var external = Path.Combine(Path.GetTempPath(), "cn-del-junc-ext-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(external);
            File.WriteAllBytes(Path.Combine(dir, "a.bin"), new byte[10]);
            File.WriteAllBytes(Path.Combine(external, "target.bin"), new byte[500]);
            try
            {
                TestJunction.Create(Path.Combine(dir, "link"), external);

                _service.DeleteLeftoverFiles(dir, permanent: true);

                Assert.False(Directory.Exists(dir), "папка остатка удалена");
                Assert.True(File.Exists(Path.Combine(external, "target.bin")), "цель junction уцелела (ADR-0004)");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
                try { Directory.Delete(external, true); } catch { }
            }
        }

        [Fact]
        public void DeleteLeftoverFiles_MissingFolder_DoesNotThrow()
        {
            var missing = Path.Combine(Path.GetTempPath(), "cn-del-missing-" + Guid.NewGuid().ToString("N"));
            _service.DeleteLeftoverFiles(missing, permanent: true); // не бросает
        }

        // ---------- Удаление ключей реестра-остатков (v1.5 тикет 05) ----------

        [Fact]
        public void DeleteRegistryKeys_HkcuTempKey_Deleted()
        {
            using (var root = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\cn-delreg-test-key"))
            {
                root.SetValue("marker", 1);
            }

            _service.DeleteRegistryKeys(new[] { @"HKEY_CURRENT_USER\SOFTWARE\cn-delreg-test-key" });

            Assert.False(_service.RegistryKeyExistsPublic(@"HKEY_CURRENT_USER\SOFTWARE\cn-delreg-test-key"));
        }

        [Fact]
        public void DeleteRegistryKeys_MissingKey_DoesNotThrow()
        {
            _service.DeleteRegistryKeys(new[] { @"HKEY_CURRENT_USER\SOFTWARE\cn-delreg-missing-xyz" });
        }

        [Fact]
        public void FindLeftovers_DoubleRegistration_OwnLeftoversNotExcluded()
        {
            // Программа зарегистрирована дважды (HKLM+HKCU): её собственное имя
            // не должно попадать в исключения — иначе остатки душатся «чисто»
            CreateTestEntry("self1", "CN Дубль Программа");
            CreateTestEntry("self2", "CN Дубль Программа");

            var root = NewTempRoot();
            var dir = Path.Combine(root, "CN Дубль Программа");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "data.bin"), new byte[50]);
            try
            {
                var service = new UninstallService(new[] { root });
                var program = new InstalledProgram
                {
                    Name = "CN Дубль Программа",
                    RegistryKeyPath = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\cn-test-self1"
                };

                var leftovers = service.FindLeftovers(program);

                Assert.Contains(leftovers.Files, f => f.Path == dir);
            }
            finally
            {
                DeleteTempRoot(root);
            }
        }

        [Fact]
        public void DeleteLeftoverFiles_ReparseRoot_OnlyLinkRemoved_TargetSurvives()
        {
            var external = Path.Combine(Path.GetTempPath(), "cn-del-root-ext-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(external);
            File.WriteAllBytes(Path.Combine(external, "target.bin"), new byte[500]);
            var link = Path.Combine(Path.GetTempPath(), "cn-del-root-link-" + Guid.NewGuid().ToString("N"));
            try
            {
                TestJunction.Create(link, external);

                _service.DeleteLeftoverFiles(link, permanent: true);

                Assert.False(Directory.Exists(link), "сама ссылка уходит");
                Assert.True(File.Exists(Path.Combine(external, "target.bin")), "цель ссылки не трогается");
            }
            finally
            {
                try { Directory.Delete(external, true); } catch { }
            }
        }

        [Fact]
        public void ListInstalledPrograms_IncludesRealPrograms()
        {
            var programs = _service.ListInstalledPrograms();

            Assert.True(programs.Count > 10, "на реальной машине установлено больше 10 записей");
            Assert.All(programs, p => Assert.False(string.IsNullOrEmpty(p.Name)));
        }
    }
}
