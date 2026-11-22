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
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath));
                File.WriteAllText(_filePath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                // Настройки не критичны для работы: залоченный/недоступный файл не должен ронять приложение.
                System.Diagnostics.Debug.WriteLine("Не удалось сохранить настройки");
            }
        }
    }
}
