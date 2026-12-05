using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CleanerProWPF.Services;
using Microsoft.Win32;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Допуск папки для Зарегистрированной переносимой программы (v1.6 тикет 05):
    /// опасный выбор запрещается с объяснением причины.
    /// </summary>
    public class PortableFolderAdmissionTests : IDisposable
    {
        private readonly UninstallService _service = new UninstallService(Array.Empty<string>());
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "cn-admit-" + Guid.NewGuid().ToString("N"));

        public PortableFolderAdmissionTests()
        {
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        private string Sub(params string[] parts)
        {
            var path = Path.Combine(new[] { _dir }.Concat(parts).ToArray());
            Directory.CreateDirectory(path);
            return path;
        }

        [Fact]
        public void CheckPortableFolder_DriveRoot_RefusedWithReason()
        {
            var root = Path.GetPathRoot(_dir);

            var admission = _service.CheckPortableFolder(root);

            Assert.False(admission.Allowed);
            Assert.False(string.IsNullOrWhiteSpace(admission.Reason));
        }

        [Fact]
        public void CheckPortableFolder_UserProfileRoot_Refused()
        {
            var admission = _service.CheckPortableFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

            Assert.False(admission.Allowed);
            Assert.False(string.IsNullOrWhiteSpace(admission.Reason));
        }

        [Theory]
        [InlineData(Environment.SpecialFolder.DesktopDirectory)]
        [InlineData(Environment.SpecialFolder.MyDocuments)]
        [InlineData(Environment.SpecialFolder.MyMusic)]
        [InlineData(Environment.SpecialFolder.MyPictures)]
        [InlineData(Environment.SpecialFolder.MyVideos)]
        public void CheckPortableFolder_StandardProfileSubfolder_Refused(Environment.SpecialFolder special)
        {
            var admission = _service.CheckPortableFolder(Environment.GetFolderPath(special));

            Assert.False(admission.Allowed);
            Assert.False(string.IsNullOrWhiteSpace(admission.Reason));
        }

        [Theory]
        [InlineData(Environment.SpecialFolder.Windows)]
        [InlineData(Environment.SpecialFolder.ProgramFiles)]
        [InlineData(Environment.SpecialFolder.CommonApplicationData)]
        [InlineData(Environment.SpecialFolder.ApplicationData)]
        [InlineData(Environment.SpecialFolder.LocalApplicationData)]
        public void CheckPortableFolder_SystemFolder_Refused(Environment.SpecialFolder special)
        {
            var admission = _service.CheckPortableFolder(Environment.GetFolderPath(special));

            Assert.False(admission.Allowed);
            Assert.False(string.IsNullOrWhiteSpace(admission.Reason));
        }

        [Fact]
        public void CheckPortableFolder_AncestorOfSystemFolders_Refused()
        {
            // Родитель профиля (например, C:\Users) содержит системные папки
            var ancestor = Directory.GetParent(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))?.FullName;
            if (ancestor == null || ancestor == Path.GetPathRoot(ancestor))
                return; // профиль лежит прямо в корне диска — отдельный запрет уже проверен

            var admission = _service.CheckPortableFolder(ancestor);

            Assert.False(admission.Allowed);
        }

        [Fact]
        public void CheckPortableFolder_DownloadsFolderFromShellSettings_Refused()
        {
            // «Загрузки» локализована и может быть перенесена: берём настоящий путь из системы
            using var shellFolders = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            var value = shellFolders?.GetValue("Downloads", null) as string;
            if (string.IsNullOrEmpty(value))
                return; // в профиле нет такой записи — проверять нечего

            var admission = _service.CheckPortableFolder(Environment.ExpandEnvironmentVariables(value));

            Assert.False(admission.Allowed);
        }

        [Fact]
        public void CheckPortableFolder_OrdinaryNestedFolder_Allowed()
        {
            var folder = Sub("My Portable Game");

            var admission = _service.CheckPortableFolder(folder);

            Assert.True(admission.Allowed, admission.Reason);
        }

        [Fact]
        public void CheckPortableFolder_ContainsAnotherKnownProgram_RefusedAndNamesIt()
        {
            var parent = Sub("Games");
            var known = Path.Combine(parent, "Other Game");
            Directory.CreateDirectory(known);

            var admission = _service.CheckPortableFolder(parent, new[] { known });

            Assert.False(admission.Allowed);
            Assert.Contains("Other Game", admission.Reason);
        }

        [Fact]
        public void CheckPortableFolder_SameFolderAsKnownProgram_Refused()
        {
            var folder = Sub("Already Known");
            var admission = _service.CheckPortableFolder(folder, new[] { folder });

            Assert.False(admission.Allowed);
        }

        [Fact]
        public void CheckPortableFolder_SiblingOfKnownProgram_Allowed()
        {
            var known = Sub("Known");
            var sibling = Sub("Sibling");

            var admission = _service.CheckPortableFolder(sibling, new[] { known });

            Assert.True(admission.Allowed, admission.Reason);
        }

        [Fact]
        public void CheckPortableFolder_NestedInsideKnownProgram_Allowed()
        {
            // подпапка известной программы — не содержит её целиком, удаляется только сама
            var known = Sub("Known App");
            var inner = Sub("Known App", "tools", "portable");

            var admission = _service.CheckPortableFolder(inner, new[] { known });

            Assert.True(admission.Allowed, admission.Reason);
        }

        [Fact]
        public void CheckPortableFolder_MissingFolder_Refused()
        {
            var admission = _service.CheckPortableFolder(Path.Combine(_dir, "does-not-exist"));

            Assert.False(admission.Allowed);
            Assert.False(string.IsNullOrWhiteSpace(admission.Reason));
        }

        [Fact]
        public void CheckPortableFolder_ExePath_AdmissionAboutItsFolder()
        {
            var folder = Sub("Exe App");
            var exe = Path.Combine(folder, "app.exe");
            File.WriteAllBytes(exe, new byte[1]);

            var admission = _service.CheckPortableFolder(exe, new[] { folder });

            Assert.False(admission.Allowed); // папка этого exe — уже известная программа
        }
    }
}
