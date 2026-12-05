using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CleanerProWPF.Services;
using Microsoft.Win32;
using Xunit;
using LeftoverConfidence = CleanerProWPF.Services.UninstallService.LeftoverConfidence;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Двухуровневая уверенность остатков (v1.6 тикет 04, ADR-0006): «Точно» и «Похоже».
    /// Все папки — во временных корнях; чужие программы — временные записи HKCU.
    /// </summary>
    public class LeftoverConfidenceTests : IDisposable
    {
        private const string TestPrefix = "cn-test-";
        private readonly List<string> _tempDirs = new List<string>();

        public void Dispose()
        {
            foreach (var dir in _tempDirs)
            {
                try { Directory.Delete(dir, true); } catch { }
            }
            try
            {
                using var uninstall = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", writable: true);
                if (uninstall != null)
                    foreach (var name in uninstall.GetSubKeyNames().Where(n => n.StartsWith(TestPrefix, StringComparison.OrdinalIgnoreCase)))
                        uninstall.DeleteSubKeyTree(name);
            }
            catch { }
            try
            {
                // ключ теста «реестр: только точно»
                Registry.CurrentUser.DeleteSubKeyTree(@"SOFTWARE\cn-sim-key-test", false);
            }
            catch { }
        }

        private UninstallService ServiceWithRoot(out string root)
        {
            root = Path.Combine(Path.GetTempPath(), "cn-conf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            _tempDirs.Add(root);
            return new UninstallService(new[] { root });
        }

        private string Folder(string root, string relative)
        {
            var dir = Path.Combine(root, relative);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "data.bin"), new byte[16]);
            return dir;
        }

        private static InstalledProgram Program(string name, string publisher = "")
        {
            return new InstalledProgram { Name = name, Publisher = publisher, RegistryKeyPath = @"HKEY_CURRENT_USER\SOFTWARE\cn-test-none" };
        }

        private void RegisterOtherProgram(string suffix, string displayName)
        {
            using var uninstall = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            using var key = uninstall.CreateSubKey(TestPrefix + suffix);
            key.SetValue("DisplayName", displayName);
        }

        [Fact]
        public void FindLeftovers_ExactNameFolder_ConfidenceExact()
        {
            var service = ServiceWithRoot(out var root);
            var dir = Folder(root, "Exact App");

            var leftovers = service.FindLeftovers(Program("Exact App"));

            var found = Assert.Single(leftovers.Files);
            Assert.Equal(dir, found.Path);
            Assert.Equal(LeftoverConfidence.Exact, found.Confidence);
        }

        // ---------- Уровень «Похоже»: базовое имя ----------

        [Theory]
        [InlineData("Notepad++ (64-bit x64)", "Notepad++")]
        [InlineData("Mozilla Firefox 92.0.1 (x64)", "Mozilla Firefox")]
        [InlineData("Mozilla Firefox 92.0.1 en-US", "Mozilla Firefox")]
        [InlineData("Photoshop Elements 2024", "Photoshop Elements")]
        [InlineData("7-Zip 24.09 (x64)", "7-Zip")]
        [InlineData("My App v2.1", "My App")]
        [InlineData("My App x64", "My App")]
        [InlineData("My App 64-bit", "My App")]
        [InlineData("Visual Studio Code (User)", "Visual Studio Code")]
        public void FindLeftovers_FolderNamedByBaseName_ConfidenceSimilar(string programName, string folderName)
        {
            var service = ServiceWithRoot(out var root);
            var dir = Folder(root, folderName);

            var leftovers = service.FindLeftovers(Program(programName));

            var found = Assert.Single(leftovers.Files);
            Assert.Equal(dir, found.Path);
            Assert.Equal(LeftoverConfidence.Similar, found.Confidence);
        }

        [Theory]
        // Одиночное число — не версия: «Portal 2» и «Portal» — разные игры
        [InlineData("Portal 2", "Portal")]
        [InlineData("Doom 3", "Doom")]
        [InlineData("Java 8 Update 361", "Java 8 Update")]
        // Приставка без слова — не совпадение
        [InlineData("Notepad++", "Notepad++ Plugin Manager")]
        [InlineData("Mozilla Firefox", "Mozilla")]
        // Общая приставка издателя не делает папку родственной
        [InlineData("Microsoft Edge", "Microsoft Visual Studio")]
        public void FindLeftovers_UnrelatedFolder_NotFound(string programName, string folderName)
        {
            var service = ServiceWithRoot(out var root);
            Folder(root, folderName);

            var leftovers = service.FindLeftovers(Program(programName));

            Assert.Empty(leftovers.Files);
        }

        // ---------- Уровень «Похоже»: вложенная папка издателя ----------

        [Theory]
        [InlineData("Some Game", "Acme Studios", "Acme Studios\\Some Game")]
        [InlineData("Game X 2.0", "Acme", "Acme\\Game X")]
        public void FindLeftovers_FolderNestedUnderPublisher_ConfidenceSimilar(string programName, string publisher, string relative)
        {
            var service = ServiceWithRoot(out var root);
            var dir = Folder(root, relative);

            var leftovers = service.FindLeftovers(Program(programName, publisher));

            var found = Assert.Single(leftovers.Files);
            Assert.Equal(dir, found.Path);
            Assert.Equal(LeftoverConfidence.Similar, found.Confidence);
        }

        [Theory]
        // Чужая папка внутри папки издателя
        [InlineData("Some Game", "Acme Studios", "Acme Studios\\Other Game")]
        // Та же папка, но под другим издателем — не проверяется
        [InlineData("Some Game", "Acme Studios", "Rival Corp\\Some Game")]
        // Без издателя вложенные папки не проверяются
        [InlineData("Some Game", "", "Acme Studios\\Some Game")]
        public void FindLeftovers_UnrelatedNestedFolder_NotFound(string programName, string publisher, string relative)
        {
            var service = ServiceWithRoot(out var root);
            Folder(root, relative);

            var leftovers = service.FindLeftovers(Program(programName, publisher));

            Assert.Empty(leftovers.Files);
        }

        // ---------- Исключение чужих программ на уровне «Похоже» ----------

        [Fact]
        public void FindLeftovers_SimilarFolder_NamedAsOtherInstalledProgram_Excluded()
        {
            // Удаляем «CN Base Twin (x64)», но параллельно установлена «CN Base Twin»:
            // папка с её именем — её данные, не остаток
            RegisterOtherProgram("basetwin", "CN Base Twin");
            var service = ServiceWithRoot(out var root);
            Folder(root, "CN Base Twin");

            var leftovers = service.FindLeftovers(Program("CN Base Twin (x64)"));

            Assert.Empty(leftovers.Files);
        }

        // ---------- Издатель не должен уводить скан за пределы корня ----------

        [Theory]
        [InlineData(true)]  // абсолютный путь
        [InlineData(false)] // относительный путь вверх («..\..»)
        public void FindLeftovers_PublisherIsAPath_DoesNotScanOutsideRoot(bool absolute)
        {
            var outside = Path.Combine(Path.GetTempPath(), "cn-conf-out-" + Guid.NewGuid().ToString("N"));
            _tempDirs.Add(outside);
            var service = ServiceWithRoot(out var root);
            Folder(outside, "cn-trap-game");
            var publisher = absolute ? outside : Path.GetRelativePath(root, outside);

            var leftovers = service.FindLeftovers(new InstalledProgram
            {
                Name = "cn-trap-game",
                Publisher = publisher,
                RegistryKeyPath = @"HKEY_CURRENT_USER\SOFTWARE\cn-test-none"
            });

            Assert.Empty(leftovers.Files);
        }

        // ---------- Честный перечень проверенных мест ----------

        [Fact]
        public void FindLeftovers_MissingRoot_ReportedAsInaccessibleNotAsChecked()
        {
            var missing = Path.Combine(Path.GetTempPath(), "cn-missing-" + Guid.NewGuid().ToString("N"));
            var service = ServiceWithRoot(out var root);
            var withMissing = new UninstallService(new[] { root, missing });

            var leftovers = withMissing.FindLeftovers(Program("cn-nothing-xyz"));

            Assert.Contains(leftovers.SearchedLocations, l => l == root);
            Assert.Contains(leftovers.SearchedLocations, l => l.StartsWith(missing) && l.Contains("недоступ"));
            Assert.DoesNotContain(leftovers.SearchedLocations, l => l == missing);
        }

        [Fact]
        public void FindLeftovers_PublisherFolderSearched_ListedAmongSearchedLocations()
        {
            var service = ServiceWithRoot(out var root);
            Directory.CreateDirectory(Path.Combine(root, "Acme"));

            var leftovers = service.FindLeftovers(Program("Some Game", "Acme"));

            Assert.Contains(Path.Combine(root, "Acme"), leftovers.SearchedLocations);
        }

        // ---------- Защита имён зарегистрированных переносимых программ ----------

        [Theory]
        [InlineData("Foo")]          // точное совпадение имени
        [InlineData("Foo (x64)")]    // базовое имя (уровень «Похоже»)
        public void FindLeftovers_FolderOfPortableProgramWithSameName_NotOffered(string programName)
        {
            // Удаляем установленную «Foo», но рядом живёт переносимая «Foo»:
            // папка с её именем — её данные, не остаток
            var service = ServiceWithRoot(out var root);
            Folder(root, "Foo");

            var leftovers = service.FindLeftovers(Program(programName), protectedNames: new[] { "Foo" });

            Assert.Empty(leftovers.Files);
        }

        [Theory]
        [InlineData("Foo")]
        [InlineData("Foo (x64)")]
        public void FindLeftovers_WithoutPortableNames_SameFolderIsOffered(string programName)
        {
            // контроль: без переносимого двойника та же папка — обычный остаток
            var service = ServiceWithRoot(out var root);
            Folder(root, "Foo");

            var leftovers = service.FindLeftovers(Program(programName));

            Assert.Single(leftovers.Files);
        }

        // ---------- Реестр: только точно ----------

        [Fact]
        public void FindLeftovers_RegistryKey_BaseNameOnly_NotReported()
        {
            using (var key = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\cn-sim-key-test"))
            {
                key.SetValue("marker", 1);
            }

            var service = ServiceWithRoot(out var root);

            var byBaseName = service.FindLeftovers(Program("cn-sim-key-test (64-bit)"));
            var byExactName = service.FindLeftovers(Program("cn-sim-key-test"));

            Assert.Empty(byBaseName.RegistryKeys);
            Assert.Contains(byExactName.RegistryKeys, k => k.Path == @"HKEY_CURRENT_USER\Software\cn-sim-key-test");
        }

        // ---------- Корни скана ----------

        [Fact]
        public void DefaultScanRoots_IncludesDocumentsAndTemp()
        {
            var roots = UninstallService.DefaultScanRoots();

            Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), roots);
            Assert.Contains(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), roots);
            Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), roots);
            Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), roots);
            Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), roots);
        }
    }
}
