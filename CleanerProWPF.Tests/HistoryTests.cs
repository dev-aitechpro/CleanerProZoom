using System;
using System.Collections.Generic;
using System.IO;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// История очисток (v1.3 тикет 02): JSONL-журнал сеансов, толерантное чтение,
    /// честное вычисление освобождённых байт («было − осталось» по известным задачам).
    /// </summary>
    public class HistoryTests : IDisposable
    {
        private readonly string _path;

        public HistoryTests()
        {
            _path = Path.Combine(Path.GetTempPath(), "cn-history-" + Guid.NewGuid().ToString("N"), "history.jsonl");
        }

        public void Dispose()
        {
            try { Directory.Delete(Path.GetDirectoryName(_path), true); } catch { }
        }

        private CleanupHistoryEntry Entry(long? freed, bool cancelled = false)
        {
            return new CleanupHistoryEntry
            {
                TimeUtc = DateTime.UtcNow,
                Tasks = 3,
                Processed = 2,
                Cancelled = cancelled,
                FreedBytes = freed
            };
        }

        [Fact]
        public void Append_ReadRoundtrip_PreservesFields()
        {
            var store = new HistoryStore(_path);
            store.Append(Entry(1234));
            store.Append(Entry(null, cancelled: true));

            var entries = new HistoryStore(_path).ReadLast(20);

            Assert.Equal(2, entries.Count);
            Assert.Equal(1234, entries[0].FreedBytes);
            Assert.Equal(3, entries[0].Tasks);
            Assert.Equal(2, entries[0].Processed);
            Assert.True(entries[1].Cancelled);
            Assert.Null(entries[1].FreedBytes);
        }

        [Fact]
        public void ReadLast_ReturnsOnlyLastCount_InChronologicalOrder()
        {
            var store = new HistoryStore(_path);
            for (int i = 0; i < 25; i++)
                store.Append(Entry(i));

            var entries = new HistoryStore(_path).ReadLast(20);

            Assert.Equal(20, entries.Count);
            Assert.Equal(5, entries[0].FreedBytes);  // первые 5 выпали
            Assert.Equal(24, entries[19].FreedBytes); // порядок хронологический
        }

        [Fact]
        public void ReadLast_CorruptedLinesSkipped()
        {
            var store = new HistoryStore(_path);
            store.Append(Entry(10));
            File.AppendAllText(_path, "{ это не json !!!\n");
            store.Append(Entry(20));

            var entries = new HistoryStore(_path).ReadLast(20);

            Assert.Equal(2, entries.Count);
            Assert.Equal(10, entries[0].FreedBytes);
            Assert.Equal(20, entries[1].FreedBytes);
        }

        [Fact]
        public void ReadLast_MissingFile_Empty()
        {
            Assert.Empty(new HistoryStore(_path).ReadLast(20));
        }

        [Fact]
        public void Append_UninstallType_PreservesFields()
        {
            var store = new HistoryStore(_path);
            store.Append(new CleanupHistoryEntry
            {
                TimeUtc = DateTime.UtcNow,
                Type = "uninstall",
                ProgramName = "Firefox",
                Tasks = 1,
                Processed = 1,
                Cancelled = false,
                FreedBytes = null
            });

            var entries = new HistoryStore(_path).ReadLast(20);

            Assert.Single(entries);
            Assert.Equal("uninstall", entries[0].Type);
            Assert.Equal("Firefox", entries[0].ProgramName);
        }

        [Fact]
        public void Append_CreatesDirectories()
        {
            var store = new HistoryStore(_path);
            store.Append(Entry(1));

            Assert.True(File.Exists(_path));
        }

        [Fact]
        public void ComputeFreedBytes_SumsOnlyKnownBefore()
        {
            var sizes = new List<KeyValuePair<long?, long>>
            {
                new KeyValuePair<long?, long>(100, 40),   // было 100, осталось 40 → 60
                new KeyValuePair<long?, long>(null, 0),   // до очистки не анализировалась
                new KeyValuePair<long?, long>(50, 50)     // ничего не освобождено → 0
            };

            var freed = HistoryStore.ComputeFreedBytes(sizes);

            Assert.Equal(60, freed);
        }

        [Fact]
        public void ComputeFreedBytes_NoKnownBefore_ReturnsNull()
        {
            var sizes = new List<KeyValuePair<long?, long>>
            {
                new KeyValuePair<long?, long>(null, 0),
                new KeyValuePair<long?, long>(null, 123)
            };

            Assert.Null(HistoryStore.ComputeFreedBytes(sizes));
            Assert.Null(HistoryStore.ComputeFreedBytes(new List<KeyValuePair<long?, long>>()));
        }
    }
}
