using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using CleanerProWPF.Services;

namespace CleanerProWPF
{
    public partial class MainWindow : Window
    {
        private readonly CleaningService _cleaning = new CleaningService();
        private readonly UninstallService _uninstallService = new UninstallService();
        // Зарегистрированные переносимые программы (v1.6 тикет 05): хранилище и текущий список
        private readonly PortableProgramStore _portableStore = new PortableProgramStore();
        private List<PortableProgram> _portablePrograms = new List<PortableProgram>();
        private readonly SettingsStore _settingsStore = new SettingsStore();
        private readonly HistoryStore _historyStore = new HistoryStore();
        private readonly UpdateChecker _updateChecker = new UpdateChecker();
        private CleanerSettings _settings = new CleanerSettings();
        // Идентификаторы 1–9 заняты встроенными задачами; свои пути продолжают нумерацию с 10
        private int _nextCustomId = 10;
        private System.Collections.ObjectModel.ObservableCollection<TaskItem> tasks = new System.Collections.ObjectModel.ObservableCollection<TaskItem>();
        private Dictionary<int, long> scanResults = new Dictionary<int, long>();
        private Dictionary<int, string> scanFailures = new Dictionary<int, string>();
        // Ссылки (junction/symlink/OneDrive), пропущенные при обходе, — для пометки в статусе
        private Dictionary<int, int> skippedLinks = new Dictionary<int, int>();
        // Отменяемые операции (v1.2 тикет 04): повторный клик по активной кнопке отменяет
        private bool _scanRunning;
        private bool _cleanRunning;
        private System.Threading.CancellationTokenSource _scanCts;
        private System.Threading.CancellationTokenSource _cleanCts;
        // Доступна новая версия (v1.3 тикет 03); null — показывать нечего
        private string _updateLine;
        private string _updateUrl;
        // Текущая тема интерфейса (v1.4 тикет 04)
        private string _currentTheme = "dark";
        // Текущая секция навигации (v1.5 тикет 01): cleaning / programs
        private string _currentSection = "cleaning";
        private List<InstalledProgram> _allPrograms = new List<InstalledProgram>();
        private string _freeableLine;

        public MainWindow()
        {
            InitializeComponent();
            LogoVersion.Text = "by Neurocode · v" + UpdateChecker.CurrentVersion().ToString(3);
            _ = CheckForUpdatesInBackground();
            if (!SystemParameters.ClientAreaAnimation)
            {
                // MOT-011: анимации выключены в Windows — декоративный hover-scale кнопок не запускаем
                AnalyzeBtn.Triggers.Clear();
                CleanBtn.Triggers.Clear();
            }
            InitializeTasks();
            UpdateSelectedCount();
            UpdateTotalSize();
            UpdateSystemStatus();
        }

        private void UpdateSystemStatus()
        {
            try
            {
                var status = _cleaning.ComputeSystemStatus();

                var statusBox = FindName("SystemStatusBox") as StackPanel;
                if (statusBox != null)
                {
                    statusBox.Children.Clear();

                    var header = new TextBlock
                    {
                        Text = "Состояние системы",
                        FontSize = 12,
                        Foreground = ThemeBrush("TextSecondary")
                    };
                    statusBox.Children.Add(header);

                    var valueBlock = new TextBlock
                    {
                        FontSize = 18,
                        FontWeight = FontWeights.Bold,
                        Margin = new Thickness(0, 2, 0, 0)
                    };
                    var converter = new BrushConverter();
                    valueBlock.Foreground = (Brush)converter.ConvertFromString(status.StatusColor);
                    valueBlock.Inlines.Add(new Run(status.StatusIcon + " "));
                    valueBlock.Inlines.Add(new Run(status.StatusText));
                    statusBox.Children.Add(valueBlock);

                    var detailsBlock = new TextBlock
                    {
                        Text = status.Details,
                        FontSize = 11,
                        Foreground = ThemeBrush("TextSecondary")
                    };
                    statusBox.Children.Add(detailsBlock);

                    if (!string.IsNullOrEmpty(_freeableLine))
                    {
                        statusBox.Children.Add(new TextBlock
                        {
                            Text = _freeableLine,
                            FontSize = 11,
                            Foreground = ThemeBrush("TextLink"),
                            Margin = new Thickness(0, 4, 0, 0)
                        });
                    }

                    if (_settings.LastCleanUtc != null)
                    {
                        statusBox.Children.Add(new TextBlock
                        {
                            Text = "Последняя очистка: " + _settings.LastCleanUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
                            FontSize = 11,
                            Foreground = ThemeBrush("TextSecondary"),
                            Margin = new Thickness(0, 2, 0, 0)
                        });
                    }

                    var historyLink = new TextBlock
                    {
                        FontSize = 11,
                        Margin = new Thickness(0, 4, 0, 0),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    var historyRun = new Run("🕘 История очисток")
                    {
                        Foreground = ThemeBrush("TextLink"),
                        TextDecorations = System.Windows.TextDecorations.Underline
                    };
                    historyLink.Inlines.Add(historyRun);
                    historyLink.MouseLeftButtonDown += (s, e) => { e.Handled = true; ShowHistoryDialog(); };
                    statusBox.Children.Add(historyLink);

                    if (_updateLine != null)
                    {
                        var updateLink = new TextBlock
                        {
                            FontSize = 11,
                            Margin = new Thickness(0, 4, 0, 0),
                            Cursor = System.Windows.Input.Cursors.Hand
                        };
                        var updateRun = new Run(_updateLine)
                        {
                            Foreground = ThemeBrush("AccentAmber"),
                            TextDecorations = System.Windows.TextDecorations.Underline
                        };
                        updateLink.Inlines.Add(updateRun);
                        updateLink.MouseLeftButtonDown += (s, e) => { e.Handled = true; OpenExternal(_updateUrl); };
                        statusBox.Children.Add(updateLink);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Ошибка обновления статуса: {ex.Message}");
            }
        }

        private void InitializeTasks()
        {
            var iconColors = new[]
            {
                "#3164fa", "#2ab674", "#8150eb", "#f59e0b",
                "#2ab674", "#ef4444", "#14b8a6", "#f59e0b", "#8150eb", "#3164fa",
                "#f59e0b", "#14b8a6", "#ef4444"
            };

            tasks = new System.Collections.ObjectModel.ObservableCollection<TaskItem>
            {
                new TaskItem { Id = 1, Name = "Временные файлы пользователя (%TEMP%)",
                    Path = Environment.GetEnvironmentVariable("TEMP") ?? "%TEMP%",
                    PathKind = "dir",
                    Description = "Удаление временных файлов из папки пользователя",
                    GeometryData = "M12 12a4 4 0 1 0-4-4 4 4 0 0 0 4 4zm0 2c-4.42 0-8 1.79-8 4v2h16v-2c0-2.21-3.58-4-8-4z", IconColor = iconColors[0],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 2, Name = "Системные временные файлы (Windows\\Temp)",
                    Path = @"C:\Windows\Temp",
                    PathKind = "dir",
                    Description = "Очистка системной папки временных файлов",
                    GeometryData = "M3 4h18v12H3V4zm2 2v8h14V6H5zm5 12h4v2h-4v-2z", IconColor = iconColors[1],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 3, Name = "Кэш обновлений (SoftwareDistribution\\Download)",
                    Path = @"C:\Windows\SoftwareDistribution\Download",
                    PathKind = "dir",
                    Description = "Удаление загруженных файлов обновлений Windows",
                    GeometryData = "M12 2 3 7v10l9 5 9-5V7l-9-5zm0 2.3L18.7 8 12 11.7 5.3 8 12 4.3zM5 9.7l6 3.4v6.6l-6-3.4V9.7zm14 0v6.6l-6 3.4v-6.6l6-3.4z", IconColor = iconColors[2],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 4, Name = "Prefetch (ускоритель запуска)",
                    Path = @"C:\Windows\Prefetch",
                    PathKind = "dir",
                    Description = "Очистка данных для ускорения запуска приложений",
                    GeometryData = "M13 2 4 14h6l-1 8 9-12h-6l1-8z", IconColor = iconColors[3],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 5, Name = "Кэш шейдеров NVIDIA",
                    Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NVIDIA", "GLCache"),
                    PathKind = "dir",
                    Description = "Очистка кэша шейдеров видеокарты NVIDIA",
                    GeometryData = "M12 5C6.5 5 2.4 10.4 2 12c.4 1.6 4.5 7 10 7s9.6-5.4 10-7c-.4-1.6-4.5-7-10-7zm0 11.2A4.2 4.2 0 1 1 16.2 12 4.2 4.2 0 0 1 12 16.2zM12 10a2 2 0 1 0 2 2 2 2 0 0 0-2-2z", IconColor = iconColors[4],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 6, Name = "Кэш шейдеров AMD",
                    Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMD", "ShaderCache"),
                    PathKind = "dir",
                    Description = "Очистка кэша шейдеров видеокарты AMD",
                    GeometryData = "M4 5h16a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1zm1 2v8h14V7H5zm-3 12h20v2H2v-2z", IconColor = iconColors[5],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 7, Name = "Сброс DNS-кэша",
                    Path = "cmd://ipconfig /flushdns",
                    PathKind = "cmd",
                    Description = "Очистка кэша DNS для обновления сетевых данных",
                    GeometryData = "M12 2a10 10 0 1 0 10 10A10 10 0 0 0 12 2zm7.9 9h-3.4a15 15 0 0 0-1.2-5.5A8 8 0 0 1 19.9 11zM12 4.2A13 13 0 0 1 14.5 11h-5A13 13 0 0 1 12 4.2zM4.1 11a8 8 0 0 1 4.6-5.5A15 15 0 0 0 7.5 11H4.1zm0 2h3.4a15 15 0 0 0 1.2 5.5A8 8 0 0 1 4.1 13zm7.9 6.8A13 13 0 0 1 9.5 13h5a13 13 0 0 1-2.5 6.8zm3.3-.8a15 15 0 0 0 1.2-5.5h3.4a8 8 0 0 1-4.6 5.5z", IconColor = iconColors[6],
                    Status = "Готово к очистке", IsChecked = true, IsReady = true },
                new TaskItem { Id = 8, Name = "Очистка истории Проводника",
                    Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Recent"),
                    PathKind = "dir",
                    Description = "Удаление истории поиска и списка последних файлов",
                    GeometryData = "M4 4h6l2 2h8a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1z", IconColor = iconColors[7],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 9, Name = "Запуск очистки диска (cleanmgr)",
                    Path = "cmd://cleanmgr",
                    PathKind = "cmd",
                    Description = "Запуск встроенной утилиты очистки диска Windows",
                    GeometryData = "M19 3h-2V1h-2v2h-2v2h2v2h2V5h2V3zM9 5H7V3H5v2H3v2h2v2h2V7h2V5zm12 8h-2v-2h-2v2h-2v2h2v2h2v-2h2v-2zM17.3 8.7 8 18l-2-2 9.3-9.3 2 2zM6.5 16.5l1 1L3 22l-1-1 4.5-4.5z", IconColor = iconColors[8],
                    Status = "Готово к очистке", IsChecked = true, IsReady = true },
                new TaskItem { Id = 10, Name = "Очистка корзины",
                    Path = CleaningService.RecycleBinPath,
                    PathKind = "recycle",
                    Description = "Опустошение корзины текущего пользователя",
                    GeometryData = "M9 3h6l1 2h4v2H4V5h4l1-2zM6 8h12l-1 13H7L6 8zm3 2v9h2v-9H9zm4 0v9h2v-9h-2z", IconColor = iconColors[9],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 11, Name = "Кэш Google Chrome",
                    Path = CleaningService.ChromeCachePath,
                    PathKind = "browser",
                    Description = "Кэш всех профилей Chrome (файлы, загрузки, GPU)",
                    GeometryData = "M12 2a10 10 0 1 0 10 10A10 10 0 0 0 12 2zm0 3a7 7 0 0 1 6.3 4H12a3 3 0 0 0-2.8 2L6.4 6A7 7 0 0 1 12 5zM5 8.7l3.2 5.6A3 3 0 0 0 12 15l-2.7 4.7A8 8 0 0 1 5 8.7zM12 10.6A1.4 1.4 0 1 1 10.6 12 1.4 1.4 0 0 1 12 10.6zm1.3 4.3h6A7 7 0 0 1 11 19.7l3-4.6a3 3 0 0 0-.7-.2z", IconColor = iconColors[10],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 12, Name = "Кэш Microsoft Edge",
                    Path = CleaningService.EdgeCachePath,
                    PathKind = "browser",
                    Description = "Кэш всех профилей Edge (файлы, загрузки, GPU)",
                    GeometryData = "M12 2a10 10 0 1 0 10 10A10 10 0 0 0 12 2zm0 2a8 8 0 1 1-8 8 8 8 0 0 1 8-8zm3.5 4.5-2.1 5-5 2.1 2.1-5 5-2.1zM12 11a1 1 0 1 0 1 1 1 1 0 0 0-1-1z", IconColor = iconColors[11],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 13, Name = "Кэш Firefox",
                    Path = CleaningService.FirefoxCachePath,
                    PathKind = "browser",
                    Description = "Кэш всех профилей Firefox (cache2)",
                    GeometryData = "M12 2s1 3-1 6c-1.3 2-3 3.2-3 6a6 6 0 0 0 12 0c0-2-1-3.6-2-5-.4 1.2-1.3 1.8-2 2 .8-2.6-.4-6.4-4-9z", IconColor = iconColors[12],
                    Status = "ожидает анализа", IsChecked = true }
            };

            foreach (var t in tasks)
                t.Permanent = true; // встроенные кэши удаляются насовсем

            LoadCustomPaths();

            _currentTheme = string.Equals(_settings.Theme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
            if (_currentTheme != "dark")
                ApplyThemeDictionary(_currentTheme);
            ThemeToggleBtn.Content = _currentTheme == "light" ? "🌙" : "☀️";

            TasksList.ItemsSource = tasks;
        }

        private void LoadCustomPaths()
        {
            _settings = _settingsStore.Load();
            foreach (var custom in _settings.CustomPaths)
                tasks.Add(CreateCustomTask(custom.Path, custom.Permanent));
        }

        private TaskItem CreateCustomTask(string folder, bool permanent)
        {
            return new TaskItem
            {
                Id = _nextCustomId++,
                Name = GetCustomName(folder),
                Path = folder,
                PathKind = "dir",
                Description = "Свой путь для очистки",
                GeometryData = "M4 4h6l2 2h8a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1z",
                IconColor = "#14b8a6",
                Status = "ожидает анализа",
                IsChecked = true,
                IsCustom = true,
                Permanent = permanent
            };
        }

        private static string GetCustomName(string path)
        {
            try
            {
                var full = Environment.ExpandEnvironmentVariables(path).TrimEnd('\\');
                var name = Path.GetFileName(full);
                return string.IsNullOrEmpty(name) ? path : name;
            }
            catch
            {
                return path;
            }
        }

        private void SaveSettings()
        {
            _settings.CustomPaths = tasks
                .Where(t => t.IsCustom)
                .Select(t => new CustomPathSetting { Path = t.Path, Permanent = t.Permanent })
                .ToList();
            _settingsStore.Save(_settings);
        }

        // ---------- Проверка обновлений (v1.3 тикет 03) ----------

        /// <summary>Фоновая проверка через 2 с после старта; неудача сети — тихо.</summary>
        private async System.Threading.Tasks.Task CheckForUpdatesInBackground()
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(2000);
                var result = await System.Threading.Tasks.Task.Run(() => _updateChecker.CheckForUpdate());
                if (result == null)
                    return;

                _updateLine = $"Доступна версия {result.Value.Latest} — открыть релиз";
                _updateUrl = result.Value.Url;
                UpdateSystemStatus();
            }
            catch
            {
                // Проверка не критична
            }
        }

        // ---------- История очисток (v1.3 тикет 02) ----------

        private void ShowHistoryDialog()
        {
            var entries = _historyStore.ReadLast(20);
            string listText;
            if (entries.Count == 0)
            {
                listText = "Пока нет очисток — история появится после первого сеанса.";
            }
            else
            {
                var sb = new System.Text.StringBuilder();
                foreach (var e in entries)
                {
                    if (e.Type == "uninstall")
                    {
                        sb.AppendLine($"{e.TimeUtc.ToLocalTime():dd.MM.yyyy HH:mm}  🧩 {e.ProgramName} — деинсталляция{(e.Cancelled ? " ⏹ не завершена" : " завершена")}");
                        continue;
                    }
                    var freed = e.FreedBytes != null ? CleaningService.FormatSize(e.FreedBytes.Value) : "—";
                    var mark = e.Cancelled ? " ⏹" : "";
                    sb.AppendLine($"{e.TimeUtc.ToLocalTime():dd.MM.yyyy HH:mm}  {freed.PadLeft(9)}  задач: {e.Processed}/{e.Tasks}{mark}");
                }
                listText = sb.ToString().TrimEnd();
            }

            ShowInfoDialog("История очисток и деинсталляций", listText, "Последние 20 записей (🧩 — деинсталляция, ⏹ — отменённое, «—» — объём неизвестен)");
        }

        /// <summary>Простой моноширинный диалог в тёмной теме (общий для истории и dry-run).</summary>
        private void ShowInfoDialog(string title, string listText, string footer)
        {
            var list = new TextBox
            {
                Text = listText,
                IsReadOnly = true,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12,
                BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                Foreground = ThemeBrush("TextBright"),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(12, 10, 12, 4)
            };

            var footerText = new TextBlock
            {
                Text = footer,
                Margin = new Thickness(14, 8, 14, 10),
                Foreground = ThemeBrush("TextSecondary")
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(list, 0);
            Grid.SetRow(footerText, 1);
            grid.Children.Add(list);
            grid.Children.Add(footerText);

            var dialog = new Window
            {
                Title = title,
                Owner = this,
                Width = 760,
                Height = 500,
                MinWidth = 560,
                MinHeight = 320,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = ThemeBrush("BgCard"),
                Content = grid
            };
            dialog.ShowDialog();
        }

        /// <summary>Открыть внешний адрес (ссылки на релиз, соцсети).</summary>
        private void OpenExternal(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось открыть ссылку: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateSelectedCount()
        {
            var total = tasks.Count;
            var checkedCount = tasks.Count(t => t.IsChecked);
            SelectedCount.Text = $"{checkedCount} из {total}";
        }

        // ---------- Dry-run: «Показать, что будет удалено» (v1.2 тикет 06) ----------

        private async void ShowDeletionPreview(TaskItem task)
        {
            // Обход может быть долгим на большом дереве — считаем в фоне (паттерн TIC-04)
            var preview = await System.Threading.Tasks.Task.Run(() => _cleaning.EnumerateDeletions(task.Path));
            if (preview.Missing)
            {
                MessageBox.Show("Папка не найдена", "Показать, что будет удалено",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (preview.Failed)
            {
                MessageBox.Show("Путь недоступен", "Показать, что будет удалено",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var lines = new System.Text.StringBuilder();
            foreach (var entry in preview.Entries)
            {
                lines.AppendLine(entry.IsLink
                    ? $"{entry.Path}  — ссылка (пропускается)"
                    : $"{CleaningService.FormatSize(entry.Size).PadLeft(10)}  {entry.Path}");
            }
            var listText = preview.Entries.Count == 0
                ? "Папка пуста — удалять нечего."
                : lines.ToString().TrimEnd();

            var totals = $"Всего {preview.TotalEntries} {Plural(preview.TotalEntries, "запись", "записи", "записей")}, {CleaningService.FormatSize(preview.TotalBytes)}";
            if (preview.TotalEntries > preview.Entries.Count)
                totals += $", показаны первые {preview.Entries.Count}";

            ShowInfoDialog($"Что будет удалено — {task.Name}", listText, totals);
        }

        private void UpdateTotalSize()
        {
            long total = 0;
            foreach (var task in tasks)
            {
                if (task.IsChecked && scanResults.TryGetValue(task.Id, out long size))
                {
                    total += size;
                }
            }

            TotalSizeText.Text = $"Всего: {CleaningService.FormatSize(total)}";
        }

        private void OpenPath(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path))
                    return;

                if (path.StartsWith("cmd://"))
                {
                    var cmd = path.Replace("cmd://", "");
                    var confirm = MessageBox.Show($"Выполнить действие?\n{cmd}", "Подтверждение действия",
                                                  MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (confirm != MessageBoxResult.Yes)
                        return;
                    System.Diagnostics.Process.Start("cmd", $"/c {cmd}");
                    MessageBox.Show($"Выполнено: {cmd}", "Информация", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else if (CleaningService.IsRecycleBinTask(path))
                {
                    // «Показать содержимое» — системная папка корзины в проводнике
                    System.Diagnostics.Process.Start("explorer.exe", "shell:RecycleBinFolder");
                }
                else if (Directory.Exists(path))
                {
                    System.Diagnostics.Process.Start("explorer.exe", path);
                }
                else
                {
                    MessageBox.Show($"Путь не найден: {path}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SocialButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            if (button != null && button.Tag != null)
            {
                var url = button.Tag.ToString();
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = url,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Не удалось открыть ссылку: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private async void AnalyzeBtn_Click(object sender, RoutedEventArgs e)
        {
            // Повторный клик во время анализа — отмена операции
            if (_scanRunning)
            {
                _scanCts?.Cancel();
                return;
            }

            _scanRunning = true;
            _scanCts = new System.Threading.CancellationTokenSource();
            var token = _scanCts.Token;

            CleanBtn.IsEnabled = false;
            AnalyzeBtnText.Text = "■ ОТМЕНА";

            bool scanCancelled = false;
            await System.Threading.Tasks.Task.Run(() =>
            {
                scanResults.Clear();
                scanFailures.Clear();
                skippedLinks.Clear();
                var toScan = tasks.Where(t => !t.IsReady).ToList();
                int scanned = 0;
                foreach (var task in toScan)
                {
                    scanned++;
                    int progress = scanned;
                    Dispatcher.Invoke(() => { AnalyzeBtnText.Text = $"■ ОТМЕНА ({progress} из {toScan.Count})"; });

                    var scan = _cleaning.Analyze(task.Id, task.Path, token);
                    if (scan.Cancelled)
                    {
                        scanCancelled = true;
                        break;
                    }

                    scanResults[scan.TaskId] = scan.Size;
                    if (scan.SkippedLinks > 0)
                        skippedLinks[scan.TaskId] = scan.SkippedLinks;
                    if (scan.Failed || scan.Denied)
                        scanFailures[scan.TaskId] = scan.Denied ? "denied" : scan.Missing ? "missing" : "error";
                }
            });

            Dispatcher.Invoke(() =>
            {
                foreach (var task in tasks)
                {
                    if (scanResults.TryGetValue(task.Id, out long size))
                    {
                        task.SizeText = CleaningService.FormatSize(size);

                        if (!task.IsReady)
                        {
                            skippedLinks.TryGetValue(task.Id, out var links);
                            var linksSuffix = SkippedLinksSuffix(links);
                            var failureKind = scanFailures.TryGetValue(task.Id, out var kind) ? kind : null;
                            if (failureKind == "denied")
                                SetTaskStatus(task.Id, "нужны права администратора" + linksSuffix, "AccentAmber");
                            else if (failureKind == "missing")
                                SetTaskStatus(task.Id, "папка не найдена" + linksSuffix, "TextSecondary");
                            else if (failureKind == "error")
                                SetTaskStatus(task.Id, "⚠️ ошибка сканирования" + linksSuffix, "AccentAmber");
                            else if (size > 0)
                                SetTaskStatus(task.Id, "можно очистить" + linksSuffix, "AccentGreen");
                            else
                                SetTaskStatus(task.Id, "чисто" + linksSuffix, "TextSecondary");
                        }
                    }
                    else if (scanCancelled && !task.IsReady)
                    {
                        // Незавершённые задачи честно помечаются как отменённые
                        SetTaskStatus(task.Id, "⏹ отменено", "TextSecondary");
                    }
                }

                var totalBytes = scanResults.Values.Sum();
                UpdateTotalSize();
                MarkFreeableSize();

                AnalyzeBtnText.Text = "🔍 АНАЛИЗ";
                AnalyzeBtn.IsEnabled = true;
                CleanBtn.IsEnabled = true;
                _scanRunning = false;
                _scanCts?.Dispose();
                _scanCts = null;

                MessageBox.Show(scanCancelled
                    ? $"⏹ Анализ отменён.\nОбработано {scanResults.Count} задач, найдено {CleaningService.FormatSize(totalBytes)}"
                    : $"✅ Анализ завершён!\nНайдено {CleaningService.FormatSize(totalBytes)} для очистки",
                    "Результат анализа", MessageBoxButton.OK, MessageBoxImage.Information);
            });
        }

        private async void CleanBtn_Click(object sender, RoutedEventArgs e)
        {
            // Повторный клик во время очистки — отмена операции
            if (_cleanRunning)
            {
                _cleanCts?.Cancel();
                return;
            }

            var selected = tasks.Where(t => t.IsChecked).ToList();
            if (!selected.Any())
            {
                MessageBox.Show("Не выбрано ни одной категории для очистки", "Информация",
                              MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var elevated = selected.Where(t => _cleaning.NeedsElevation(t.Path)).ToList();
            var normal = selected.Except(elevated).ToList();

            var confirmText = elevated.Count > 0
                ? "Вы уверены, что хотите очистить выбранные задачи очистки?\nЭто действие нельзя отменить.\n\nДля системных задач потребуется одно подтверждение прав администратора."
                : "Вы уверены, что хотите очистить выбранные задачи очистки?\nЭто действие нельзя отменить.";
            var result = MessageBox.Show(confirmText, "Подтверждение очистки",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes)
                return;

            _cleanRunning = true;
            _cleanCts = new System.Threading.CancellationTokenSource();
            var token = _cleanCts.Token;

            // История: снимок размеров «до» — освободившееся считается только по известным
            var beforeSizes = new Dictionary<int, long>(scanResults);
            var freedPairs = new List<KeyValuePair<long?, long>>();

            AnalyzeBtn.IsEnabled = false;
            CleanBtnText.Text = "■ ОТМЕНА";

            bool cleanCancelled = false;
            var processed = new HashSet<int>();

            bool elevationAccepted = false;
            string elevationFailure = null;
            string jobsPath = null;
            System.Diagnostics.Process elevatedProc = null;

            if (elevated.Count > 0)
            {
                try
                {
                    jobsPath = ElevatedCleanRunner.CreateJobsPath();
                    var jobs = elevated.Select(t => new ElevatedCleanTask { Id = t.Id, Path = t.Path, Permanent = t.Permanent }).ToList();
                    File.WriteAllText(jobsPath, System.Text.Json.JsonSerializer.Serialize(jobs));

                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = Environment.ProcessPath,
                        Arguments = $"{ElevatedCleanRunner.CommandLineFlag} \"{jobsPath}\"",
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    elevatedProc = System.Diagnostics.Process.Start(psi);
                    elevationAccepted = true;
                }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    elevationAccepted = false; // пользователь отказал в UAC
                }
                catch (Exception ex)
                {
                    elevationFailure = ex.Message;
                    MessageBox.Show($"Не удалось запустить очистку с правами администратора:\n{ex.Message}",
                                  "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }

            await System.Threading.Tasks.Task.Run(() =>
            {
                // Разбор результатов повышенного работника (общий для обычного и отменённого пути)
                void ProcessElevatedResults()
                {
                    List<TaskCleanResult> results = null;
                    try
                    {
                        results = System.Text.Json.JsonSerializer.Deserialize<List<TaskCleanResult>>(File.ReadAllText(jobsPath + ElevatedCleanRunner.ResultsSuffix));
                    }
                    catch { }

                    Dispatcher.Invoke(() =>
                    {
                        if (results == null)
                        {
                            foreach (var task in elevated)
                            {
                                SetTaskStatus(task.Id, "⚠️ очистка не выполнена", "AccentAmber");
                                scanResults.Remove(task.Id); // размер неизвестен — из «можно освободить» исключаем
                            }
                            MarkFreeableSize();
                            return;
                        }

                        foreach (var r in results)
                        {
                            var task = tasks.FirstOrDefault(t => t.Id == r.TaskId);
                            if (task == null)
                                continue;

                            processed.Add(r.TaskId); // фактический итог работника не перезаписывается

                            if (!r.Cleaned)
                            {
                                SetTaskStatus(task.Id, "требуются права администратора", "AccentAmber");
                                continue;
                            }

                            UpdateTaskCleanResult(task.Id, r);
                            freedPairs.Add(new KeyValuePair<long?, long>(
                                beforeSizes.TryGetValue(r.TaskId, out var beforeElev) ? (long?)beforeElev : null,
                                r.RemainingBytes));
                        }
                    });
                }

                foreach (var task in normal)
                {
                    try
                    {
                        if (task.Path.StartsWith("cmd://"))
                        {
                            var cmd = task.Path.Replace("cmd://", "");
                            System.Diagnostics.Process.Start("cmd", $"/c {cmd}");
                            Dispatcher.Invoke(() => SetTaskStatus(task.Id, "✅ выполнено", "AccentGreen"));
                            processed.Add(task.Id);
                            freedPairs.Add(new KeyValuePair<long?, long>(null, 0)); // освобождённое неизвестно
                            continue;
                        }

                        var outcome = _cleaning.Clean(task.Id, task.Path, task.Permanent, token);
                        if (outcome.Cancelled)
                        {
                            // Обработанная часть уже зафиксирована честным статусом
                            if (outcome.Cleaned)
                            {
                                Dispatcher.Invoke(() => UpdateTaskCleanResult(task.Id, outcome));
                                freedPairs.Add(new KeyValuePair<long?, long>(
                                    beforeSizes.TryGetValue(task.Id, out var b) ? (long?)b : null,
                                    outcome.RemainingBytes));
                            }
                            cleanCancelled = true;
                            break;
                        }

                        // Итерация завершена — фиксируем любой честный исход (успех, отказ, ссылка)
                        processed.Add(task.Id);

                        if (!outcome.Cleaned)
                        {
                            // Путь сам оказался ссылкой (junction/symlink/OneDrive) — не молчим
                            if (outcome.SkippedLinks > 0)
                                Dispatcher.Invoke(() => SetTaskStatus(task.Id, "⚠️ путь — ссылка, очистка пропущена", "AccentAmber"));
                            continue;
                        }

                        freedPairs.Add(new KeyValuePair<long?, long>(
                            beforeSizes.TryGetValue(task.Id, out var before) ? (long?)before : null,
                            outcome.RemainingBytes));
                        Dispatcher.Invoke(() => UpdateTaskCleanResult(task.Id, outcome));
                    }
                    catch (Exception ex)
                    {
                        processed.Add(task.Id); // попытка была — статус ошибки не перезаписываем
                        Dispatcher.Invoke(() =>
                        {
                            MessageBox.Show($"Ошибка при очистке {task.Name}:\n{ex.Message}",
                                          "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                        });
                    }
                }

                if (cleanCancelled)
                {
                    // Повышенный работник мог быть уже запущен: дожидаемся и показываем фактический итог
                    if (elevatedProc != null)
                    {
                        elevatedProc.WaitForExit();
                        ProcessElevatedResults();
                    }
                    Dispatcher.Invoke(() => MarkTasksCancelled(processed));
                    try { File.Delete(jobsPath); File.Delete(jobsPath + ElevatedCleanRunner.ResultsSuffix); } catch { }
                    return;
                }

                if (elevated.Count == 0)
                    return;

                if (!elevationAccepted)
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (elevationFailure != null)
                            foreach (var task in elevated)
                                SetTaskStatus(task.Id, "⚠️ очистка не выполнена", "AccentAmber");
                        else
                            MarkTasksNeedElevation(elevated);
                    });
                    return;
                }

                elevatedProc.WaitForExit();
                ProcessElevatedResults();

                try { File.Delete(jobsPath); File.Delete(jobsPath + ElevatedCleanRunner.ResultsSuffix); } catch { }
            });

            CleanBtnText.Text = "🧹 ОЧИСТИТЬ";
            CleanBtn.IsEnabled = true;
            AnalyzeBtn.IsEnabled = true;
            _cleanRunning = false;
            _cleanCts?.Dispose();
            _cleanCts = null;

            if (!cleanCancelled)
            {
                _settings.LastCleanUtc = DateTime.UtcNow;
                SaveSettings();
            }
            MarkFreeableSize();

            // История: одна запись на сеанс с фактическим итогом (и для отменённого)
            _historyStore.Append(new CleanupHistoryEntry
            {
                TimeUtc = DateTime.UtcNow,
                Tasks = selected.Count,
                Processed = processed.Count,
                Cancelled = cleanCancelled,
                FreedBytes = HistoryStore.ComputeFreedBytes(freedPairs)
            });

            var summary = cleanCancelled
                ? $"⏹ Очистка отменена.\nЗавершено задач: {processed.Count} из {normal.Count + elevated.Count}. Результаты — в статусах задач."
                : (elevationAccepted
                    ? "✅ Очистка завершена!"
                    : (elevationFailure != null
                        ? "⚠️ Очистка завершена, но системные задачи не выполнены: не удалось запустить повышение прав."
                        : (elevated.Count > 0
                            ? "✅ Очистка завершена без системных задач — не подтверждены права администратора."
                            : "✅ Очистка завершена!")));
            MessageBox.Show(summary, "Готово", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>Незавершённые задачи после отмены — честная пометка «⏹ отменено». Только выбранные.</summary>
        private void MarkTasksCancelled(HashSet<int> processed)
        {
            foreach (var task in tasks.Where(t => t.IsChecked && !processed.Contains(t.Id)))
                SetTaskStatus(task.Id, "⏹ отменено", "TextSecondary");
        }

        private void UpdateTaskCleanResult(int taskId, TaskCleanResult outcome)
        {
            // Нечитаем весь путь и ничего не удалено: размер не трогаем — фактический не известен.
            if (outcome.Denied && outcome.FailedFiles == 0 && outcome.RemainingBytes == 0)
            {
                SetTaskStatus(taskId, "⚠️ очистка не выполнена (нужны права администратора)", "AccentAmber");
                return;
            }

            var task = tasks.FirstOrDefault(t => t.Id == taskId);
            if (task != null)
                task.SizeText = CleaningService.FormatSize(outcome.RemainingBytes);

            var linksSuffix = SkippedLinksSuffix(outcome.SkippedLinks);
            if (outcome.Cancelled)
            {
                // Отмена посреди очистки: удалённое посчитано, остаток виден
                SetTaskStatus(taskId, "⏹ очищено частично" + linksSuffix, "AccentAmber");
            }
            else if (outcome.FailedFiles > 0)
                SetTaskStatus(taskId, $"⚠️ очищено частично ({outcome.FailedFiles} не удалено){linksSuffix}", "AccentAmber");
            else if (outcome.Denied)
                SetTaskStatus(taskId, $"⚠️ очищено частично (нужны права администратора){linksSuffix}", "AccentAmber");
            else
                SetTaskStatus(taskId, "✅ Очищено" + linksSuffix, "AccentGreen");

            scanResults[taskId] = outcome.RemainingBytes;
            UpdateTotalSize();
        }

        /// <summary>Пометка «(N ссылок пропущено)» с русским согласованием (BRK-004).</summary>
        private static string SkippedLinksSuffix(int count)
        {
            if (count <= 0)
                return "";
            return $" ({count} {Plural(count, "ссылка", "ссылки", "ссылок")} {Plural(count, "пропущена", "пропущены", "пропущено")})";
        }

        /// <summary>Согласование числительного с существительным: 1 ссылка, 2 ссылки, 5 ссылок.</summary>
        internal static string Plural(int n, string one, string few, string many)
        {
            var mod100 = n % 100;
            if (mod100 >= 11 && mod100 <= 14)
                return many;
            var mod10 = n % 10;
            if (mod10 == 1)
                return one;
            if (mod10 >= 2 && mod10 <= 4)
                return few;
            return many;
        }

        private void MarkFreeableSize()
        {
            var freeable = tasks
                .Where(t => t.IsChecked && scanResults.ContainsKey(t.Id))
                .Sum(t => scanResults[t.Id]);
            _freeableLine = $"Можно освободить: {CleaningService.FormatSize(freeable)}";
            UpdateSystemStatus();
        }

        /// <summary>Токен темы по ключу (Foreground-присвоения в коде).</summary>
        private Brush ThemeBrush(string key)
        {
            return (Brush)FindResource(key);
        }

        private void SetTaskStatus(int taskId, string text, string statusColorKey)
        {
            var task = tasks.FirstOrDefault(t => t.Id == taskId);
            if (task != null)
            {
                task.StatusView = text;      // INPC → привязка StatusDisplay
                task.StatusColorKey = statusColorKey; // INPC → привязка Foreground (токен темы)
            }
        }

        private void MarkTasksNeedElevation(List<TaskItem> tasksToMark)
        {
            foreach (var task in tasksToMark)
                SetTaskStatus(task.Id, "требуются права администратора", "AccentAmber");
        }

        // ---------- Свои пути ----------

        private void AddFolderBtn_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Выберите папку для очистки"
            };
            if (dialog.ShowDialog(this) != true)
                return;

            var folder = dialog.FolderName;
            if (tasks.Any(t => string.Equals(Environment.ExpandEnvironmentVariables(t.Path), folder, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show("Эта папка уже есть в списке.", "Информация",
                              MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_cleaning.ClassifyDanger(folder))
            {
                var dangerConfirm = MessageBox.Show(
                    "⚠️ ВНИМАНИЕ: выбранный путь — системный или личный.\n" +
                    "Очистка может удалить важные файлы или нарушить работу Windows.\n\n" +
                    $"Путь: {folder}\n\n" +
                    "Добавить этот путь в список очистки?\n" +
                    "По умолчанию содержимое будет удаляться в корзину (переключается в меню строки).",
                    "Опасный путь", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (dangerConfirm != MessageBoxResult.Yes)
                    return;
            }

            var task = CreateCustomTask(folder, permanent: false);
            tasks.Add(task);
            _settings.CustomPaths.Add(new CustomPathSetting { Path = folder, Permanent = false });
            _settingsStore.Save(_settings);
            UpdateSelectedCount();
        }

        private void RemoveCustomTask(TaskItem task)
        {
            var confirm = MessageBox.Show(
                $"Убрать «{task.Name}» из списка очистки?\n\nСами файлы папки удалены не будут.",
                "Убрать свой путь", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes)
                return;

            tasks.Remove(task);
            SaveSettings();
            UpdateSelectedCount();
            UpdateTotalSize();
        }

        private void TogglePermanent(TaskItem task)
        {
            task.Permanent = !task.Permanent; // INPC обновляет пометку и меню
            SaveSettings();
        }

        // ---------- Обработчики шаблона строки задачи (v1.4 тикет 01) ----------

        private static TaskItem RowTask(object sender)
        {
            return ((System.Windows.FrameworkElement)sender).DataContext as TaskItem;
        }

        private void TaskRow_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (RowTask(sender) is TaskItem task)
                OpenPath(task.Path);
        }

        private void TaskRow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.Space)
            {
                if (RowTask(sender) is TaskItem task)
                    OpenPath(task.Path);
                e.Handled = true;
            }
        }

        private void TaskRow_GotKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
        {
            if (sender is Border border)
                border.BorderBrush = ThemeBrush("AccentBlue");
        }

        private void TaskRow_LostKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
        {
            if (sender is Border border)
                border.ClearValue(Border.BorderBrushProperty);
        }

        private void TaskCheck_Changed(object sender, RoutedEventArgs e)
        {
            // IsChecked уже обновлено привязкой TwoWay — пересчитываем сводки
            UpdateSelectedCount();
            UpdateTotalSize();
            MarkFreeableSize();
        }

        private void TaskPathText_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (RowTask(sender) is TaskItem task)
                OpenPath(task.Path);
        }

        private void RemoveCustom_Click(object sender, RoutedEventArgs e)
        {
            if (RowTask(sender) is TaskItem task)
                RemoveCustomTask(task);
        }

        private void PreviewCustom_Click(object sender, RoutedEventArgs e)
        {
            if (RowTask(sender) is TaskItem task)
                ShowDeletionPreview(task);
        }

        private void TogglePermanent_Click(object sender, RoutedEventArgs e)
        {
            if (RowTask(sender) is TaskItem task)
                TogglePermanent(task);
        }

        // ---------- Тема интерфейса (v1.4 тикет 04) ----------

        /// <summary>Подменяет словарь темы; вызывается до создания окна и по переключателю.</summary>
        internal static void ApplyThemeDictionary(string themeName)
        {
            // merged[0] — словарь темы (порядок задан в App.xaml; Controls.xaml идёт вторым)
            var source = new Uri($"Styles/{(themeName == "light" ? "LightTheme" : "DarkTheme")}.xaml", UriKind.Relative);
            var dictionary = new ResourceDictionary { Source = source };
            var merged = System.Windows.Application.Current.Resources.MergedDictionaries;
            if (merged.Count > 0)
                merged[0] = dictionary;
            else
                merged.Add(dictionary);
        }

        private void ThemeToggle_Click(object sender, RoutedEventArgs e)
        {
            _currentTheme = _currentTheme == "light" ? "dark" : "light";
            ApplyThemeDictionary(_currentTheme);

            _settings.Theme = _currentTheme;
            SaveSettings();

            // Перекрасить уже отрисованные статусы (кисти VM — по токенам)
            foreach (var task in tasks)
                task.NotifyStatusBrushChanged();
            if (ProgramsList.ItemsSource is List<ProgramRow> programRows)
                foreach (var row in programRows)
                    row.NotifyStatusBrushChanged();
            UpdateSystemStatus();

            ThemeToggleBtn.Content = _currentTheme == "light" ? "🌙" : "☀️";
        }

        // ---------- Секция «Программы» (v1.5 тикет 01) ----------

        /// <summary>
        /// Строка списка программ: Установленная программа или Зарегистрированная переносимая
        /// (v1.6 тикет 05) + статус действия с INPC (v1.5 тикет 02).
        /// </summary>
        public class ProgramRow : ObservableObject
        {
            public InstalledProgram Program { get; init; }

            /// <summary>Заполнен только для переносимой программы; null — установленная.</summary>
            public PortableProgram Portable { get; init; }
            public bool IsPortable => Portable != null;

            public string Name => IsPortable ? Portable.Name : Program.Name;

            /// <summary>Вторая строка: издатель у установленной, «без установщика» у переносимой.</summary>
            public string Subtitle
            {
                get
                {
                    if (IsPortable)
                        return "без установщика";
                    return string.IsNullOrEmpty(Program.Publisher) ? "—" : Program.Publisher;
                }
            }

            public string SizeText
            {
                get
                {
                    if (IsPortable)
                        return "";
                    return Program.EstimatedSizeBytes > 0 ? CleaningService.FormatSize(Program.EstimatedSizeBytes) : "—";
                }
            }

            public bool HasUninstaller => !IsPortable && Program.HasUninstaller;

            /// <summary>Пометка «деинсталлятор отсутствует» — только у установленных без деинсталлятора.</summary>
            public Visibility NoUninstallerMark => !IsPortable && !Program.HasUninstaller ? Visibility.Visible : Visibility.Collapsed;

            /// <summary>Пометка «переносимая» в строке.</summary>
            public Visibility PortableMark => IsPortable ? Visibility.Visible : Visibility.Collapsed;

            /// <summary>Кнопки установленной программы (деинсталляция) / переносимой (удаление, забыть).</summary>
            public Visibility InstalledActions => IsPortable ? Visibility.Collapsed : Visibility.Visible;
            public Visibility PortableActions => IsPortable ? Visibility.Visible : Visibility.Collapsed;

            private bool _folderMissing;
            /// <summary>Папка переносимой программы не найдена (удалена вручную, диск отключён).</summary>
            public bool FolderMissing
            {
                get { return _folderMissing; }
                set
                {
                    if (Set(ref _folderMissing, value))
                    {
                        RaisePropertyChanged(nameof(FolderMissingMark));
                        RaisePropertyChanged(nameof(FolderTooltip));
                        RaisePropertyChanged(nameof(CanRemove));
                    }
                }
            }
            public Visibility FolderMissingMark => IsPortable && _folderMissing ? Visibility.Visible : Visibility.Collapsed;

            /// <summary>Переносимую можно удалить, только пока её папка на месте.</summary>
            public bool CanRemove => IsPortable && !_folderMissing;

            public string FolderTooltip
            {
                get
                {
                    if (HasInstallFolder)
                        return InstallFolder;
                    return IsPortable ? "Папка не найдена — возможно, удалена вручную или отключён диск" : "Место установки неизвестно";
                }
            }

            /// <summary>
            /// Источник значка (путь exe/dll/ico); пустая строка — заглушка;
            /// null — ещё не разрешён (загрузчик разрешит в фоне).
            /// </summary>
            public string IconPath { get; set; }

            private System.Windows.Media.ImageSource _icon;
            /// <summary>Значок программы; null — ещё не загружен или его нет (тогда видна заглушка).</summary>
            public System.Windows.Media.ImageSource Icon
            {
                get { return _icon; }
                set { Set(ref _icon, value); }
            }

            private string _installFolder;
            /// <summary>
            /// Место хранения программы (v1.6 тикет 03): null — ещё не разрешено (в фоне),
            /// пустая строка — место установки неизвестно.
            /// </summary>
            public string InstallFolder
            {
                get { return _installFolder; }
                set
                {
                    if (Set(ref _installFolder, value))
                    {
                        RaisePropertyChanged(nameof(HasInstallFolder));
                        RaisePropertyChanged(nameof(FolderTooltip));
                    }
                }
            }
            public bool HasInstallFolder => !string.IsNullOrEmpty(InstallFolder);

            private string _statusText = "";
            public string StatusText
            {
                get { return _statusText; }
                set { Set(ref _statusText, value); }
            }

            private string _statusColorKey = "TextSecondary";
            public string StatusColorKey
            {
                get { return _statusColorKey; }
                set
                {
                    if (Set(ref _statusColorKey, value))
                        RaisePropertyChanged(nameof(StatusBrush));
                }
            }

            public System.Windows.Media.Brush StatusBrush
            {
                get
                {
                    var brush = System.Windows.Application.Current?.TryFindResource(_statusColorKey) as System.Windows.Media.Brush;
                    if (brush != null)
                        return brush;
                    var fallback = _statusColorKey == "AccentAmber" ? "#f59e0b" : _statusColorKey == "AccentGreen" ? "#2ab674" : "#8a94a6";
                    return new System.Windows.Media.SolidColorBrush(
                        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(fallback));
                }
            }

            public void NotifyStatusBrushChanged()
            {
                RaisePropertyChanged(nameof(StatusBrush));
            }
        }

        private void NavCleaning_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            SetSection("cleaning");
        }

        private void NavPrograms_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            SetSection("programs");
        }

        private void SetSection(string section)
        {
            if (_currentSection == section)
                return;
            _currentSection = section;

            CleaningSection.Visibility = section == "cleaning" ? Visibility.Visible : Visibility.Collapsed;
            ProgramsSection.Visibility = section == "programs" ? Visibility.Visible : Visibility.Collapsed;

            SetNavSelection(NavCleaning, section == "cleaning");
            SetNavSelection(NavPrograms, section == "programs");

            if (section == "programs")
                RefreshProgramsList();
        }

        /// <summary>
        /// Выделение пункта навигации. Выбранный пункт связывается с ресурсом темы, а не
        /// с конкретной кистью: кисть прежней темы оставалась на пункте после переключения
        /// темы — тёмный фон под уже тёмным текстом.
        /// </summary>
        private static void SetNavSelection(System.Windows.Controls.Border nav, bool selected)
        {
            if (selected)
            {
                nav.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "BgAccentPanel");
                nav.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "AccentBlue");
            }
            else
            {
                nav.Background = Brushes.Transparent;
                nav.BorderBrush = Brushes.Transparent;
            }
        }

        private void ProgramsRefresh_Click(object sender, RoutedEventArgs e)
        {
            RefreshProgramsList();
        }

        private void ProgramsSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            ProgramsSearchPlaceholder.Visibility = string.IsNullOrEmpty(ProgramsSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            ApplyProgramsFilter();
        }

        private void RefreshProgramsList()
        {
            try
            {
                _allPrograms = _uninstallService.ListInstalledPrograms()
                    .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _portablePrograms = _portableStore.Load();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось прочитать список программ:\n{ex.Message}", "Ошибка",
                              MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            // «Обновить» читает диск заново: исчезнувшая после прошлого списка папка
            // не должна оставаться «открытой» по устаревшему кэшу
            lock (_iconPathLock)
            {
                _iconPathCache.Clear();
                _installFolderCache.Clear();
            }
            ApplyProgramsFilter();
        }

        private void ApplyProgramsFilter()
        {
            var filter = (ProgramsSearch.Text ?? "").Trim();

            bool Matches(string name, string publisher)
                => filter.Length == 0
                   || name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                   || publisher.Contains(filter, StringComparison.OrdinalIgnoreCase);

            // Установленные и переносимые — в одном списке, по имени
            var rows = _allPrograms
                .Where(p => Matches(p.Name, p.Publisher))
                .Select(p => new ProgramRow { Program = p })
                .Concat(_portablePrograms
                    .Where(p => Matches(p.Name, p.FolderPath))
                    .Select(p => new ProgramRow { Portable = p }))
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            ProgramsList.ItemsSource = rows;
            StartIconLoading(rows);
        }

        // ---------- Зарегистрированные переносимые программы (v1.6 тикет 05) ----------

        private void ProgramsAdd_Click(object sender, RoutedEventArgs e)
        {
            ProgramsAddMenu.PlacementTarget = ProgramsAdd;
            ProgramsAddMenu.IsOpen = true;
        }

        private void PortableAddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Выберите папку переносимой программы",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyComputer)
            };
            if (dialog.ShowDialog(this) == true)
                _ = RegisterPortableAsync(dialog.FolderName, exePath: "");
        }

        private void PortableAddExe_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Выберите исполняемый файл переносимой программы",
                Filter = "Программы (*.exe)|*.exe",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyComputer)
            };
            if (dialog.ShowDialog(this) == true)
                _ = RegisterPortableAsync(dialog.FileName, exePath: dialog.FileName);
        }

        // Файл записей переносимых программ не читается или недоступен для записи
        private const string StoreWriteFailed = "Не удалось изменить список переносимых программ: файл записей повреждён или недоступен.";

        /// <summary>
        /// Регистрация переносимой программы: допуск папки (с объяснением отказа) → имя → запись.
        /// Проверка допуска идёт в фоне: собирает папки всех известных программ с диска.
        /// Повторное добавление уже зарегистрированной папки — способ переименовать запись.
        /// </summary>
        private async System.Threading.Tasks.Task RegisterPortableAsync(string path, string exePath)
        {
            try
            {
                var installed = _allPrograms;
                var portables = _portablePrograms;
                var pickedFolder = exePath.Length > 0 ? System.IO.Path.GetDirectoryName(exePath) : path;

                var checkedFolder = await System.Threading.Tasks.Task.Run(() =>
                {
                    // Своя запись — не «другая программа»: иначе папку нельзя добавить повторно
                    var existing = portables.FirstOrDefault(p => FolderPath.Same(p.FolderPath, pickedFolder));
                    var known = installed
                        .Select(p => _uninstallService.ResolveInstallFolder(p))
                        .Where(f => f.Length > 0)
                        .Concat(portables.Where(p => p != existing).Select(p => p.FolderPath));
                    return (Admission: _uninstallService.CheckPortableFolder(path, known), Existing: existing);
                });

                if (!checkedFolder.Admission.Allowed)
                {
                    MessageBox.Show(
                        "Эта папка не подходит для переносимой программы.\n\n" + checkedFolder.Admission.Reason,
                        "Добавление программы", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // Имя берётся из папки (для уже зарегистрированной — её текущее имя)
                var suggestedName = checkedFolder.Existing != null
                    ? checkedFolder.Existing.Name
                    : System.IO.Path.GetFileName(checkedFolder.Admission.Folder);
                var nameDialog = new PortableNameDialog(checkedFolder.Admission.Folder, suggestedName) { Owner = this };
                if (nameDialog.ShowDialog() != true)
                    return;

                var saved = _portableStore.Add(new PortableProgram
                {
                    Name = nameDialog.ProgramName,
                    FolderPath = checkedFolder.Admission.Folder,
                    ExePath = exePath
                });
                if (!saved)
                {
                    MessageBox.Show(StoreWriteFailed, "Добавление программы", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                RefreshProgramsList();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось добавить программу:\n{ex.Message}", "Добавление программы",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void PortableForget_Click(object sender, RoutedEventArgs e)
        {
            if (((System.Windows.FrameworkElement)sender).DataContext is not ProgramRow row || !row.IsPortable)
                return;
            var confirm = MessageBox.Show(
                $"Убрать «{row.Name}» из списка?\n\nПапка на диске не трогается.",
                "Забыть программу", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes)
                return;

            if (!_portableStore.Forget(row.Portable.FolderPath))
                MessageBox.Show(StoreWriteFailed, "Забыть программу", MessageBoxButton.OK, MessageBoxImage.Error);
            RefreshProgramsList();
        }

        // ---------- Удаление переносимой программы (v1.6 тикет 06) ----------

        private bool _portableRemoveRunning;

        /// <summary>
        /// Полный список содержимого → корзина (или явное «насовсем») → если папка фактически
        /// исчезла, скан Остатков; иначе «программа ещё не удалена», запись сохраняется.
        /// </summary>
        private async void PortableRemove_Click(object sender, RoutedEventArgs e)
        {
            if (_portableRemoveRunning)
                return;
            if (((System.Windows.FrameworkElement)sender).DataContext is not ProgramRow row || !row.IsPortable)
                return;
            var portable = row.Portable;

            if (row.FolderMissing)
            {
                MessageBox.Show("Папка программы не найдена — удалять нечего.\nЗапись можно убрать кнопкой «Забыть».",
                    "Удаление программы", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _portableRemoveRunning = true;
            try
            {
                row.StatusText = "готовим список того, что будет удалено…";
                row.StatusColorKey = "TextSecondary";

                DeletionPreview preview;
                try
                {
                    // Папка может быть большой — полный список собирается в фоне
                    preview = await System.Threading.Tasks.Task.Run(() => _cleaning.EnumerateDeletions(portable.FolderPath, int.MaxValue));
                }
                catch (Exception ex)
                {
                    row.StatusText = "⚠️ не удалось прочитать папку";
                    row.StatusColorKey = "AccentAmber";
                    MessageBox.Show($"Не удалось прочитать содержимое папки:\n{ex.Message}", "Ошибка",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (preview.Failed)
                {
                    row.StatusText = "⚠️ папка недоступна";
                    row.StatusColorKey = "AccentAmber";
                    MessageBox.Show("Папка недоступна — удаление отменено.", "Удаление программы",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var dialog = new PortableRemoveDialog(portable.Name, portable.FolderPath, preview) { Owner = this };
                if (dialog.ShowDialog() != true)
                {
                    row.StatusText = "";
                    return;
                }
                var permanent = dialog.Choice == PortableRemoveChoice.Permanent;

                row.StatusText = permanent ? "удаление насовсем…" : "удаление в корзину…";
                UninstallService.PortableRemovalResult result;
                try
                {
                    var protectedNames = _portablePrograms.Select(p => p.Name).ToList();
                    result = await System.Threading.Tasks.Task.Run(() => _uninstallService.RemovePortableProgram(portable, permanent, protectedNames));
                }
                catch (Exception ex)
                {
                    row.StatusText = "⚠️ ошибка удаления";
                    row.StatusColorKey = "AccentAmber";
                    MessageBox.Show($"Ошибка удаления:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (!result.Removed)
                {
                    // Красная линия (Q9): папка на месте — остатки не предлагаются, запись остаётся.
                    // Называем факт (сколько осталось), а причину — как вероятную
                    var left = result.RemainingEntries;
                    row.StatusText = left > 0 ? $"⚠️ удалить не удалось — осталось записей: {left}" : "⚠️ папку удалить не удалось";
                    row.StatusColorKey = "AccentAmber";
                    MessageBox.Show(
                        (left > 0
                            ? $"Программа ещё не удалена: удалить не удалось — в папке осталось записей: {left}.\n"
                            : "Программа ещё не удалена: папку удалить не удалось.\n") +
                        "Обычно так бывает, когда файлы или папка открыты запущенной программой — закройте её и повторите попытку.\n\n" +
                        "Остатки не предлагаются, пока папка на месте.",
                        "Удаление программы", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // Запись убирается только после фактического удаления
                if (!_portableStore.Forget(portable.FolderPath))
                    MessageBox.Show("Программа удалена, но запись о ней осталась в списке.\n" + StoreWriteFailed,
                        "Удаление программы", MessageBoxButton.OK, MessageBoxImage.Warning);

                _historyStore.Append(new CleanupHistoryEntry
                {
                    TimeUtc = DateTime.UtcNow,
                    Type = "uninstall",
                    ProgramName = portable.Name + " (переносимая)",
                    Tasks = 1,
                    Processed = 1,
                    Cancelled = false,
                    FreedBytes = permanent ? preview.TotalBytes : null
                });

                RefreshProgramsList();
                MessageBox.Show(permanent
                        ? "✅ Программа удалена насовсем."
                        : "✅ Программа удалена в корзину.",
                    "Удаление программы", MessageBoxButton.OK, MessageBoxImage.Information);

                // Остатки уже найдены при удалении — повторного скана не нужно
                RenderLeftovers(new InstalledProgram { Name = portable.Name }, result.Leftovers);
            }
            finally
            {
                _portableRemoveRunning = false;
            }
        }

        // ---------- Значки программ (v1.6 тикет 02) ----------

        // Значки извлекаются в фоне, по одному: список не тормозит; повторный поиск
        // по списку берёт значки из кэша. Пересборка списка отменяет предыдущую загрузку.
        private System.Threading.CancellationTokenSource _iconLoadCts;

        // Источник значка по ключу записи программы: разрешение ходит на диск, поэтому
        // делается один раз на программу, а не на каждую строку при каждом поиске
        private readonly Dictionary<string, string> _iconPathCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _installFolderCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _iconPathLock = new object();

        private void StartIconLoading(List<ProgramRow> rows)
        {
            _iconLoadCts?.Cancel();
            var cts = new System.Threading.CancellationTokenSource();
            _iconLoadCts = cts;

            System.Threading.Tasks.Task.Run(() =>
            {
                foreach (var row in rows)
                {
                    if (cts.IsCancellationRequested)
                        return;

                    string iconPath;
                    string installFolder;
                    if (row.IsPortable)
                    {
                        // Переносимая: значок из её exe, место хранения — сама запись
                        // (без кэша: обращение одно, а папка могла исчезнуть)
                        iconPath = _uninstallService.ResolveIconSource(row.Portable);
                        installFolder = _uninstallService.ResolveInstallFolder(row.Portable);
                    }
                    else
                    {
                        // Разрешение ходит на диск — в фоне и один раз на программу (кэш)
                        iconPath = ResolveIconPathCached(row.Program);
                        installFolder = ResolveInstallFolderCached(row.Program);
                    }

                    // Извлечение само берёт значок из кэша, если он уже загружался
                    var icon = ProgramIconExtractor.Extract(iconPath);
                    if (icon != null)
                        ShowIcon(row, icon, cts);

                    var folder = installFolder;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (cts.IsCancellationRequested)
                            return;
                        row.InstallFolder = folder;
                        row.FolderMissing = row.IsPortable && folder.Length == 0;
                    }), System.Windows.Threading.DispatcherPriority.Background);
                }
            });
        }

        private string ResolveInstallFolderCached(InstalledProgram program)
        {
            var key = program?.RegistryKeyPath ?? "";
            lock (_iconPathLock)
            {
                if (_installFolderCache.TryGetValue(key, out var known))
                    return known;
            }
            var resolved = program == null ? "" : _uninstallService.ResolveInstallFolder(program);
            lock (_iconPathLock)
            {
                _installFolderCache[key] = resolved;
            }
            return resolved;
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (((System.Windows.FrameworkElement)sender).DataContext is not ProgramRow row || string.IsNullOrEmpty(row.InstallFolder))
                return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(row.InstallFolder) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось открыть папку:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string ResolveIconPathCached(InstalledProgram program)
        {
            var key = program?.RegistryKeyPath ?? "";
            lock (_iconPathLock)
            {
                if (_iconPathCache.TryGetValue(key, out var known))
                    return known;
            }
            var resolved = program == null ? "" : _uninstallService.ResolveIconSource(program);
            lock (_iconPathLock)
            {
                _iconPathCache[key] = resolved;
            }
            return resolved;
        }

        private void ShowIcon(ProgramRow row, System.Windows.Media.ImageSource icon, System.Threading.CancellationTokenSource cts)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!cts.IsCancellationRequested)
                    row.Icon = icon;
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        // ---------- Деинсталляция (v1.5 тикет 02) ----------

        private enum DeinstallChoice { Wait, Done, Cancel }

        private bool _deinstallRunning;

        private async void Deinstall_Click(object sender, RoutedEventArgs e)
        {
            if (_deinstallRunning)
            {
                MessageBox.Show("Деинсталляция уже выполняется — дождитесь завершения.", "Деинсталляция",
                              MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (((System.Windows.FrameworkElement)sender).DataContext is not ProgramRow row)
                return;
            var program = row.Program;
            if (!program.HasUninstaller)
                return;

            _deinstallRunning = true;
            row.StatusText = "деинсталляция выполняется…";
            row.StatusColorKey = "TextSecondary";

            Process proc = null;
            try
            {
                proc = _uninstallService.LaunchUninstaller(program.UninstallString);
            }
            catch (Exception ex)
            {
                proc = null;
                MessageBox.Show($"Не удалось запустить деинсталлятор:\n{ex.Message}", "Ошибка",
                              MessageBoxButton.OK, MessageBoxImage.Error);
            }

            if (proc == null)
            {
                row.StatusText = "⚠️ не удалось запустить деинсталлятор";
                row.StatusColorKey = "AccentAmber";
                _deinstallRunning = false;
                return;
            }

            bool completed;
            try
            {
                completed = await System.Threading.Tasks.Task.Run(() => WaitDeinstallation(program, proc));
            }
            catch (Exception ex)
            {
                row.StatusText = "⚠️ ошибка ожидания деинсталляции";
                row.StatusColorKey = "AccentAmber";
                _deinstallRunning = false;
                MessageBox.Show($"Ошибка ожидания деинсталляции:\n{ex.Message}", "Ошибка",
                              MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            row.StatusText = completed ? "деинсталляция завершена" : "⚠️ деинсталляция не завершена";
            row.StatusColorKey = completed ? "AccentGreen" : "AccentAmber";
            _deinstallRunning = false;

            _historyStore.Append(new CleanupHistoryEntry
            {
                TimeUtc = DateTime.UtcNow,
                Type = "uninstall",
                ProgramName = program.Name,
                Tasks = 1,
                Processed = 1,
                Cancelled = !completed,
                FreedBytes = null
            });

            if (!completed)
            {
                MessageBox.Show("⚠️ Деинсталляция не завершена — остатки не предлагаются.",
                    "Деинсталляция", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            MessageBox.Show($"✅ Деинсталляция «{program.Name}» завершена. Ищем остатки…",
                "Деинсталляция", MessageBoxButton.OK, MessageBoxImage.Information);

            await ShowLeftovers(program);
        }

        // ---------- Остатки (v1.5 тикет 03; уровни уверенности — v1.6 тикет 04) ----------

        /// <summary>
        /// Строка списка файлов-остатков: галочка выбора (INPC) и уровень уверенности.
        /// «Точно» отмечается при показе, «Похоже» — нет (ADR-0006).
        /// </summary>
        public class LeftoverFileRow : ObservableObject
        {
            public string Path { get; init; }
            public string SizeText { get; init; }
            public bool IsSimilar { get; init; }
            public Visibility SimilarMark => IsSimilar ? Visibility.Visible : Visibility.Collapsed;

            private bool _isSelected;
            public bool IsSelected
            {
                get { return _isSelected; }
                set
                {
                    if (Set(ref _isSelected, value))
                        SelectionChanged?.Invoke(this);
                }
            }

            public event Action<LeftoverFileRow> SelectionChanged;
        }

        /// <summary>Все строки файлов-остатков, показанные в панели (оба уровня).</summary>
        private List<LeftoverFileRow> CurrentLeftoverRows()
        {
            var rows = new List<LeftoverFileRow>();
            if (LeftoverFiles.ItemsSource is List<LeftoverFileRow> exact)
                rows.AddRange(exact);
            if (LeftoverSimilarFiles.ItemsSource is List<LeftoverFileRow> similar)
                rows.AddRange(similar);
            return rows;
        }

        /// <summary>Кнопки удаления файлов — только когда отмечен хотя бы один остаток; в подписи — количество.</summary>
        private void UpdateLeftoverFileButtons()
        {
            var selected = CurrentLeftoverRows().Count(r => r.IsSelected);
            LeftoverFileButtons.Visibility = selected > 0 ? Visibility.Visible : Visibility.Collapsed;
            LeftoverRecycleBtn.Content = selected > 1 ? $"Удалить в корзину ({selected})" : "Удалить в корзину";
            LeftoverPermanentBtn.Content = selected > 1 ? $"Удалить насовсем ({selected})" : "Удалить насовсем";
        }

        /// <summary>Строка списка ключей-остатков.</summary>
        public class LeftoverKeyRow
        {
            public string Path { get; init; }
        }

        /// <summary>Скан остатков в фоне и показ панели; возврат отчёта — для честного статуса удаления.</summary>
        private async System.Threading.Tasks.Task<UninstallService.LeftoverReport> ShowLeftovers(InstalledProgram program)
        {
            // Скан может пройти по крупным папкам — в фоне (паттерн TIC-04)
            var report = await System.Threading.Tasks.Task.Run(() =>
                _uninstallService.FindLeftovers(program, _portablePrograms.Select(p => p.Name)));
            return RenderLeftovers(program, report);
        }

        /// <summary>Показ панели по готовому отчёту скана — без повторного скана.</summary>
        private UninstallService.LeftoverReport RenderLeftovers(InstalledProgram program, UninstallService.LeftoverReport report)
        {
            _leftoverProgram = program;
            _leftoverReport = report;

            var rows = report.Files.Select(f => new LeftoverFileRow
            {
                Path = f.Path,
                SizeText = CleaningService.FormatSize(f.SizeBytes),
                IsSimilar = f.Confidence == UninstallService.LeftoverConfidence.Similar,
                IsSelected = f.Confidence == UninstallService.LeftoverConfidence.Exact
            }).ToList();
            foreach (var row in rows)
                row.SelectionChanged += _ => UpdateLeftoverFileButtons();

            var exactRows = rows.Where(r => !r.IsSimilar).ToList();
            var similarRows = rows.Where(r => r.IsSimilar).ToList();

            LeftoverTitle.Text = $"Остатки: {program.Name}";
            LeftoverFiles.ItemsSource = exactRows;
            LeftoverSimilarFiles.ItemsSource = similarRows;
            LeftoverKeys.ItemsSource = report.RegistryKeys.Select(k => new LeftoverKeyRow { Path = k.Path }).ToList();

            var nothingFound = rows.Count == 0 && report.RegistryKeys.Count == 0;
            LeftoverEmpty.Visibility = nothingFound ? Visibility.Visible : Visibility.Collapsed;
            // Пустой результат перечисляет, где искали (v1.6 тикет 01)
            LeftoverSearched.Text = "Проверено: " + string.Join("; ", report.SearchedLocations);
            LeftoverSearched.Visibility = nothingFound ? Visibility.Visible : Visibility.Collapsed;

            LeftoverFilesHeader.Text = $"Файлы — точно ({exactRows.Count}):";
            LeftoverFilesHeader.Visibility = exactRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            LeftoverSimilarHeader.Text = $"Похожие ({similarRows.Count}) — не отмечены. Отметьте только то, что действительно принадлежит программе:";
            LeftoverSimilarHeader.Visibility = similarRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            LeftoverKeysHeader.Visibility = report.RegistryKeys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            UpdateLeftoverFileButtons();
            LeftoverPanel.Visibility = Visibility.Visible;
            return report;
        }

        // ---------- Удаление остатков-файлов (v1.5 тикет 04) ----------

        private InstalledProgram _leftoverProgram;
        private UninstallService.LeftoverReport _leftoverReport;

        private async void LeftoverDeleteRecycle_Click(object sender, RoutedEventArgs e)
        {
            await DeleteLeftovers(permanent: false);
        }

        private async void LeftoverDeletePermanent_Click(object sender, RoutedEventArgs e)
        {
            await DeleteLeftovers(permanent: true);
        }

        private async System.Threading.Tasks.Task DeleteLeftovers(bool permanent)
        {
            if (_leftoverProgram == null)
                return;
            // Удаляются только отмеченные строки: «Точно» — по умолчанию, «Похоже» — после ручной галочки
            var files = CurrentLeftoverRows()
                .Where(r => r.IsSelected)
                .Select(r => r.Path)
                .ToList();
            if (files.Count == 0)
                return;

            var confirm = MessageBox.Show(
                permanent
                    ? $"Удалить отмеченные остатки «{_leftoverProgram.Name}» ({files.Count}) НАСОВСЕМ?\nФайлы будут стёрты без возможности восстановления."
                    : $"Удалить отмеченные остатки «{_leftoverProgram.Name}» ({files.Count}) в корзину?\nИх можно будет восстановить.",
                "Удаление остатков", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes)
                return;

            await System.Threading.Tasks.Task.Run(() =>
            {
                foreach (var path in files)
                    _uninstallService.DeleteLeftoverFiles(path, permanent);
            });

            // Честный итог: перескан показывает, какие из отмеченных остались (занятые файлы);
            // неотмеченные «похожие» в счёт неудачи не попадают
            var after = await ShowLeftovers(_leftoverProgram);
            var stillThere = after.Files
                .Select(f => f.Path)
                .Intersect(files, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _historyStore.Append(new CleanupHistoryEntry
            {
                TimeUtc = DateTime.UtcNow,
                Type = "uninstall",
                ProgramName = _leftoverProgram.Name + " — остатки",
                Tasks = files.Count,
                Processed = files.Count - stillThere.Count,
                Cancelled = false,
                FreedBytes = null
            });

            var unmarked = after.Files.Count - stillThere.Count;
            // Факт — сколько осталось; причина (занятые файлы) — только как вероятная
            var summary = stillThere.Count == 0
                ? "✅ Отмеченные остатки удалены."
                : $"⚠️ Удалено частично — {stillThere.Count} из {files.Count} осталось на месте (обычно файлы открыты другой программой):\n{string.Join("\n", stillThere)}";
            if (unmarked > 0)
                summary += $"\n\nВ списке остались неотмеченные записи: {unmarked}.";

            MessageBox.Show(summary, "Удаление остатков", MessageBoxButton.OK,
                stillThere.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        // ---------- Удаление ключей реестра-остатков (v1.5 тикет 05) ----------

        private async void LeftoverDeleteKeys_Click(object sender, RoutedEventArgs e)
        {
            if (_leftoverProgram == null || _leftoverReport == null || _leftoverReport.RegistryKeys.Count == 0)
                return;

            var confirm = MessageBox.Show(
                $"Удалить ключи реестра программы «{_leftoverProgram.Name}»?\n\n" +
                "Ключи HKCU удалятся сразу; для ключей HKLM потребуется подтверждение прав администратора.",
                "Удаление ключей реестра", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes)
                return;

            var keys = _leftoverReport.RegistryKeys.Select(k => k.Path).ToList();
            var remaining = await System.Threading.Tasks.Task.Run(() => _uninstallService.DeleteRegistryKeys(keys));

            var after = await ShowLeftovers(_leftoverProgram); // перескан — фактический итог

            _historyStore.Append(new CleanupHistoryEntry
            {
                TimeUtc = DateTime.UtcNow,
                Type = "uninstall",
                ProgramName = _leftoverProgram.Name + " — ключи реестра",
                Tasks = keys.Count,
                Processed = keys.Count - after.RegistryKeys.Count,
                Cancelled = false,
                FreedBytes = null
            });

            MessageBox.Show(remaining.Count == 0
                    ? "✅ Ключи реестра удалены."
                    : $"⚠️ Не удалось удалить ключи:\n{string.Join("\n", remaining)}",
                "Удаление ключей реестра", MessageBoxButton.OK,
                remaining.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        /// <summary>Dry-run «Показать, что будет удалено» для папки остатка (механика v1.2).</summary>
        private async void LeftoverPreview_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // DataContext шаблона — LeftoverFileRow (не строка пути)
            if (((System.Windows.FrameworkElement)sender).DataContext is not LeftoverFileRow row)
                return;
            var path = row.Path;
            if (string.IsNullOrEmpty(path))
                return;

            var preview = await System.Threading.Tasks.Task.Run(() => _cleaning.EnumerateDeletions(path));
            if (preview.Failed)
            {
                MessageBox.Show("Папка недоступна", "Показать, что будет удалено",
                              MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var lines = new System.Text.StringBuilder();
            foreach (var entry in preview.Entries)
            {
                lines.AppendLine(entry.IsLink
                    ? $"{entry.Path}  — ссылка (пропускается)"
                    : $"{CleaningService.FormatSize(entry.Size).PadLeft(10)}  {entry.Path}");
            }
            var listText = preview.Entries.Count == 0
                ? "Папка пуста — удалять нечего."
                : lines.ToString().TrimEnd();

            ShowInfoDialog($"Что будет удалено — {path}", listText,
                $"Всего {preview.TotalEntries} {Plural(preview.TotalEntries, "запись", "записи", "записей")}, {CleaningService.FormatSize(preview.TotalBytes)}");
        }

        /// <summary>
        /// Ожидание завершения деинсталляции (фон): выход процесса + исчезновение записи из
        /// реестра (ADR-0004). Запись осталась — вопрос пользователю (ребут/вендорская особенность).
        /// </summary>
        private bool WaitDeinstallation(InstalledProgram program, Process proc)
        {
            proc?.WaitForExit();

            for (int poll = 0; poll < 3; poll++)
            {
                if (_uninstallService.IsProgramGone(program))
                    return true;
                Thread.Sleep(2000);
            }

            while (true)
            {
                var choice = Dispatcher.Invoke(() => AskDeinstallationChoice(program.Name));
                if (choice == DeinstallChoice.Cancel)
                    return false;
                if (choice == DeinstallChoice.Done)
                    return true;

                if (proc != null && !proc.HasExited)
                    proc.WaitForExit();
                for (int poll = 0; poll < 10; poll++)
                {
                    if (_uninstallService.IsProgramGone(program))
                        return true;
                    Thread.Sleep(2000);
                }
            }
        }

        private DeinstallChoice AskDeinstallationChoice(string name)
        {
            var result = MessageBox.Show(
                $"Деинсталлятор «{name}» завершился, но запись программы всё ещё в реестре.\n\n" +
                "Это бывает, когда деинсталлятор требует перезагрузку.\n\n" +
                "Да — продолжить ожидание\nНет — считать деинсталляцию завершённой\nОтмена — прекратить",
                "Деинсталляция", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            return result switch
            {
                MessageBoxResult.Yes => DeinstallChoice.Wait,
                MessageBoxResult.No => DeinstallChoice.Done,
                _ => DeinstallChoice.Cancel
            };
        }

        private void MaximizeWindow_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }

        private void CloseWindow_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        // ---------- Максимизация без выхода за панель задач (WindowStyle=None + WindowChrome) ----------

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(WndProc);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_GETMINMAXINFO = 0x0024;
            if (msg == WM_GETMINMAXINFO)
            {
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                var work = SystemParameters.WorkArea;
                double scale = GetDpiForWindow(hwnd) / 96.0;

                mmi.ptMaxSize.X = (int)(work.Width * scale);
                mmi.ptMaxSize.Y = (int)(work.Height * scale);
                mmi.ptMaxPosition.X = (int)(work.Left * scale);
                mmi.ptMaxPosition.Y = (int)(work.Top * scale);

                Marshal.StructureToPtr(mmi, lParam, true);
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            // В развёрнутом виде убираем скругления и отступы — контент к краям экрана
            if (WindowState == WindowState.Maximized)
            {
                RootBorder.CornerRadius = new CornerRadius(0);
                TitleBarBorder.CornerRadius = new CornerRadius(0);
            }
            else
            {
                RootBorder.CornerRadius = new CornerRadius(20);
                TitleBarBorder.CornerRadius = new CornerRadius(20, 20, 0, 0);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);
    }

    /// <summary>Базовый INPC для ViewModel строк (TaskItem, ProgramRow).</summary>
    public abstract class ObservableObject : System.ComponentModel.INotifyPropertyChanged
    {
        protected bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string propertyName = null)
        {
            if (System.Collections.Generic.EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
            return true;
        }

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        protected void RaisePropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
        }
    }

    /// <summary>
    /// ViewModel строки задачи (v1.4 тикет 01): привязки в DataTemplate вместо
    /// процедурного рендера и Tag-lookup. Статические поля (Name, Path, …)
    /// привязываются один раз; динамические (размер, статус) — с INPC.
    /// VM не держит ссылок на экземпляры сервисов и UI; классификацию
    /// псевдопутей делает статическими хелперами CleaningService.
    /// </summary>
    public class TaskItem : ObservableObject
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>Path-геометрия векторной иконки (v1.4 тикет 03).</summary>
        public string GeometryData { get; set; }
        public string IconColor { get; set; } = "#3164fa";

        private System.Windows.Media.Geometry _iconGeometry;
        /// <summary>Разобранная геометрия иконки для привязки Path.Data (ленивая, кэшируется).</summary>
        public System.Windows.Media.Geometry IconGeometry
        {
            get
            {
                if (_iconGeometry == null && !string.IsNullOrEmpty(GeometryData))
                    _iconGeometry = System.Windows.Media.Geometry.Parse(GeometryData);
                return _iconGeometry;
            }
        }
        public string Status { get; set; } = "";
        public bool IsReady { get; set; }
        public bool IsCustom { get; set; }

        // ---------- Динамические свойства (INPC) ----------

        private string _sizeText = "0 МБ";
        public string SizeText
        {
            get { return _sizeText; }
            set { Set(ref _sizeText, value); }
        }

        private bool _isChecked;
        public bool IsChecked
        {
            get { return _isChecked; }
            set { Set(ref _isChecked, value); }
        }

        private bool _permanent;
        public bool Permanent
        {
            get { return _permanent; }
            set
            {
                if (Set(ref _permanent, value))
                    RaisePropertyChanged(nameof(ShowPermanentMark));
            }
        }

        private string _statusView;
        public string StatusView
        {
            get { return _statusView; }
            set
            {
                if (Set(ref _statusView, value))
                    Set(ref _statusDisplay, StatusView ?? Status, nameof(StatusDisplay));
            }
        }

        private string _statusDisplay;
        public string StatusDisplay => _statusDisplay ?? Status;

        private string _statusColorKey = "AccentGreen";
        /// <summary>Ключ токена темы статуса; кисть пересчитывается при смене темы.</summary>
        public string StatusColorKey
        {
            get { return _statusColorKey; }
            set
            {
                if (Set(ref _statusColorKey, value))
                    RaisePropertyChanged(nameof(StatusBrush));
            }
        }

        public System.Windows.Media.Brush StatusBrush
        {
            get
            {
                // Явный статус — по ключу токена; до первого статуса — стартовая эвристика
                var key = _statusView != null
                    ? _statusColorKey
                    : (IsReady ? "AccentGreen" : (Status == "ожидает анализа" ? "TextSecondary" : "AccentGreen"));
                var brush = System.Windows.Application.Current?.TryFindResource(key) as System.Windows.Media.Brush;
                if (brush != null)
                    return brush;
                var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                    key == "AccentAmber" ? "#f59e0b" : key == "TextSecondary" ? "#8a94a6" : "#2ab674");
                return new System.Windows.Media.SolidColorBrush(color);
            }
        }

        /// <summary>Перекрасить статус после смены темы (v1.4 тикет 04).</summary>
        public void NotifyStatusBrushChanged()
        {
            RaisePropertyChanged(nameof(StatusBrush));
        }

        public bool ShowPermanentMark => IsCustom && _permanent;

        /// <summary>Род строки пути: cmd, recycle, browser, dir (задаётся при создании задачи).</summary>
        public string PathKind { get; set; } = "dir";

        /// <summary>Строка пути в строке задачи: псевдопути — дружелюбный текст.</summary>
        public string PathDisplay
        {
            get
            {
                switch (PathKind)
                {
                    case "cmd":
                        return "⚙️ " + Path.Substring(5);
                    case "recycle":
                        return "🗑️ Корзина Windows";
                    case "browser":
                        return "🌐 все профили браузера";
                    default:
                        return "📂 " + Path;
                }
            }
        }

        public string AutomationName => $"{Name}. {Description}";

        public System.Windows.Media.Brush IconBrush
        {
            get
            {
                try
                {
                    return new System.Windows.Media.SolidColorBrush(
                        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(IconColor));
                }
                catch
                {
                    return new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(49, 100, 250));
                }
            }
        }
    }

}