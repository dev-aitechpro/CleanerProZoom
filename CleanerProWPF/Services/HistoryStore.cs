using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CleanerProWPF.Services
{
    /// <summary>
    /// Одна запись истории очисток (v1.3 тикет 02): сеанс с фактическим итогом.
    /// </summary>
    public class CleanupHistoryEntry
    {
        public DateTime TimeUtc { get; set; }
        /// <summary>Тип записи: null (или «clean») — сеанс очистки; «uninstall» — деинсталляция программы.</summary>
        public string Type { get; set; }
        /// <summary>Имя деинсталлированной программы (для типа «uninstall»); null — очистка.</summary>
        public string ProgramName { get; set; }
        /// <summary>Сколько задач было выбрано.</summary>
        public int Tasks { get; set; }
        /// <summary>Сколько задач завершилось (включая честные отказы).</summary>
        public int Processed { get; set; }
        public bool Cancelled { get; set; }
        /// <summary>Освобождено байт; null — если ни у одной задачи размер до очистки не был известен.</summary>
        public long? FreedBytes { get; set; }
    }

    /// <summary>
    /// JSONL-журнал сеансов очистки в профиле пользователя. Чтение толерантно:
    /// битые строки пропускаются. Сбой журнала не роняет приложение.
    /// </summary>
    public class HistoryStore
    {
        private readonly string _filePath;

        public HistoryStore()
            : this(DefaultFilePath())
        {
        }

        public HistoryStore(string filePath)
        {
            _filePath = filePath;
        }

        public static string DefaultFilePath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Cleaner Neurocode",
                "history.jsonl");
        }

        /// <summary>
        /// Сумма «было − осталось» по задачам с известным размером до очистки.
        /// null — если ни одна задача не имела известного «было».
        /// </summary>
        public static long? ComputeFreedBytes(IEnumerable<KeyValuePair<long?, long>> sizes)
        {
            long total = 0;
            bool anyKnown = false;
            foreach (var pair in sizes)
            {
                if (pair.Key == null)
                    continue;
                total += pair.Key.Value - pair.Value;
                anyKnown = true;
            }
            return anyKnown ? total : (long?)null;
        }

        public void Append(CleanupHistoryEntry entry)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath));
                File.AppendAllText(_filePath, JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
            catch
            {
                // История не критична: залоченный/недоступный файл не должен ронять очистку.
                System.Diagnostics.Debug.WriteLine("Не удалось записать историю очисток");
            }
        }

        /// <summary>Последние <paramref name="count"/> сеансов в хронологическом порядке.</summary>
        public List<CleanupHistoryEntry> ReadLast(int count)
        {
            var result = new List<CleanupHistoryEntry>();
            try
            {
                if (!File.Exists(_filePath))
                    return result;

                foreach (var line in File.ReadLines(_filePath))
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    try
                    {
                        var entry = JsonSerializer.Deserialize<CleanupHistoryEntry>(line);
                        if (entry != null)
                            result.Add(entry);
                    }
                    catch
                    {
                        // Битая строка (например, обрыв записи) — пропускаем
                    }
                }
            }
            catch
            {
                // Недоступный файл — пустая история
            }

            return result.Skip(Math.Max(0, result.Count - count)).ToList();
        }
    }
}
