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
        public void ResolveIconSource_NothingKnown_ReturnsEmpty()
        {
            var program = new InstalledProgram { Name = "P" };

            Assert.Equal("", _service.ResolveIconSource(program));
        }
    }
}
