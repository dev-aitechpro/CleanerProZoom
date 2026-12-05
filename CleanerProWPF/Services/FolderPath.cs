using System;
using System.IO;

namespace CleanerProWPF.Services
{
/// <summary>
/// Единая нормализация путей к папкам: полный путь без концевых разделителей.
/// Сравнение папок — по нормализованным путям, без учёта регистра.
/// </summary>
internal static class FolderPath
{
    /// <summary>Полный путь без концевых слэшей; «C:\» остаётся корнем диска.</summary>
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            ? root
            : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>Одна и та же папка (регистр и концевой слэш не важны).</summary>
    public static bool Same(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;
        try
        {
            return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
}
