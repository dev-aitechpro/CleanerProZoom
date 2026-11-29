using System;
using System.Net.Http;
using System.Text.Json;

namespace CleanerProWPF.Services
{
    /// <summary>
    /// Проверка обновлений через GitHub Releases (v1.3 тикет 03).
    /// Сетевой вызов машинозависим и не тестируется юнит-тестами;
    /// чистая логика разбора и сравнения версий — тестируется.
    /// </summary>
    public class UpdateChecker
    {
        public const string ReleasesApiUrl = "https://api.github.com/repos/dev-aitechpro/CleanerProZoom/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/dev-aitechpro/CleanerProZoom/releases/latest";

        private static readonly HttpClient Client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5)
        };

        static UpdateChecker()
        {
            // GitHub API требует User-Agent
            Client.DefaultRequestHeaders.UserAgent.ParseAdd("CleanerNeurocode-UpdateCheck");
        }

        /// <summary>Текущая версия приложения — из версии сборки, не из строки в коде.</summary>
        public static Version CurrentVersion()
        {
            return System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);
        }

        /// <summary>Тег «v1.3.0» → версия; битый тег → null.</summary>
        public static Version ParseTag(string tagName)
        {
            if (string.IsNullOrWhiteSpace(tagName))
                return null;
            var text = tagName.Trim().TrimStart('v', 'V');
            return Version.TryParse(text, out var version) ? version : null;
        }

        /// <summary>Обновление есть, только если релиз строго новее текущей версии.</summary>
        public static bool IsNewer(Version latest, Version current)
        {
            if (latest == null || current == null)
                return false;
            return latest > current;
        }

        /// <summary>
        /// Сетевая проверка последнего релиза. null — проверить не удалось
        /// (нет сети, битый ответ или тег, новая версия не вышла).
        /// </summary>
        public (Version Latest, string Url)? CheckForUpdate()
        {
            try
            {
                using (var stream = Client.GetStreamAsync(ReleasesApiUrl).GetAwaiter().GetResult())
                {
                    using (var json = JsonDocument.Parse(stream))
                    {
                        var tag = json.RootElement.GetProperty("tag_name").GetString();
                        var latest = ParseTag(tag);
                        if (latest == null || !IsNewer(latest, CurrentVersion()))
                            return null;
                        return (latest, ReleasesPageUrl);
                    }
                }
            }
            catch
            {
                return null; // нет сети или битый ответ — тихо, без диалогов
            }
        }
    }
}
