using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        private readonly SettingsStore _settingsStore = new SettingsStore();
        private readonly HistoryStore _historyStore = new HistoryStore();
        private readonly UpdateChecker _updateChecker = new UpdateChecker();
        private CleanerSettings _settings = new CleanerSettings();
        // Идентификаторы 1–9 заняты встроенными задачами; свои пути продолжают нумерацию с 10
        private int _nextCustomId = 10;
        private List<TaskItem> tasks = new List<TaskItem>();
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
        private string _freeableLine;

        public MainWindow()
        {
            InitializeComponent();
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
                        Foreground = (Brush)FindResource("TextSecondary")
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
                        Foreground = (Brush)FindResource("TextSecondary")
                    };
                    statusBox.Children.Add(detailsBlock);

                    if (!string.IsNullOrEmpty(_freeableLine))
                    {
                        statusBox.Children.Add(new TextBlock
                        {
                            Text = _freeableLine,
                            FontSize = 11,
                            Foreground = new SolidColorBrush(Color.FromRgb(107, 150, 255)),
                            Margin = new Thickness(0, 4, 0, 0)
                        });
                    }

                    if (_settings.LastCleanUtc != null)
                    {
                        statusBox.Children.Add(new TextBlock
                        {
                            Text = "Последняя очистка: " + _settings.LastCleanUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
                            FontSize = 11,
                            Foreground = (Brush)FindResource("TextSecondary"),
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
                        Foreground = new SolidColorBrush(Color.FromRgb(107, 150, 255)),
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
                            Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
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

            var icons = new[] { "👤", "🖥️", "📦", "⚡", "👁️", "💻", "🌐", "📂", "🧹", "🗑️", "🌐", "🧭", "🦊" };

            tasks = new List<TaskItem>
            {
                new TaskItem { Id = 1, Name = "Временные файлы пользователя (%TEMP%)",
                    Path = Environment.GetEnvironmentVariable("TEMP") ?? "%TEMP%",
                    Description = "Удаление временных файлов из папки пользователя",
                    Icon = icons[0], IconColor = iconColors[0],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 2, Name = "Системные временные файлы (Windows\\Temp)",
                    Path = @"C:\Windows\Temp",
                    Description = "Очистка системной папки временных файлов",
                    Icon = icons[1], IconColor = iconColors[1],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 3, Name = "Кэш обновлений (SoftwareDistribution\\Download)",
                    Path = @"C:\Windows\SoftwareDistribution\Download",
                    Description = "Удаление загруженных файлов обновлений Windows",
                    Icon = icons[2], IconColor = iconColors[2],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 4, Name = "Prefetch (ускоритель запуска)",
                    Path = @"C:\Windows\Prefetch",
                    Description = "Очистка данных для ускорения запуска приложений",
                    Icon = icons[3], IconColor = iconColors[3],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 5, Name = "Кэш шейдеров NVIDIA",
                    Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NVIDIA", "GLCache"),
                    Description = "Очистка кэша шейдеров видеокарты NVIDIA",
                    Icon = icons[4], IconColor = iconColors[4],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 6, Name = "Кэш шейдеров AMD",
                    Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMD", "ShaderCache"),
                    Description = "Очистка кэша шейдеров видеокарты AMD",
                    Icon = icons[5], IconColor = iconColors[5],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 7, Name = "Сброс DNS-кэша",
                    Path = "cmd://ipconfig /flushdns",
                    Description = "Очистка кэша DNS для обновления сетевых данных",
                    Icon = icons[6], IconColor = iconColors[6],
                    Status = "Готово к очистке", IsChecked = true, IsReady = true },
                new TaskItem { Id = 8, Name = "Очистка истории Проводника",
                    Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Recent"),
                    Description = "Удаление истории поиска и списка последних файлов",
                    Icon = icons[7], IconColor = iconColors[7],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 9, Name = "Запуск очистки диска (cleanmgr)",
                    Path = "cmd://cleanmgr",
                    Description = "Запуск встроенной утилиты очистки диска Windows",
                    Icon = icons[8], IconColor = iconColors[8],
                    Status = "Готово к очистке", IsChecked = true, IsReady = true },
                new TaskItem { Id = 10, Name = "Очистка корзины",
                    Path = CleaningService.RecycleBinPath,
                    Description = "Опустошение корзины текущего пользователя",
                    Icon = icons[9], IconColor = iconColors[9],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 11, Name = "Кэш Google Chrome",
                    Path = CleaningService.ChromeCachePath,
                    Description = "Кэш всех профилей Chrome (файлы, загрузки, GPU)",
                    Icon = icons[10], IconColor = iconColors[10],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 12, Name = "Кэш Microsoft Edge",
                    Path = CleaningService.EdgeCachePath,
                    Description = "Кэш всех профилей Edge (файлы, загрузки, GPU)",
                    Icon = icons[11], IconColor = iconColors[11],
                    Status = "ожидает анализа", IsChecked = true },
                new TaskItem { Id = 13, Name = "Кэш Firefox",
                    Path = CleaningService.FirefoxCachePath,
                    Description = "Кэш всех профилей Firefox (cache2)",
                    Icon = icons[12], IconColor = iconColors[12],
                    Status = "ожидает анализа", IsChecked = true }
            };

            foreach (var t in tasks)
                t.Permanent = true; // встроенные кэши удаляются насовсем

            LoadCustomPaths();
            RenderTasks();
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
                Description = "Свой путь для очистки",
                Icon = "📂",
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

        private void RenderTasks()
        {
            TasksPanel.Children.Clear();
            foreach (var task in tasks)
            {
                var border = new Border
                {
                    Style = (Style)FindResource("TaskItemStyle"),
                    Tag = task.Id,
                    Focusable = true
                };
                System.Windows.Automation.AutomationProperties.SetName(border, $"{task.Name}. {task.Description}");
                border.MouseLeftButtonDown += (s, e) => OpenPath(task.Path);
                border.PreviewKeyDown += (s, e) =>
                {
                    if (e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.Space)
                    {
                        OpenPath(task.Path);
                        e.Handled = true;
                    }
                };
                border.GotKeyboardFocus += (s, e) =>
                {
                    border.BorderBrush = new SolidColorBrush(Color.FromRgb(47, 107, 255));
                };
                border.LostKeyboardFocus += (s, e) =>
                {
                    border.ClearValue(Border.BorderBrushProperty);
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var checkBox = new CheckBox
                {
                    IsChecked = task.IsChecked,
                    Tag = task.Id,
                    Style = (Style)FindResource("TaskCheckBox"),
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
            checkBox.Checked += (s, e) => { task.IsChecked = true; UpdateSelectedCount(); UpdateTotalSize(); MarkFreeableSize(); };
            checkBox.Unchecked += (s, e) => { task.IsChecked = false; UpdateSelectedCount(); UpdateTotalSize(); MarkFreeableSize(); };
                Grid.SetColumn(checkBox, 0);
                grid.Children.Add(checkBox);

                var iconBorder = new Border
                {
                    Width = 44,
                    Height = 44,
                    CornerRadius = new CornerRadius(10),
                    Margin = new Thickness(0, 0, 14, 0)
                };

                try { iconBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(task.IconColor)); }
                catch { iconBorder.Background = new SolidColorBrush(Color.FromRgb(49, 100, 250)); }

                var iconText = new TextBlock
                {
                    Text = task.Icon,
                    FontSize = 20,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                iconBorder.Child = iconText;
                Grid.SetColumn(iconBorder, 1);
                grid.Children.Add(iconBorder);

                var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                infoStack.Children.Add(new TextBlock
                {
                    Text = task.Name,
                    FontSize = 15,
                    FontWeight = FontWeights.Medium,
                    Foreground = Brushes.White,
                    Margin = new Thickness(0, 0, 0, 2)
                });

                var pathText = new TextBlock
                {
                    Text = task.Path.StartsWith("cmd://") ? $"⚙️ {task.Path.Substring(5)}"
                        : CleaningService.IsRecycleBinTask(task.Path) ? "🗑️ Корзина Windows"
                        : CleaningService.IsBrowserCacheTask(task.Path) ? "🌐 все профили браузера"
                        : $"📂 {task.Path}",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(107, 150, 255)),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = task.Path
                };
                pathText.MouseLeftButtonDown += (s, e) => { e.Handled = true; OpenPath(task.Path); };
                infoStack.Children.Add(pathText);

                infoStack.Children.Add(new TextBlock
                {
                    Text = task.Description,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 166)),
                    Margin = new Thickness(0, 2, 0, 0)
                });

                if (task.IsCustom)
                {
                    infoStack.Children.Add(new TextBlock
                    {
                        Text = "⛔ удаляется насовсем, без корзины",
                        FontSize = 10,
                        Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                        Margin = new Thickness(0, 2, 0, 0),
                        Visibility = task.Permanent ? Visibility.Visible : Visibility.Collapsed,
                        Tag = $"PermMark_{task.Id}"
                    });
                }

                Grid.SetColumn(infoStack, 2);
                grid.Children.Add(infoStack);

                var statusStack = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0),
                    MinWidth = 100
                };

                var sizeText = new TextBlock
                {
                    Text = scanResults.TryGetValue(task.Id, out var knownSize)
                        ? CleaningService.FormatSize(knownSize)
                        : "0 МБ",
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Tag = $"Size_{task.Id}"
                };
                statusStack.Children.Add(sizeText);

                var statusText = new TextBlock
                {
                    Text = task.StatusView ?? task.Status,
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Tag = $"Status_{task.Id}"
                };

                if (task.IsReady)
                {
                    statusText.Foreground = new SolidColorBrush(Color.FromRgb(42, 182, 116));
                    statusText.FontWeight = FontWeights.Medium;
                }
                else if (task.StatusColorView != null)
                {
                    statusText.Foreground = new SolidColorBrush(task.StatusColorView.Value);
                }
                else if (task.Status == "ожидает анализа")
                {
                    statusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 166));
                }
                else
                {
                    statusText.Foreground = new SolidColorBrush(Color.FromRgb(42, 182, 116));
                }
                statusStack.Children.Add(statusText);

                Grid.SetColumn(statusStack, 3);
                grid.Children.Add(statusStack);

                var arrow = new TextBlock
                {
                    Text = "›",
                    FontSize = 22,
                    Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 166)),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 0)
                };
                arrow.MouseLeftButtonDown += (s, e) => { e.Handled = true; OpenPath(task.Path); };
                Grid.SetColumn(arrow, 4);
                grid.Children.Add(arrow);

                if (task.IsCustom)
                {
                    var removeBtn = new Button
                    {
                        Content = "✕",
                        Width = 26,
                        Height = 26,
                        Background = Brushes.Transparent,
                        Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 166)),
                        BorderThickness = new Thickness(0),
                        Cursor = System.Windows.Input.Cursors.Hand,
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 12,
                        Margin = new Thickness(4, 0, 0, 0)
                    };
                    removeBtn.Click += (s, e) => RemoveCustomTask(task);
                    Grid.SetColumn(removeBtn, 5);
                    grid.Children.Add(removeBtn);

                    var menu = new ContextMenu();
                    var previewItem = new MenuItem { Header = "Показать, что будет удалено" };
                    previewItem.Click += (s, e) => ShowDeletionPreview(task);
                    menu.Items.Add(previewItem);
                    var toggleItem = new MenuItem
                    {
                        Header = "Удалять насовсем (без корзины)",
                        IsChecked = task.Permanent
                    };
                    toggleItem.Click += (s, e) => TogglePermanent(task);
                    menu.Items.Add(toggleItem);
                    border.ContextMenu = menu;
                }

                border.Child = grid;
                TasksPanel.Children.Add(border);
            }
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
                    var freed = e.FreedBytes != null ? CleaningService.FormatSize(e.FreedBytes.Value) : "—";
                    var mark = e.Cancelled ? " ⏹" : "";
                    sb.AppendLine($"{e.TimeUtc.ToLocalTime():dd.MM.yyyy HH:mm}  {freed.PadLeft(9)}  задач: {e.Processed}/{e.Tasks}{mark}");
                }
                listText = sb.ToString().TrimEnd();
            }

            ShowInfoDialog("История очисток", listText, $"Последние {Math.Min(20, Math.Max(entries.Count, 0))} сеансов (⏹ — отменённый, «—» — объём неизвестен)");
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
                Foreground = new SolidColorBrush(Color.FromRgb(220, 226, 235)),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(12, 10, 12, 4)
            };

            var footerText = new TextBlock
            {
                Text = footer,
                Margin = new Thickness(14, 8, 14, 10),
                Foreground = (Brush)FindResource("TextSecondary")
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
                Background = new SolidColorBrush(Color.FromRgb(0x17, 0x1F, 0x2E)),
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
                        var sizeText = FindSizeTextBlock(task.Id);
                        if (sizeText != null)
                        {
                            sizeText.Text = CleaningService.FormatSize(size);
                        }

                        var statusText = FindStatusTextBlock(task.Id);
                        if (statusText != null && !task.IsReady)
                        {
                            skippedLinks.TryGetValue(task.Id, out var links);
                            var linksSuffix = SkippedLinksSuffix(links);
                            var failureKind = scanFailures.TryGetValue(task.Id, out var kind) ? kind : null;
                            if (failureKind == "denied")
                            {
                                statusText.Text = "нужны права администратора" + linksSuffix;
                                statusText.Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                            }
                            else if (failureKind == "missing")
                            {
                                statusText.Text = "папка не найдена" + linksSuffix;
                                statusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 166));
                            }
                            else if (failureKind == "error")
                            {
                                statusText.Text = "⚠️ ошибка сканирования" + linksSuffix;
                                statusText.Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                            }
                            else if (size > 0)
                            {
                                statusText.Text = "можно очистить" + linksSuffix;
                                statusText.Foreground = new SolidColorBrush(Color.FromRgb(42, 182, 116));
                            }
                            else
                            {
                                statusText.Text = "чисто" + linksSuffix;
                                statusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 166));
                            }
                        }
                    }
                    else if (scanCancelled && !task.IsReady)
                    {
                        // Незавершённые задачи честно помечаются как отменённые
                        SetTaskStatus(task.Id, "⏹ отменено", Color.FromRgb(138, 148, 166));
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

        private TextBlock FindSizeTextBlock(int taskId)
        {
            foreach (var child in TasksPanel.Children)
            {
                var border = child as Border;
                if (border != null && border.Tag != null && (int)border.Tag == taskId)
                {
                    var grid = border.Child as Grid;
                    if (grid != null && grid.Children.Count > 3)
                    {
                        var statusStack = grid.Children[3] as StackPanel;
                        if (statusStack != null && statusStack.Children.Count > 0)
                        {
                            return statusStack.Children[0] as TextBlock;
                        }
                    }
                }
            }
            return null;
        }

        private TextBlock FindStatusTextBlock(int taskId)
        {
            foreach (var child in TasksPanel.Children)
            {
                var border = child as Border;
                if (border != null && border.Tag != null && (int)border.Tag == taskId)
                {
                    var grid = border.Child as Grid;
                    if (grid != null && grid.Children.Count > 3)
                    {
                        var statusStack = grid.Children[3] as StackPanel;
                        if (statusStack != null && statusStack.Children.Count > 1)
                        {
                            return statusStack.Children[1] as TextBlock;
                        }
                    }
                }
            }
            return null;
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
                    jobsPath = Path.Combine(Path.GetTempPath(), "cn-elevated-" + Guid.NewGuid().ToString("N") + ".json");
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
                                SetTaskStatus(task.Id, "⚠️ очистка не выполнена", Color.FromRgb(245, 158, 11));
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
                                SetTaskStatus(task.Id, "требуются права администратора", Color.FromRgb(245, 158, 11));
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
                            Dispatcher.Invoke(() => SetTaskStatus(task.Id, "✅ выполнено", Color.FromRgb(42, 182, 116)));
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
                                Dispatcher.Invoke(() => SetTaskStatus(task.Id, "⚠️ путь — ссылка, очистка пропущена", Color.FromRgb(245, 158, 11)));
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
                                SetTaskStatus(task.Id, "⚠️ очистка не выполнена", Color.FromRgb(245, 158, 11));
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
                SetTaskStatus(task.Id, "⏹ отменено", Color.FromRgb(138, 148, 166));
        }

        private void UpdateTaskCleanResult(int taskId, TaskCleanResult outcome)
        {
            // Нечитаем весь путь и ничего не удалено: размер не трогаем — фактический не известен.
            if (outcome.Denied && outcome.FailedFiles == 0 && outcome.RemainingBytes == 0)
            {
                SetTaskStatus(taskId, "⚠️ очистка не выполнена (нужны права администратора)", Color.FromRgb(245, 158, 11));
                return;
            }

            var sizeText = FindSizeTextBlock(taskId);
            if (sizeText != null) sizeText.Text = CleaningService.FormatSize(outcome.RemainingBytes);

            var linksSuffix = SkippedLinksSuffix(outcome.SkippedLinks);
            if (outcome.Cancelled)
            {
                // Отмена посреди очистки: удалённое посчитано, остаток виден
                SetTaskStatus(taskId, "⏹ очищено частично" + linksSuffix, Color.FromRgb(245, 158, 11));
            }
            else if (outcome.FailedFiles > 0)
                SetTaskStatus(taskId, $"⚠️ очищено частично ({outcome.FailedFiles} не удалено){linksSuffix}", Color.FromRgb(245, 158, 11));
            else if (outcome.Denied)
                SetTaskStatus(taskId, $"⚠️ очищено частично (нужны права администратора){linksSuffix}", Color.FromRgb(245, 158, 11));
            else
                SetTaskStatus(taskId, "✅ Очищено" + linksSuffix, Color.FromRgb(42, 182, 116));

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
        private static string Plural(int n, string one, string few, string many)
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

        private void SetTaskStatus(int taskId, string text, Color color)
        {
            var task = tasks.FirstOrDefault(t => t.Id == taskId);
            if (task != null)
            {
                task.StatusView = text;
                task.StatusColorView = color;
            }

            var statusText = FindStatusTextBlock(taskId);
            if (statusText != null)
            {
                statusText.Text = text;
                statusText.Foreground = new SolidColorBrush(color);
            }
        }

        private void MarkTasksNeedElevation(List<TaskItem> tasksToMark)
        {
            foreach (var task in tasksToMark)
                SetTaskStatus(task.Id, "требуются права администратора", Color.FromRgb(245, 158, 11));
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
            RenderTasks();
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
            RenderTasks();
            UpdateSelectedCount();
            UpdateTotalSize();
        }

        private void TogglePermanent(TaskItem task)
        {
            task.Permanent = !task.Permanent;
            SaveSettings();

            var marker = FindPermMarker(task.Id);
            if (marker != null)
                marker.Visibility = task.Permanent ? Visibility.Visible : Visibility.Collapsed;
        }

        private TextBlock FindPermMarker(int taskId)
        {
            foreach (var child in TasksPanel.Children)
            {
                if (child is Border border && border.Tag is int id && id == taskId && border.Child is Grid grid
                    && grid.Children.Count > 2 && grid.Children[2] is StackPanel info)
                {
                    foreach (var el in info.Children)
                        if (el is TextBlock tb && Equals(tb.Tag, $"PermMark_{taskId}"))
                            return tb;
                }
            }
            return null;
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

    public class TaskItem
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public string Description { get; set; } = "";
        public string Icon { get; set; } = "";
        public string IconColor { get; set; } = "#3164fa";
        public string Status { get; set; } = "";
        public string Size { get; set; } = "0 МБ";
        public bool IsChecked { get; set; }
        public bool IsReady { get; set; }
        public bool IsCustom { get; set; }
        public bool Permanent { get; set; }
        public string StatusView { get; set; }
        public System.Windows.Media.Color? StatusColorView { get; set; }
    }
}