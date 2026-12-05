using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CleanerProWPF.Services
{
    /// <summary>
    /// Зарегистрированная переносимая программа (GLOSSARY): программа без записи в реестре,
    /// которую пользователь сам добавил, указав папку. В реестр Windows ничего не пишется.
    /// </summary>
    public class PortableProgram
    {
        public string Name { get; set; } = "";
        /// <summary>Папка программы — удаляется целиком.</summary>
        public string FolderPath { get; set; } = "";
        /// <summary>Исполняемый файл, если пользователь выбрал его; может быть пуст.</summary>
        public string ExePath { get; set; } = "";
    }

    /// <summary>
    /// Хранилище Зарегистрированных переносимых программ: файл в профиле программы,
    /// атомарная запись. Единственный новый шов v1.6: перечислить / добавить / забыть.
    /// Повторное добавление той же папки обновляет запись (например, переименовывает).
    /// </summary>
    public class PortableProgramStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { WriteIndented = true };

        private readonly string _filePath;

        public PortableProgramStore()
            : this(DefaultFilePath())
        {
        }

        public PortableProgramStore(string filePath)
        {
            _filePath = filePath;
        }

        public static string DefaultFilePath()
        {
            return Path.Combine(
                Path.GetDirectoryName(SettingsStore.DefaultFilePath()),
                "portable-programs.json");
        }

        /// <summary>Записи из файла; отсутствующий или повреждённый файл — пустой список.</summary>
        public List<PortableProgram> Load()
        {
            try
            {
                if (!File.Exists(_filePath))
                    return new List<PortableProgram>();
                var list = JsonSerializer.Deserialize<List<PortableProgram>>(File.ReadAllText(_filePath));
                return list ?? new List<PortableProgram>();
            }
            catch
            {
                return new List<PortableProgram>();
            }
        }

        /// <summary>Добавить (или обновить запись той же папки). false — файл записать не удалось.</summary>
        public bool Add(PortableProgram program)
        {
            if (program == null || string.IsNullOrWhiteSpace(program.FolderPath))
                return false;

            var all = Load();
            all.RemoveAll(p => SameFolder(p.FolderPath, program.FolderPath));
            all.Add(program);
            return Save(all);
        }

        /// <summary>Убрать запись о папке. false — записи не было или файл записать не удалось.</summary>
        public bool Forget(string folderPath)
        {
            var all = Load();
            if (all.RemoveAll(p => SameFolder(p.FolderPath, folderPath)) == 0)
                return false;
            return Save(all);
        }

        private bool Save(List<PortableProgram> all)
        {
            return AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(all, JsonOptions));
        }

        private static bool SameFolder(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
                return false;
            return string.Equals(
                a.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                b.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
    }
}
