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
        // манифесты удаления «насовсем» — во временную папку, а не в реальный профиль
        private readonly string _manifestDir = Path.Combine(Path.GetTempPath(), "cn-manifest-" + Guid.NewGuid().ToString("N"));

        public CustomPathsTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "cn-custom-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _service.DeletionDirectory = _manifestDir;
        }

        public void Dispose()
        {
            try { Directory.Delete(_manifestDir, true); } catch { }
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

        // ---------- Атомарная запись (v1.2 тикет 02) ----------

        [Fact]
        public void SettingsStore_RepeatedSaves_EachLoadValid_NoTempLeftovers()
        {
            var store = new SettingsStore(SettingsPath());
            for (int i = 0; i < 5; i++)
            {
                var settings = new CleanerSettings();
                settings.CustomPaths.Add(new CustomPathSetting { Path = "D:\\p" + i, Permanent = i % 2 == 0 });
                store.Save(settings);

                var loaded = new SettingsStore(SettingsPath()).Load();
                Assert.Single(loaded.CustomPaths);
                Assert.Equal("D:\\p" + i, loaded.CustomPaths[0].Path);
            }

            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(SettingsPath()), "*.tmp"));
        }

        [Fact]
        public void SettingsStore_LockedTarget_SaveFailsSilently_OldFileIntact()
        {
            var path = SettingsPath();
            var store = new SettingsStore(path);
            var original = new CleanerSettings();
            original.CustomPaths.Add(new CustomPathSetting { Path = "D:\\keep", Permanent = true });
            store.Save(original);

            // Чужой процесс держит файл для чтения и запрещает запись (FileShare.Read)
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                store.Save(new CleanerSettings()); // не должен бросить

                var loaded = new SettingsStore(path).Load();
                Assert.Single(loaded.CustomPaths); // старый файл не повреждён
                Assert.Equal("D:\\keep", loaded.CustomPaths[0].Path);
            }

            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path), "*.tmp"));
        }

        [Fact]
        public void SettingsStore_Theme_RoundTrip()
        {
            var store = new SettingsStore(SettingsPath());
            var settings = new CleanerSettings { Theme = "light" };
            store.Save(settings);

            var loaded = new SettingsStore(SettingsPath()).Load();

            Assert.Equal("light", loaded.Theme);
        }

        [Fact]
        public void SettingsStore_TargetDeleted_SaveRecreatesFile()
        {
            var store = new SettingsStore(SettingsPath());
            var original = new CleanerSettings();
            original.CustomPaths.Add(new CustomPathSetting { Path = "D:\\x", Permanent = true });
            store.Save(original);
            File.Delete(SettingsPath());

            store.Save(new CleanerSettings());

            var loaded = new SettingsStore(SettingsPath()).Load();
            Assert.Empty(loaded.CustomPaths);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(SettingsPath()), "*.tmp"));
        }
    }
}
