using System;
using System.IO;
using System.Linq;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Отображение программы в списке (v1.6): значок (тикет 02) и место
    /// хранения (тикет 03). Только разрешение источника — извлечение значка из
    /// файла и внешний вид окна проверяются вручную.
    /// </summary>
    public class UninstallServiceDisplayTests
    {
        private readonly UninstallService _service = new UninstallService(Array.Empty<string>());

        private static string TempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "cn-display-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void Delete(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        // ---------- Значок: три уровня ----------

        [Theory]
        [InlineData("app.exe", @"{0}\app.exe,0")]
        [InlineData("app.exe", @"{0}\app.exe,-1")]
        [InlineData("My App\\app.exe", "\"{0}\\My App\\app.exe\",0")]
        [InlineData("My App\\app.exe", @"{0}\My App\app.exe,0")] // без кавычек, с пробелом в пути
        [InlineData("app.ico", @"{0}\app.ico")]
        public void ResolveIconSource_DisplayIconWithoutFolder_ReturnsIconFile(string relativeFile, string displayIconTemplate)
        {
            var dir = TempDir();
            try
            {
                var file = Path.Combine(dir, relativeFile);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllBytes(file, new byte[1]);
                var program = new InstalledProgram { Name = "P", DisplayIcon = string.Format(displayIconTemplate, dir) };

                Assert.Equal(file, _service.ResolveIconSource(program));
            }
            finally { Delete(dir); }
        }

        [Fact]
        public void ResolveIconSource_MissingIconFileAndNoFolder_ReturnsEmpty()
        {
            // DisplayIcon есть, но файла нет и папки установки нет — заглушка, не битый путь
            var program = new InstalledProgram { Name = "P", DisplayIcon = @"C:\nowhere\missing.ico,0" };

            Assert.Equal("", _service.ResolveIconSource(program));
        }

        [Fact]
        public void ResolveIconSource_EmptyDisplayIcon_UsesFirstExeInInstallFolder()
        {
            var dir = TempDir();
            try
            {
                File.WriteAllBytes(Path.Combine(dir, "zz.exe"), new byte[1]);
                File.WriteAllBytes(Path.Combine(dir, "notes.txt"), new byte[1]);
                File.WriteAllBytes(Path.Combine(dir, "aa.exe"), new byte[1]);
                var program = new InstalledProgram { Name = "P", InstallLocation = dir };

                Assert.Equal(Path.Combine(dir, "aa.exe"), _service.ResolveIconSource(program));
            }
            finally { Delete(dir); }
        }

        [Fact]
        public void ResolveIconSource_MissingIconFile_FallsBackToFolderExe()
        {
            var dir = TempDir();
            try
            {
                File.WriteAllBytes(Path.Combine(dir, "app.exe"), new byte[1]);
                var program = new InstalledProgram
                {
                    Name = "P",
                    DisplayIcon = @"C:\nowhere\missing.exe,0",
                    InstallLocation = dir
                };

                Assert.Equal(Path.Combine(dir, "app.exe"), _service.ResolveIconSource(program));
            }
            finally { Delete(dir); }
        }

        [Fact]
        public void ResolveIconSource_RelativeIconPath_ResolvedAgainstUninstallerFolder()
        {
            var dir = TempDir();
            try
            {
                var exe = Path.Combine(dir, "app.exe");
                File.WriteAllBytes(exe, new byte[1]);
                var program = new InstalledProgram
                {
                    Name = "P",
                    DisplayIcon = "app.exe,0",
                    UninstallString = "\"" + Path.Combine(dir, "unins.exe") + "\" /S"
                };

                Assert.Equal(exe, _service.ResolveIconSource(program));
            }
            finally { Delete(dir); }
        }

        [Fact]
        public void ResolveIconSource_NoDisplayIconAndNoInstallLocation_UsesExeFromUninstallerFolder()
        {
            // место установки известно только по папке деинсталлятора — значок берётся оттуда же
            var dir = TempDir();
            try
            {
                var exe = Path.Combine(dir, "app.exe");
                File.WriteAllBytes(exe, new byte[1]);
                var program = new InstalledProgram
                {
                    Name = "P",
                    UninstallString = "\"" + Path.Combine(dir, "unins.exe") + "\""
                };

                Assert.Equal(exe, _service.ResolveIconSource(program));
            }
            finally { Delete(dir); }
        }

        [Fact]
        public void ResolveIconSource_NothingKnown_ReturnsEmpty()
        {
            var program = new InstalledProgram { Name = "P" };

            Assert.Equal("", _service.ResolveIconSource(program));
        }

        // ---------- Переносимая программа: значок и папка ----------

        [Fact]
        public void ResolveIconSource_PortableWithExe_UsesIt()
        {
            var dir = TempDir();
            try
            {
                var exe = Path.Combine(dir, "launcher.exe");
                File.WriteAllBytes(exe, new byte[1]);
                File.WriteAllBytes(Path.Combine(dir, "aaa.exe"), new byte[1]);
                var program = new PortableProgram { Name = "P", FolderPath = dir, ExePath = exe };

                Assert.Equal(exe, _service.ResolveIconSource(program));
            }
            finally { Delete(dir); }
        }

        [Fact]
        public void ResolveIconSource_PortableWithoutExe_UsesFirstExeInFolder()
        {
            var dir = TempDir();
            try
            {
                File.WriteAllBytes(Path.Combine(dir, "zz.exe"), new byte[1]);
                File.WriteAllBytes(Path.Combine(dir, "aa.exe"), new byte[1]);
                var program = new PortableProgram { Name = "P", FolderPath = dir };

                Assert.Equal(Path.Combine(dir, "aa.exe"), _service.ResolveIconSource(program));
            }
            finally { Delete(dir); }
        }

        [Fact]
        public void ResolveIconSource_PortableExeMissing_FallsBackToFolderExe()
        {
            var dir = TempDir();
            try
            {
                File.WriteAllBytes(Path.Combine(dir, "app.exe"), new byte[1]);
                var program = new PortableProgram { Name = "P", FolderPath = dir, ExePath = Path.Combine(dir, "moved-away.exe") };

                Assert.Equal(Path.Combine(dir, "app.exe"), _service.ResolveIconSource(program));
            }
            finally { Delete(dir); }
        }

        [Fact]
        public void ResolveIconSource_PortableFolderMissing_ReturnsEmpty()
        {
            var program = new PortableProgram { Name = "P", FolderPath = Path.Combine(Path.GetTempPath(), "cn-nowhere-" + Guid.NewGuid().ToString("N")) };

            Assert.Equal("", _service.ResolveIconSource(program));
        }

        [Fact]
        public void ResolveInstallFolder_PortableFolderExists_ReturnsIt()
        {
            var dir = TempDir();
            try
            {
                var program = new PortableProgram { Name = "P", FolderPath = dir };

                Assert.Equal(dir, _service.ResolveInstallFolder(program));
            }
            finally { Delete(dir); }
        }

        [Fact]
        public void ResolveInstallFolder_PortableFolderMissing_ReturnsEmpty()
        {
            var program = new PortableProgram { Name = "P", FolderPath = Path.Combine(Path.GetTempPath(), "cn-nowhere-" + Guid.NewGuid().ToString("N")) };

            Assert.Equal("", _service.ResolveInstallFolder(program));
        }

        // ---------- Место хранения: InstallLocation → папка деинсталлятора → пусто ----------

        [Fact]
        public void ResolveInstallFolder_InstallLocationExists_ReturnsIt()
        {
            var dir = TempDir();
            var other = TempDir();
            try
            {
                File.WriteAllBytes(Path.Combine(other, "unins.exe"), new byte[1]);
                var program = new InstalledProgram
                {
                    Name = "P",
                    InstallLocation = dir + Path.DirectorySeparatorChar, // реестр часто хранит с концевым слэшем
                    UninstallString = "\"" + Path.Combine(other, "unins.exe") + "\" /S"
                };

                Assert.Equal(dir, _service.ResolveInstallFolder(program));
            }
            finally { Delete(dir); Delete(other); }
        }

        [Fact]
        public void ResolveInstallFolder_NoInstallLocation_UsesUninstallerFolder()
        {
            var dir = TempDir();
            try
            {
                var exe = Path.Combine(dir, "My App", "unins000.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(exe));
                File.WriteAllBytes(exe, new byte[1]);
                var program = new InstalledProgram
                {
                    Name = "P",
                    UninstallString = "\"" + exe + "\" /S"
                };

                Assert.Equal(Path.GetDirectoryName(exe), _service.ResolveInstallFolder(program));
            }
            finally { Delete(dir); }
        }

        [Fact]
        public void ResolveInstallFolder_MissingInstallLocation_FallsBackToUninstallerFolder()
        {
            var dir = TempDir();
            try
            {
                var exe = Path.Combine(dir, "unins.exe");
                File.WriteAllBytes(exe, new byte[1]);
                var program = new InstalledProgram
                {
                    Name = "P",
                    InstallLocation = Path.Combine(dir, "moved-away"),
                    UninstallString = "\"" + exe + "\""
                };

                Assert.Equal(dir, _service.ResolveInstallFolder(program));
            }
            finally { Delete(dir); }
        }

        [Theory]
        [InlineData("MsiExec.exe /I{00000000-0000-0000-0000-000000000000}")]
        [InlineData("")]
        public void ResolveInstallFolder_NothingKnown_ReturnsEmpty(string uninstallString)
        {
            var program = new InstalledProgram { Name = "P", UninstallString = uninstallString };

            Assert.Equal("", _service.ResolveInstallFolder(program));
        }
    }
}
