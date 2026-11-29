using System;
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

        public void Dispose()
        {
            try
            {
                using var uninstall = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", writable: true);
                if (uninstall == null)
                    return;
                foreach (var name in uninstall.GetSubKeyNames().Where(n => n.StartsWith(TestPrefix, StringComparison.OrdinalIgnoreCase)))
                    uninstall.DeleteSubKeyTree(name);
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

        [Fact]
        public void ListInstalledPrograms_IncludesRealPrograms()
        {
            var programs = _service.ListInstalledPrograms();

            Assert.True(programs.Count > 10, "на реальной машине установлено больше 10 записей");
            Assert.All(programs, p => Assert.False(string.IsNullOrEmpty(p.Name)));
        }
    }
}
