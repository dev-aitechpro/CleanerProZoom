using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CleanerProWPF.Services
{
    /// <summary>
    /// Извлечение значка программы из exe/dll/ico для списка (v1.6 тикет 02).
    /// Источник выбирает UninstallService.ResolveIconSource; здесь только картинка
    /// и кэш удачных извлечений (чтобы поиск по списку не переизвлекал значки).
    /// Неудача не кэшируется: после «Обновить» значок пробуется снова.
    /// Слой отображения — проверяется вручную.
    /// </summary>
    internal static class ProgramIconExtractor
    {
        /// <summary>Запрашиваемый размер: с запасом под масштабирование Windows.</summary>
        private const int RequestedSize = 48;

        private static readonly ConcurrentDictionary<string, ImageSource> Cache = new ConcurrentDictionary<string, ImageSource>();

        /// <summary>Значок из кэша; null — ещё не извлекался или извлечь не удалось.</summary>
        public static ImageSource FromCache(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;
            return Cache.TryGetValue(path, out var icon) ? icon : null;
        }

        /// <summary>Извлечь значок и закэшировать при успехе; null — значка нет или файл не читается.</summary>
        public static ImageSource Extract(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            var cached = FromCache(path);
            if (cached != null)
                return cached;

            var icon = TryExtract(path);
            if (icon != null)
                Cache.TryAdd(path, icon);
            return icon;
        }

        private static ImageSource TryExtract(string path)
        {
            var handles = new IntPtr[1];
            var ids = new int[1];
            try
            {
                var count = PrivateExtractIcons(path, 0, RequestedSize, RequestedSize, handles, ids, 1, 0);
                if (count == 0 || handles[0] == IntPtr.Zero)
                    return null;

                var source = Imaging.CreateBitmapSourceFromHIcon(handles[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze(); // переносится на поток интерфейса
                return source;
            }
            catch
            {
                return null; // нет значка, битый файл, недоступный путь — заглушка
            }
            finally
            {
                if (handles[0] != IntPtr.Zero)
                    DestroyIcon(handles[0]);
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int PrivateExtractIcons(string fileName, int iconIndex, int width, int height,
            IntPtr[] icons, int[] iconIds, int count, int flags);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
