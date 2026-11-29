using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace CleanerProWPF.Services
{
    public class CustomPathSetting
    {
        public string Path { get; set; } = "";
        public bool Permanent { get; set; }
    }

    public class CleanerSettings
    {
        public List<CustomPathSetting> CustomPaths { get; set; } = new List<CustomPathSetting>();
        public DateTime? LastCleanUtc { get; set; }
        /// <summary>Тема интерфейса: dark (по умолчанию) или light (v1.4 тикет 04).</summary>
        public string Theme { get; set; } = "dark";
    }

    /// <summary>
    /// Хранение настроек (Свои пути, дата последней очистки) в JSON-файле профиля пользователя.
    /// Повреждённый или отсутствующий файл возвращает настройки по умолчанию.
    /// </summary>
    public class SettingsStore
    {
        private readonly string _filePath;

        public SettingsStore()
            : this(DefaultFilePath())
        {
        }

        public SettingsStore(string filePath)
        {
            _filePath = filePath;
        }

        public static string DefaultFilePath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Cleaner Neurocode",
                "settings.json");
        }

        public CleanerSettings Load()
        {
            try
            {
                if (!File.Exists(_filePath))
                    return new CleanerSettings();

                var settings = JsonSerializer.Deserialize<CleanerSettings>(File.ReadAllText(_filePath));
                return settings ?? new CleanerSettings();
            }
            catch
            {
                return new CleanerSettings();
            }
        }

        public void Save(CleanerSettings settings)
        {
            var tempPath = _filePath + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath));

                // Атомарная запись (v1.2 тикет 02): temp-файл рядом + Replace/Move —
                // сбой в момент записи не оставляет битый JSON: либо старый валидный,
                // либо новый валидный.
                var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(tempPath, json);
                if (File.Exists(_filePath))
                    File.Replace(tempPath, _filePath, null);
                else
                    File.Move(tempPath, _filePath);
            }
            catch
            {
                // Настройки не критичны для работы: залоченный/недоступный файл не должен ронять приложение.
                try { File.Delete(tempPath); } catch { }
                System.Diagnostics.Debug.WriteLine("Не удалось сохранить настройки");
            }
        }
    }
}
