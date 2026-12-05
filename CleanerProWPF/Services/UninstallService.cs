using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CleanerProWPF.Services
{
    /// <summary>
    /// Установленная программа — запись в реестре Windows (GLOSSARY).
    /// </summary>
    public class InstalledProgram
    {
        public string Name { get; init; } = "";
        public string Publisher { get; init; } = "";
        public string UninstallString { get; init; } = "";
        public string InstallLocation { get; init; } = "";
        /// <summary>Размер из EstimatedSize (КБ из реестра → байты); 0 — если не указан.</summary>
        public long EstimatedSizeBytes { get; init; }
        public bool HasUninstaller { get; init; }
        /// <summary>Полный путь ключа записи — по нему проверяется исчезновение после деинсталляции.</summary>
        public string RegistryKeyPath { get; init; } = "";
        /// <summary>DisplayIcon из реестра («файл,индекс») — первый уровень для значка; может быть пуст.</summary>
        public string DisplayIcon { get; init; } = "";
    }

    /// <summary>
    /// Единственный шов цикла деинсталляции (v1.5): инвентарь, детект завершения,
    /// скан остатков, удаление остатков-файлов и ключей реестра.
    /// Красная линия (ADR-0004): остатки предлагаются только после подтверждённой деинсталляции;
    /// строгий сопоставление имён (ADR-0005).
    /// </summary>
    public class UninstallService
    {
        private static readonly string[] UninstallHives =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        };

        /// <summary>
        /// Корни скана Остатков. По умолчанию — системные папки данных; тесты передают
        /// временные, чтобы не зависеть от реального профиля пользователя.
        /// </summary>
        public IReadOnlyList<string> ScanRoots { get; }

        /// <summary>Каталог манифеста удалений для «насовсем»; null — стандартный в профиле. Переопределяется в тестах.</summary>
        internal string DeletionDirectory { get; set; }

        /// <param name="scanRoots">Корни скана остатков; null — системные (см. <see cref="DefaultScanRoots"/>).</param>
        public UninstallService(IEnumerable<string> scanRoots = null)
        {
            ScanRoots = (scanRoots ?? DefaultScanRoots())
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(Path.GetFullPath)
                .ToList();
        }

        /// <summary>
        /// Системные корни скана Остатков: папки данных пользователя и системы,
        /// Документы (сейвы игр) и Temp.
        /// </summary>
        public static IReadOnlyList<string> DefaultScanRoots()
        {
            var temp = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                temp
            };
        }

        /// <summary>
        /// Инвентарь установленных программ из реестра (HKLM 64/32 + HKCU).
        /// Записи без DisplayName пропускаются; без UninstallString — помечаются.
        /// </summary>
        public List<InstalledProgram> ListInstalledPrograms()
        {
            var result = new List<InstalledProgram>();
            AddHive(result, Registry.LocalMachine, UninstallHives[0]);
            AddHive(result, Registry.LocalMachine, UninstallHives[1]);
            AddHive(result, Registry.CurrentUser, UninstallHives[0]);
            return result;
        }

        private static void AddHive(List<InstalledProgram> result, RegistryKey hive, string subKeyPath)
        {
            RegistryKey root = null;
            try
            {
                root = hive.OpenSubKey(subKeyPath);
                if (root == null)
                    return;
                foreach (var keyName in root.GetSubKeyNames())
                {
                    RegistryKey key = null;
                    try
                    {
                        key = root.OpenSubKey(keyName);
                        var name = key?.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(name))
                            continue; // записи без имени — не программы

                        var uninstallString = key.GetValue("UninstallString") as string ?? "";
                        var sizeKb = key.GetValue("EstimatedSize") as int? ?? 0;
                        result.Add(new InstalledProgram
                        {
                            Name = name.Trim(),
                            Publisher = (key.GetValue("Publisher") as string ?? "").Trim(),
                            UninstallString = uninstallString.Trim(),
                            InstallLocation = (key.GetValue("InstallLocation") as string ?? "").Trim(),
                            DisplayIcon = (key.GetValue("DisplayIcon") as string ?? "").Trim(),
                            EstimatedSizeBytes = (long)sizeKb * 1024,
                            HasUninstaller = !string.IsNullOrWhiteSpace(uninstallString),
                            RegistryKeyPath = hive.Name + "\\" + subKeyPath + "\\" + keyName,
                        });
                    }
                    catch
                    {
                        // нечитаемая запись пропускается — инвентарь best-effort
                    }
                    finally
                    {
                        key?.Dispose();
                    }
                }
            }
            catch
            {
                // недоступный куст (нет прав на чтение ветки) — пропускаем
            }
            finally
            {
                root?.Dispose();
            }
        }

        /// <summary>
        /// Завершилась ли деинсталляция: запись программы исчезла из реестра (ADR-0004).
        /// </summary>
        public bool IsProgramGone(InstalledProgram program)
        {
            if (string.IsNullOrEmpty(program?.RegistryKeyPath))
                return false;
            return !RegistryKeyExists(program.RegistryKeyPath);
        }

        /// <summary>
        /// Запуск штатного деинсталлятора «как есть» (вендорский UI), интерактивно (ADR-0004).
        /// Возвращает процесс; null — запуск не состоялся.
        /// </summary>
        public Process LaunchUninstaller(string uninstallString)
        {
            var (exe, args) = SplitUninstallCommand(uninstallString);
            if (exe == null)
                return null;
            try
            {
                return Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = true
                });
            }
            catch
            {
                return null;
            }
        }

        // ---------- Остатки (v1.5 тикет 03; уровни уверенности — v1.6 тикет 04, ADR-0006) ----------

        /// <summary>
        /// Уверенность остатка: «Точно» — имя совпадает с именем программы целиком (выбран
        /// по умолчанию); «Похоже» — частичное совпадение (только ручной выбор пользователя).
        /// </summary>
        public enum LeftoverConfidence
        {
            Exact,
            Similar
        }

        /// <summary>Одна файловая запись остатков (папка), её размер и Уверенность остатка.</summary>
        public class LeftoverFile
        {
            public string Path { get; init; }
            public long SizeBytes { get; init; }
            public LeftoverConfidence Confidence { get; init; } = LeftoverConfidence.Exact;
        }

        /// <summary>Одна запись реестра-остатка.</summary>
        public class LeftoverRegistryKey
        {
            public string Path { get; init; }
        }

        /// <summary>Результат скана остатков по одной программе.</summary>
        public class LeftoverReport
        {
            public List<LeftoverFile> Files { get; init; } = new List<LeftoverFile>();
            public List<LeftoverRegistryKey> RegistryKeys { get; init; } = new List<LeftoverRegistryKey>();
            /// <summary>Проверенные места (папки и ключи реестра) — основа честного «не найдено».</summary>
            public List<string> SearchedLocations { get; init; } = new List<string>();
        }

        /// <summary>
        /// Скан остатков (ADR-0006): уровень «Точно» — точное нормализованное совпадение
        /// имени с DisplayName; уровень «Похоже» — базовое имя (без версии и разрядности)
        /// и вложенная папка издателя. Имена других установленных программ исключаются
        /// на обоих уровнях. В отчёте — перечень проверенных мест.
        /// </summary>
        /// <param name="program">Программа, остатки которой ищутся.</param>
        /// <param name="protectedNames">
        /// Имена Зарегистрированных переносимых программ: папка с таким именем им принадлежит,
        /// даже если совпадает с именем удаляемой программы.
        /// </param>
        public LeftoverReport FindLeftovers(InstalledProgram program, IEnumerable<string> protectedNames = null)
        {
            var report = new LeftoverReport();
            if (program == null || string.IsNullOrWhiteSpace(program.Name))
                return report;

            var normalized = NormalizeName(program.Name);
            // Базовое имя — DisplayName без версии и разрядности; уровень «Похоже»
            var normalizedBase = NormalizeName(BaseName(program.Name));
            // Исключение «чужих» имён: НО программа может быть зарегистрирована дважды
            // (HKLM+Wow6432Node, HKLM+HKCU) — её собственное имя не должно попадать
            // в исключения, иначе остатки самой программы душатся ложным «чисто»
            var otherProgramNames = ListInstalledPrograms()
                .Where(p => !string.Equals(p.RegistryKeyPath, program.RegistryKeyPath, StringComparison.OrdinalIgnoreCase))
                .Select(p => NormalizeName(p.Name))
                .Where(n => n.Length > 0 && n != normalized)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Переносимые двойники — другие программы, даже с тем же именем: не отфильтровываются
            foreach (var name in protectedNames ?? Enumerable.Empty<string>())
            {
                var normalizedProtected = NormalizeName(name);
                if (normalizedProtected.Length > 0)
                    otherProgramNames.Add(normalizedProtected);
            }

            var candidates = new List<(string Path, LeftoverConfidence Confidence)>();

            foreach (var root in ScanRoots)
            {
                report.SearchedLocations.Add(root);
                CollectTopLevelMatches(candidates, root, normalized, normalizedBase, nestedUnderPublisher: false);

                // Вложенная папка издателя — всегда уровень «Похоже»
                if (!string.IsNullOrWhiteSpace(program.Publisher))
                    CollectTopLevelMatches(candidates, Path.Combine(root, program.Publisher), normalized, normalizedBase, nestedUnderPublisher: true);
            }

            if (!string.IsNullOrWhiteSpace(program.InstallLocation) && Directory.Exists(program.InstallLocation))
                candidates.Add((program.InstallLocation.TrimEnd(Path.DirectorySeparatorChar), LeftoverConfidence.Exact));

            foreach (var candidate in candidates.DistinctBy(c => c.Path, StringComparer.OrdinalIgnoreCase))
            {
                // Исключение других программ: имя совпадает с DisplayName установленной программы
                if (otherProgramNames.Contains(NormalizeName(Path.GetFileName(candidate.Path))))
                    continue;

                var size = 0L;
                try
                {
                    size = new DirectoryInfo(candidate.Path)
                        .EnumerateFiles("*", SearchOption.AllDirectories)
                        .Sum(f => { try { return f.Length; } catch { return 0L; } });
                }
                catch
                {
                    // нечитаемая часть — размер best-effort
                }
                report.Files.Add(new LeftoverFile { Path = candidate.Path, SizeBytes = size, Confidence = candidate.Confidence });
            }

            // Ключи реестра: HKCU и HKLM Software\<Имя> — точное совпадение
            foreach (var (rootName, root) in new[]
                     {
                         ("HKEY_CURRENT_USER", Registry.CurrentUser),
                         ("HKEY_LOCAL_MACHINE", Registry.LocalMachine)
                     })
            {
                RegistryKey key = null;
                try
                {
                    var keyPath = rootName + @"\Software\" + program.Name;
                    report.SearchedLocations.Add(keyPath);
                    key = root.OpenSubKey(@"Software" + "\\" + program.Name);
                    if (key != null)
                        report.RegistryKeys.Add(new LeftoverRegistryKey { Path = keyPath });
                }
                catch
                {
                    // нет доступа к ветке — не остаток для этого пользователя
                }
                finally
                {
                    key?.Dispose();
                }
            }

            return report;
        }

        // ---------- Отображение программы в списке (v1.6) ----------

        /// <summary>
        /// Источник значка программы — три уровня: DisplayIcon из реестра (существующий файл)
        /// → первый исполняемый файл в папке установки → пусто (заглушка в интерфейсе).
        /// Ничего не извлекает и никуда не пишет — только разрешение пути.
        /// </summary>
        public string ResolveIconSource(InstalledProgram program)
        {
            if (program == null)
                return "";

            var fromRegistry = ResolveDisplayIcon(program);
            if (fromRegistry.Length > 0 && File.Exists(fromRegistry))
                return fromRegistry;

            var folder = program.InstallLocation;
            if (folder.Length > 0 && Directory.Exists(folder))
            {
                try
                {
                    var exe = Directory.EnumerateFiles(folder, "*.exe")
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
                    if (exe != null)
                        return exe;
                }
                catch
                {
                    // нечитаемая папка установки — заглушка
                }
            }

            return "";
        }

        /// <summary>
        /// Источник значка Зарегистрированной переносимой программы: выбранный exe
        /// (существующий) → первый exe в папке → пусто.
        /// </summary>
        public string ResolveIconSource(PortableProgram program)
        {
            if (program == null || string.IsNullOrWhiteSpace(program.FolderPath))
                return "";

            if (!string.IsNullOrWhiteSpace(program.ExePath) && File.Exists(program.ExePath))
                return program.ExePath;

            var folder = program.FolderPath;
            if (!Directory.Exists(folder))
                return "";
            try
            {
                return Directory.EnumerateFiles(folder, "*.exe")
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault() ?? "";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>Место хранения переносимой программы — её папка, пока она существует.</summary>
        public string ResolveInstallFolder(PortableProgram program)
        {
            if (program == null || string.IsNullOrWhiteSpace(program.FolderPath))
                return "";
            var folder = program.FolderPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return DirectoryExists(folder) ? folder : "";
        }

        /// <summary>
        /// Разбор DisplayIcon: кавычки или путь целиком, затем отсечение «,индекс».
        /// Относительный путь разрешается против папки деинсталлятора; неразрешимый — пусто.
        /// </summary>
        internal static string ResolveDisplayIcon(InstalledProgram program)
        {
            var raw = program.DisplayIcon?.Trim() ?? "";
            if (raw.Length == 0)
                return "";

            string file;
            if (raw[0] == '"')
            {
                var close = raw.IndexOf('"', 1);
                if (close < 0)
                    return "";
                file = raw.Substring(1, close - 1).Trim();
            }
            else
            {
                var comma = raw.LastIndexOf(',');
                file = comma > 0 && comma + 1 < raw.Length && int.TryParse(raw.Substring(comma + 1), out _)
                    ? raw.Substring(0, comma).Trim()
                    : raw;
            }

            if (file.Length == 0)
                return "";
            if (Path.IsPathRooted(file))
                return file;

            var (uninstaller, _) = SplitUninstallCommand(program.UninstallString ?? "");
            if (uninstaller != null && Path.IsPathRooted(uninstaller))
            {
                try { return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(uninstaller), file)); }
                catch { return ""; }
            }
            return "";
        }

        /// <summary>
        /// Место хранения программы: InstallLocation из реестра (существующая папка)
        /// → папка деинсталлятора → пусто (место установки неизвестно).
        /// </summary>
        public string ResolveInstallFolder(InstalledProgram program)
        {
            if (program == null)
                return "";

            var location = (program.InstallLocation ?? "").Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (location.Length > 0 && DirectoryExists(location))
                return location;

            var (uninstaller, _) = SplitUninstallCommand(program.UninstallString ?? "");
            if (uninstaller != null && Path.IsPathRooted(uninstaller))
            {
                try
                {
                    var folder = Path.GetDirectoryName(uninstaller);
                    if (folder.Length > 0 && DirectoryExists(folder))
                        return folder;
                }
                catch
                {
                    // некорректный путь деинсталлятора — место неизвестно
                }
            }

            return "";
        }

        private static bool DirectoryExists(string path)
        {
            try { return Directory.Exists(path); }
            catch { return false; }
        }

        /// <summary>
        /// Папки непосредственно в каталоге, чьё имя равно имени программы или её
        /// базенному имени. В корне скана полное имя даёт «Точно», базовое — «Похоже»;
        /// внутри папки издателя любое совпадение — «Похоже». Нечитаемый каталог пропускается.
        /// </summary>
        private static void CollectTopLevelMatches(List<(string Path, LeftoverConfidence Confidence)> candidates,
            string root, string normalized, string normalizedBase, bool nestedUnderPublisher)
        {
            IEnumerable<string> directories;
            try
            {
                directories = Directory.EnumerateDirectories(root).ToList();
            }
            catch
            {
                return; // нет доступа — корень проверен настолько, насколько возможно
            }

            foreach (var directory in directories)
            {
                string leaf;
                try
                {
                    leaf = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar));
                }
                catch
                {
                    continue;
                }

                var normalizedLeaf = NormalizeName(leaf);
                if (normalizedLeaf == normalized)
                    candidates.Add((directory, nestedUnderPublisher ? LeftoverConfidence.Similar : LeftoverConfidence.Exact));
                else if (normalizedBase.Length > 0 && normalizedLeaf == normalizedBase)
                    candidates.Add((directory, LeftoverConfidence.Similar));
            }
        }

        /// <summary>
        /// Базовое имя программы: DisplayName без скобок, версии (92.0.1, 24.09, 2024, v2)
        /// и разрядности (x64, 64-bit). Одиночное число версией не считается: «Portal 2»
        /// и «Portal» — разные игры. Имя папки этой обработке не подвергается.
        /// </summary>
        internal static string BaseName(string name)
        {
            var current = (name ?? "").Trim();
            string previous;
            do
            {
                previous = current;
                current = Regex.Replace(current, @"\s*\([^)]*\)", "");
                current = Regex.Replace(current, @"\s+\d+(\.\d+)+\b.*$", "");
                current = Regex.Replace(current, @"\s+v\d+(\.\d+)*\b.*$", "", RegexOptions.IgnoreCase);
                current = Regex.Replace(current, @"\s+(19|20)\d{2}\b.*$", "");
                current = Regex.Replace(current, @"\s+(x64|x86|64-bit|32-bit|win64|win32|amd64|arm64)\s*$", "", RegexOptions.IgnoreCase);
                current = current.Trim().TrimEnd('-', '_').Trim();
            } while (current != previous);

            return current;
        }

        // ---------- Переносимые программы: допуск папки (v1.6 тикет 05) ----------

        /// <summary>Результат проверки допуска папки для Зарегистрированной переносимой программы.</summary>
        public class FolderAdmission
        {
            public bool Allowed { get; init; }
            /// <summary>Причина отказа — показывается пользователю; пусто, если допуск дан.</summary>
            public string Reason { get; init; } = "";
            /// <summary>Папка, о которой принято решение (для exe — его каталог), без концевого слэша.</summary>
            public string Folder { get; init; } = "";
        }

        /// <summary>
        /// Можно ли зарегистрировать папку как переносимую программу. Запрещены: корень диска,
        /// профиль пользователя и его стандартные подпапки (и всё, что их содержит), системные
        /// папки, а также папка, внутри которой лежит другая известная программа — иначе
        /// удаление снесло бы чужое. Отказ всегда объясняется.
        /// </summary>
        /// <param name="path">Папка или исполняемый файл (тогда проверяется его каталог).</param>
        /// <param name="knownProgramFolders">Папки известных программ: установленные и другие переносимые.</param>
        public FolderAdmission CheckPortableFolder(string path, IEnumerable<string> knownProgramFolders = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                return Refuse(path ?? "", "Папка не указана.");

            string folder;
            try
            {
                folder = path.Trim();
                if (File.Exists(folder))
                    folder = Path.GetDirectoryName(folder);
                folder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return Refuse(path, "Недопустимый путь.");
            }

            if (!Directory.Exists(folder))
                return Refuse(folder, "Папка не существует.");

            var root = Path.GetPathRoot(folder)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(folder, root, StringComparison.OrdinalIgnoreCase))
                return Refuse(folder, "Это корень диска. Укажите папку самой программы.");

            foreach (var (systemPath, title, hard) in SystemLocations())
            {
                if (string.IsNullOrEmpty(systemPath))
                    continue;
                var location = systemPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                // сам каталог или то, что его содержит (C:\\Users содержит профили)
                if (SameFolder(location, folder) || IsInside(location, folder))
                    return Refuse(folder, $"«{title}» — не место переносимой программы. Укажите папку самой программы.");

                // внутри Windows и Program Files переносимых программ не бывает
                if (hard && IsInside(folder, location))
                    return Refuse(folder, $"Это внутри «{title}». Укажите папку самой программы.");
            }

            foreach (var known in knownProgramFolders ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(known))
                    continue;
                string knownFolder;
                try
                {
                    knownFolder = Path.GetFullPath(known).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
                catch
                {
                    continue;
                }

                var title = Path.GetFileName(knownFolder);
                if (SameFolder(knownFolder, folder))
                    return Refuse(folder, $"Эта папка уже принадлежит программе «{title}».");
                if (IsInside(knownFolder, folder))
                    return Refuse(folder, $"Внутри находится другая программа — «{title}». Укажите папку самой программы.");
            }

            return new FolderAdmission { Allowed = true, Folder = folder };
        }

        private static FolderAdmission Refuse(string folder, string reason)
        {
            return new FolderAdmission { Allowed = false, Reason = reason, Folder = folder ?? "" };
        }

        /// <summary>child лежит строго внутри parent.</summary>
        private static bool IsInside(string child, string parent)
        {
            if (string.IsNullOrEmpty(child) || string.IsNullOrEmpty(parent))
                return false;
            return child.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || child.StartsWith(parent + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static bool SameFolder(string a, string b)
        {
            return string.Equals(
                (a ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                (b ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Места, которые нельзя регистрировать как переносимую программу:
        /// (путь, название для объяснения, «жёсткое» — внутри него тоже запрещено).
        /// </summary>
        private static IEnumerable<(string Path, string Title, bool Hard)> SystemLocations()
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Windows", true);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files", true);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files (x86)", true);
            yield return (profile, "профиль пользователя", false);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Рабочий стол", false);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Документы", false);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Музыка", false);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Изображения", false);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Видео", false);
            if (!string.IsNullOrEmpty(profile))
                yield return (Path.Combine(profile, "Downloads"), "Загрузки", false);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProgramData", false);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppData", false);
            yield return (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppData\\Local", false);
        }

        /// <summary>Нормализация имени для сопоставления: обрезка, нижний регистр.</summary>
        internal static string NormalizeName(string name)
        {
            return (name ?? "").Trim().ToLowerInvariant();
        }

        // ---------- Удаление ключей реестра-остатков (v1.5 тикет 05) ----------

        /// <summary>Публичная проверка существования ключа (UI и тесты).</summary>
        public bool RegistryKeyExistsPublic(string fullKeyPath)
        {
            return RegistryKeyExists(fullKeyPath);
        }

        /// <summary>
        /// Удаление ключей реестра-остатков: HKCU — правами пользователя; HKLM — через
        /// повышенный воркер (ADR-0002). Отсутствующий ключ — не ошибка.
        /// Возвращает список ключей, которые удалить не удалось (UAC отклонён и т.п.).
        /// </summary>
        public List<string> DeleteRegistryKeys(IEnumerable<string> keyPaths)
        {
            var notDeleted = new List<string>();
            var hklmKeys = new List<string>();

            foreach (var path in keyPaths ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(path))
                    continue;
                if (path.StartsWith("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase))
                    hklmKeys.Add(path);
                else if (path.StartsWith("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        DeleteKeyDirect(path);
                    }
                    catch
                    {
                        notDeleted.Add(path);
                    }
                }
            }

            if (hklmKeys.Count > 0)
                notDeleted.AddRange(DeleteKeysViaElevatedWorker(hklmKeys));

            return notDeleted;
        }

        /// <summary>
        /// Удаление ключа (HKCU/HKLM) — без маршрутизации; используется напрямую
        /// повышенным воркером, который уже администратор.
        /// </summary>
        internal static void DeleteKeyDirect(string fullKeyPath)
        {
            var parsed = SplitKeyPath(fullKeyPath);
            if (parsed == null)
                throw new InvalidOperationException("Неизвестный куст реестра: " + fullKeyPath);

            var subPath = parsed.Value.SubPath;
            var leaf = subPath.Substring(subPath.LastIndexOf('\\') + 1);
            var parentPath = subPath.Substring(0, subPath.Length - leaf.Length).TrimEnd('\\');

            using var parent = parsed.Value.Root.OpenSubKey(parentPath, writable: true);
            parent?.DeleteSubKeyTree(leaf, throwOnMissingSubKey: false);
        }

        private List<string> DeleteKeysViaElevatedWorker(List<string> keys)
        {
            var remaining = keys.ToList();
            try
            {
                var jobsPath = ElevatedCleanRunner.CreateJobsPath();
                var jobs = new List<ElevatedCleanTask> { new ElevatedCleanTask { RegistryKeys = keys } };
                File.WriteAllText(jobsPath, JsonSerializer.Serialize(jobs));

                var psi = new ProcessStartInfo
                {
                    FileName = Environment.ProcessPath,
                    Arguments = ElevatedCleanRunner.CommandLineFlag + " \"" + jobsPath + "\"",
                    UseShellExecute = true,
                    Verb = "runas"
                };
                using var proc = Process.Start(psi);
                proc?.WaitForExit();

                remaining = keys.Where(k => RegistryKeyExists(k)).ToList();
                try { File.Delete(jobsPath); File.Delete(jobsPath + ElevatedCleanRunner.ResultsSuffix); } catch { }
            }
            catch
            {
                // UAC отклонён или воркер не запустился — ключи остались, честный список
            }
            return remaining;
        }

        // ---------- Удаление остатков-файлов (v1.5 тикет 04) ----------

        /// <summary>
        /// Удаление папки-остатка ЦЕЛИКОМ: в корзину (permanent=false) или насовсем (permanent=true).
        /// Реализация — делегирование в CleaningService: reparse-безопасный Walk, манифест
        /// при «насовсем», корзина при обычном режиме; пустой корень после очистки сносится.
        /// Отсутствующий путь — тихий отказ без исключения.
        /// </summary>
        public void DeleteLeftoverFiles(string path, bool permanent)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return;

            // Корень-ссылка: удаляем только саму ссылку — перечисление через неё
            // трогало бы содержимое цели (тикет 04: «корень-ссылка не удаляется»
            // в смысле цели; сама ссылка как часть остатка уходит)
            if (IsReparsePoint(path))
            {
                try { Directory.Delete(path, false); } catch { }
                return;
            }

            var cleaning = new CleaningService { DeletionDirectory = DeletionDirectory };
            cleaning.Clean(0, path, permanent); // содержимое (внутри — reparse-безопасность, цель ссылки не затрагивается)

            // Ссылки внутри папки — часть остатка: удаляем саму ссылку (RemoveDirectory
            // у reparse-точки не трогает цель), чтобы папка могла уйти целиком
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(path))
                {
                    try
                    {
                        if (IsReparsePoint(entry))
                            Directory.Delete(entry, false);
                    }
                    catch { }
                }
            }
            catch { }

            try
            {
                Directory.Delete(path, false); // опустевший корень долой
            }
            catch
            {
                // корень занят (неснятый файл) — остаётся, честный остаток
            }
        }

        // ---------- Удаление переносимой программы (v1.6 тикет 06) ----------

        /// <summary>Результат удаления Зарегистрированной переносимой программы.</summary>
        public class PortableRemovalResult
        {
            /// <summary>Папка программы фактически исчезла.</summary>
            public bool Removed { get; init; }
            /// <summary>Остатки после удаления; null — программа ещё не удалена, хвосты не ищутся.</summary>
            public LeftoverReport Leftovers { get; init; }
        }

        /// <summary>
        /// Удаление переносимой программы: папка целиком (в корзину или насовсем), затем —
        /// только если папка фактически исчезла — скан Остатков по её имени.
        /// Если что-то осталось (файл занят), скан не запускается: «программа ещё не удалена».
        /// </summary>
        /// <param name="protectedNames">Имена других переносимых программ; собственное имя не защищается от себя.</param>
        public PortableRemovalResult RemovePortableProgram(PortableProgram program, bool permanent, IEnumerable<string> protectedNames = null)
        {
            var notRemoved = new PortableRemovalResult { Removed = false, Leftovers = null };
            if (program == null || string.IsNullOrWhiteSpace(program.FolderPath))
                return notRemoved;

            var folder = program.FolderPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!DirectoryExists(folder))
                return notRemoved;

            DeleteLeftoverFiles(folder, permanent);
            if (DirectoryExists(folder))
                return notRemoved;

            var scanTarget = new InstalledProgram { Name = program.Name };
            var ownName = NormalizeName(program.Name);
            var others = (protectedNames ?? Enumerable.Empty<string>())
                .Where(n => NormalizeName(n) != ownName);
            return new PortableRemovalResult
            {
                Removed = true,
                Leftovers = FindLeftovers(scanTarget, others)
            };
        }

        /// <summary>Junction, symlink, OneDrive-плейсхолдер — элемент с reparse-точкой.</summary>
        private static bool IsReparsePoint(string path)
        {
            try
            {
                return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Разбор UninstallString: кавычки → exe + аргументы; без кавычек — exe до первого
        /// пробела, если такой файл существует (с пробой .exe), иначе вся строка целиком.
        /// </summary>
        internal static (string Exe, string Args) SplitUninstallCommand(string uninstallString)
        {
            var s = uninstallString?.Trim() ?? "";
            if (s.Length == 0)
                return (null, null);

            if (s[0] == '"')
            {
                var close = s.IndexOf('"', 1);
                if (close > 1)
                    return (s.Substring(1, close - 1), s.Substring(close + 1).TrimStart());
            }

            if (File.Exists(s))
                return (s, "");

            var space = s.IndexOf(' ');
            if (space > 0)
            {
                var exe = s.Substring(0, space);
                if (ExistsOnFilesystem(exe) || ExistsOnFilesystem(exe + ".exe"))
                    return (exe, s.Substring(space + 1).TrimStart());
            }

            return (s, "");
        }

        /// <summary>Файл существует по абсолютному пути или в одном из каталогов PATH.</summary>
        private static bool ExistsOnFilesystem(string fileName)
        {
            if (Path.IsPathRooted(fileName))
                return File.Exists(fileName);
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(';'))
            {
                if (string.IsNullOrWhiteSpace(dir))
                    continue;
                try
                {
                    if (File.Exists(Path.Combine(dir.Trim(), fileName)))
                        return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>Существует ли ключ по пути вида «HKEY_CURRENT_USER\SOFTWARE\...».</summary>
        private static bool RegistryKeyExists(string fullKeyPath)
        {
            var parsed = SplitKeyPath(fullKeyPath);
            if (parsed == null)
                return false;
            RegistryKey sub = null;
            try
            {
                sub = parsed.Value.Root.OpenSubKey(parsed.Value.SubPath);
                return sub != null;
            }
            catch
            {
                return false;
            }
            finally
            {
                sub?.Dispose();
            }
        }

        /// <summary>Разбор пути ключа на (корневой куст, путь ниже); null — неизвестный куст.</summary>
        private static (RegistryKey Root, string SubPath)? SplitKeyPath(string fullKeyPath)
        {
            var rootName = fullKeyPath.Split('\\')[0];
            var sub = fullKeyPath.Substring(rootName.Length).TrimStart('\\');
            RegistryKey root = null;
            if (rootName.Equals("HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase)) root = Registry.LocalMachine;
            else if (rootName.Equals("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase)) root = Registry.CurrentUser;
            else if (rootName.Equals("HKEY_CLASSES_ROOT", StringComparison.OrdinalIgnoreCase)) root = Registry.ClassesRoot;
            else if (rootName.Equals("HKEY_USERS", StringComparison.OrdinalIgnoreCase)) root = Registry.Users;
            if (root == null || string.IsNullOrEmpty(sub))
                return null;
            return (root, sub);
        }
    }
}
