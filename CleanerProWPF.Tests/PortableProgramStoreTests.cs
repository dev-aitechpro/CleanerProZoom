using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Зарегистрированные переносимые программы (v1.6 тикет 05): хранилище записей
    /// переживает перезапуск; файл — во временной папке.
    /// </summary>
    public class PortableProgramStoreTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "cn-portable-" + Guid.NewGuid().ToString("N"));

        public PortableProgramStoreTests()
        {
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        private string StorePath => Path.Combine(_dir, "portable-programs.json");

        [Fact]
        public void Add_ThenNewInstanceOverSameFile_KeepsEntry()
        {
            var store = new PortableProgramStore(StorePath);
            store.Add(new PortableProgram { Name = "Игра", FolderPath = @"D:\Games\Игра", ExePath = @"D:\Games\Игра\game.exe" });

            var reloaded = new PortableProgramStore(StorePath).Load();

            var entry = Assert.Single(reloaded);
            Assert.Equal("Игра", entry.Name);
            Assert.Equal(@"D:\Games\Игра", entry.FolderPath);
            Assert.Equal(@"D:\Games\Игра\game.exe", entry.ExePath);
        }

        [Fact]
        public void Load_NoFile_ReturnsEmpty()
        {
            Assert.Empty(new PortableProgramStore(StorePath).Load());
        }

        [Fact]
        public void Forget_RemovesOnlyThatEntry()
        {
            var store = new PortableProgramStore(StorePath);
            store.Add(new PortableProgram { Name = "A", FolderPath = @"D:\A" });
            store.Add(new PortableProgram { Name = "B", FolderPath = @"D:\B" });

            var removed = store.Forget(@"d:\b"); // регистр не важен

            Assert.True(removed);
            var left = new PortableProgramStore(StorePath).Load();
            Assert.Equal("A", Assert.Single(left).Name);
        }

        [Fact]
        public void Forget_UnknownFolder_ReturnsFalse()
        {
            var store = new PortableProgramStore(StorePath);

            Assert.False(store.Forget(@"D:\nowhere"));
        }

        [Fact]
        public void Add_SameFolderTwice_KeepsOneEntry()
        {
            var store = new PortableProgramStore(StorePath);
            store.Add(new PortableProgram { Name = "A", FolderPath = @"D:\A" });

            store.Add(new PortableProgram { Name = "A again", FolderPath = @"D:\A" });

            Assert.Single(new PortableProgramStore(StorePath).Load());
        }

        [Fact]
        public void Load_CorruptedFile_ReturnsEmptyAndDoesNotThrow()
        {
            File.WriteAllText(StorePath, "{ this is not json");

            Assert.Empty(new PortableProgramStore(StorePath).Load());
        }

        [Fact]
        public void Add_KeepsExistingEntriesInAnyOrder()
        {
            var store = new PortableProgramStore(StorePath);
            store.Add(new PortableProgram { Name = "Первая", FolderPath = @"D:\Первая" });
            store.Add(new PortableProgram { Name = "Вторая", FolderPath = @"D:\Вторая" });

            var names = new PortableProgramStore(StorePath).Load().Select(p => p.Name).ToList();

            Assert.Contains("Первая", names);
            Assert.Contains("Вторая", names);
        }
    }
}
