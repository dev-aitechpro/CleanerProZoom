using System;
using System.IO;

namespace CleanerProWPF.Services
{
    /// <summary>
    /// Атомарная запись текстового файла (v1.2 тикет 02): temp-файл рядом + Replace/Move.
    /// Сбой в момент записи не оставляет битый файл: либо старый валидный, либо новый.
    /// Возвращает false, если файл записать не удалось (залочен, нет прав).
    /// </summary>
    internal static class AtomicFile
    {
        public static bool WriteAllText(string path, string text)
        {
            var tempPath = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(tempPath, text);
                if (File.Exists(path))
                    File.Replace(tempPath, path, null);
                else
                    File.Move(tempPath, path);
                return true;
            }
            catch
            {
                try { File.Delete(tempPath); } catch { }
                System.Diagnostics.Debug.WriteLine("Не удалось сохранить файл: " + path);
                return false;
            }
        }
    }
}
