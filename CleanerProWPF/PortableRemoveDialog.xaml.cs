using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using CleanerProWPF.Services;

namespace CleanerProWPF
{
    public enum PortableRemoveChoice
    {
        Cancel,
        Recycle,
        Permanent
    }

    /// <summary>
    /// Подтверждение удаления Зарегистрированной переносимой программы (v1.6 тикет 06):
    /// полный список содержимого папки, корзина по умолчанию, «насовсем» — отдельный явный выбор.
    /// </summary>
    public partial class PortableRemoveDialog : Window
    {
        private sealed class EntryRow
        {
            public string SizeText { get; init; }
            public string Path { get; init; }
        }

        /// <summary>Выбор пользователя; имеет смысл только при DialogResult == true.</summary>
        public PortableRemoveChoice Choice { get; private set; } = PortableRemoveChoice.Cancel;

        public PortableRemoveDialog(string programName, string folderPath, DeletionPreview preview)
        {
            InitializeComponent();
            TitleText.Text = "Удалить «" + programName + "»?";
            PathText.Text = folderPath;
            PathText.ToolTip = folderPath;
            SummaryText.Text =
                $"Будет удалено: {EntriesPhrase(preview.TotalEntries)}, {CleaningService.FormatSize(preview.TotalBytes)}.\n" +
                "Ссылки внутри папки (junction, символьные ссылки) удаляются как ссылки — их содержимое не тронуто.";

            // Виртуализованный список: папка игры может содержать десятки тысяч файлов
            EntriesList.ItemsSource = preview.Entries
                .Select(e => new EntryRow
                {
                    SizeText = e.IsLink ? "ссылка" : CleaningService.FormatSize(e.Size),
                    Path = e.Path
                })
                .ToList();
        }

        private static string EntriesPhrase(int count)
        {
            var mod10 = count % 10;
            var mod100 = count % 100;
            var form = (mod10 == 1 && mod100 != 11) ? "запись"
                : (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) ? "записи"
                : "записей";
            return count + " " + form;
        }

        private void Recycle_Click(object sender, RoutedEventArgs e)
        {
            Choice = PortableRemoveChoice.Recycle;
            DialogResult = true;
        }

        private void Permanent_Click(object sender, RoutedEventArgs e)
        {
            Choice = PortableRemoveChoice.Permanent;
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                e.Handled = true;
            }
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // без рамки окна — перетаскивание за любое пустое место;
            // список, кнопки и полоса прокрутки обрабатывают нажатие сами
            if (e.OriginalSource is DependencyObject source && !IsInsideInteractive(source))
            {
                try { DragMove(); } catch { }
            }
        }

        private bool IsInsideInteractive(DependencyObject source)
        {
            for (var current = source; current != null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
            {
                if (current is System.Windows.Controls.Primitives.ButtonBase
                    || current is System.Windows.Controls.ListBox
                    || current is System.Windows.Controls.Primitives.ScrollBar)
                    return true;
            }
            return false;
        }
    }
}
