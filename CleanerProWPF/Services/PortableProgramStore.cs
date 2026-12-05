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

        /// <summary>Записи из файла; отсутствующий или повреждённый файл — пустой список (не бросает).</summary>
        public List<PortableProgram> Load()
        {
            return TryRead(out var list) ? list : new List<PortableProgram>();
        }

        /// <summary>
        /// Добавить (или обновить запись той же папки). false — файл повреждён
        /// (тогда он не перезаписывается, чтобы не потерять записи) или записать его не удалось.
        /// </summary>
        public bool Add(PortableProgram program)
        {
            if (program == null || string.IsNullOrWhiteSpace(program.FolderPath))
                return false;
            if (!TryRead(out var all))
                return false;

            all.RemoveAll(p => FolderPath.Same(p.FolderPath, program.FolderPath));
            all.Add(program);
            return Save(all);
        }

        /// <summary>
        /// Убрать запись о папке. false — записи не было, файл повреждён
        /// (и не перезаписывается) или записать его не удалось.
        /// </summary>
        public bool Forget(string folderPath)
        {
            if (!TryRead(out var all))
                return false;
            if (all.RemoveAll(p => FolderPath.Same(p.FolderPath, folderPath)) == 0)
                return false;
            return Save(all);
        }

        /// <summary>
        /// Чтение файла. false — файл существует, но не читается или повреждён: список
        /// в этом случае неизвестен, и писать поверх него нельзя — потерялись бы все записи.
        /// </summary>
        private bool TryRead(out List<PortableProgram> list)
        {
            list = new List<PortableProgram>();
            try
            {
                if (!File.Exists(_filePath))
                    return true;
                list = JsonSerializer.Deserialize<List<PortableProgram>>(File.ReadAllText(_filePath)) ?? list;
                return true;
            }
            catch
            {
                list = new List<PortableProgram>();
                return false;
            }
        }

        private bool Save(List<PortableProgram> all)
        {
            return AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(all, JsonOptions));
        }
    }
}
