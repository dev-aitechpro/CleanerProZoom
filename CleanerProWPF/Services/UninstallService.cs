using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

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
