using System;
using System.IO;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    public class CustomPathsTests : IDisposable
    {
        private readonly CleaningService _service = new CleaningService();
        private readonly string _dir;

        public CustomPathsTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "cn-custom-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        // ---------- ClassifyDanger ----------

        [Fact]
        public void ClassifyDanger_UserPaths_Safe()
        {
            Assert.False(_service.ClassifyDanger(_dir));
            Assert.False(_service.ClassifyDanger(Path.Combine(_dir, "sub", "deeper")));
        }

        [Fact]
        public void ClassifyDanger_DriveRoot_Dangerous()
        {
            Assert.True(_service.ClassifyDanger("C:\\"));
            Assert.True(_service.ClassifyDanger("D:\\"), "корень любого диска опасен, даже несуществующий");
        }

        [Fact]
        public void ClassifyDanger_SystemFolders_Dangerous()
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Assert.True(_service.ClassifyDanger(windows));
            Assert.True(_service.ClassifyDanger(Path.Combine(windows, "Temp")));

            Assert.True(_service.ClassifyDanger(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        }

        [Fact]
        public void ClassifyDanger_UserProfileFolders_Dangerous()
        {
            Assert.True(_service.ClassifyDanger(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            Assert.True(_service.ClassifyDanger(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
            Assert.True(_service.ClassifyDanger(Environment.GetFolderPath(Environment.SpecialFolder.Desktop)));
        }

        [Fact]
        public void ClassifyDanger_Empty_Dangerous()
        {
            Assert.True(_service.ClassifyDanger(""));
            Assert.True(_service.ClassifyDanger(null));
        }

        // ---------- Clean: корзина ----------

        [Fact]
        public void Clean_RecycleMode_RemovesContentKeepsRoot()
        {
            File.WriteAllBytes(Path.Combine(_dir, "a.bin"), new byte[100]);
            var sub = Path.Combine(_dir, "sub");
            Directory.CreateDirectory(sub);
            File.WriteAllBytes(Path.Combine(sub, "b.bin"), new byte[200]);

            var result = _service.Clean(1, _dir, permanent: false);

            Assert.True(result.Cleaned);
            Assert.Equal(0, result.FailedFiles);
            Assert.Equal(0, result.RemainingBytes);
            Assert.True(Directory.Exists(_dir), "корневая папка сохраняется");
            Assert.Empty(Directory.GetFileSystemEntries(_dir));
        }

        [Fact]
        public void Clean_PermanentMode_Default_Parity()
        {
            File.WriteAllBytes(Path.Combine(_dir, "a.bin"), new byte[100]);

            var result = _service.Clean(1, _dir);

            Assert.True(result.Cleaned);
            Assert.False(File.Exists(Path.Combine(_dir, "a.bin")));
        }

        // ---------- SettingsStore ----------

        private string SettingsPath() => Path.Combine(_dir, "settings", "settings.json");

        [Fact]
        public void SettingsStore_MissingFile_Defaults()
        {
            var store = new SettingsStore(SettingsPath());

            var settings = store.Load();

            Assert.NotNull(settings);
            Assert.Empty(settings.CustomPaths);
            Assert.Null(settings.LastCleanUtc);
        }

        [Fact]
        public void SettingsStore_RoundTrip()
        {
            var store = new SettingsStore(SettingsPath());
            var original = new CleanerSettings
            {
                LastCleanUtc = new DateTime(2026, 11, 22, 10, 0, 0, DateTimeKind.Utc),
                CustomPaths =
                {
                    new CustomPathSetting { Path = "D:\\cache", Permanent = true },
                    new CustomPathSetting { Path = "D:\\downloads", Permanent = false }
                }
            };
            store.Save(original);

            var loaded = new SettingsStore(SettingsPath()).Load();

            Assert.Equal(2, loaded.CustomPaths.Count);
            Assert.Equal("D:\\cache", loaded.CustomPaths[0].Path);
            Assert.True(loaded.CustomPaths[0].Permanent);
            Assert.False(loaded.CustomPaths[1].Permanent);
            Assert.Equal(original.LastCleanUtc, loaded.LastCleanUtc);
        }

        [Fact]
        public void SettingsStore_CorruptedFile_DefaultsWithoutThrow()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath()));
            File.WriteAllText(SettingsPath(), "{ это не json !!!");

            var settings = new SettingsStore(SettingsPath()).Load();

            Assert.NotNull(settings);
            Assert.Empty(settings.CustomPaths);
        }

        [Fact]
        public void SettingsStore_SaveCreatesDirectories()
        {
            var store = new SettingsStore(Path.Combine(_dir, "deep", "nested", "settings.json"));

            store.Save(new CleanerSettings());

            Assert.True(File.Exists(Path.Combine(_dir, "deep", "nested", "settings.json")));
        }
    }
}
