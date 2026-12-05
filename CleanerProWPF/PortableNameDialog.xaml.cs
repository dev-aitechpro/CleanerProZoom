using System.Windows;
using System.Windows.Input;

namespace CleanerProWPF
{
    /// <summary>
    /// Имя Зарегистрированной переносимой программы при добавлении (v1.6 тикет 05):
    /// подставляется из папки, переименовывается по желанию пользователя.
    /// </summary>
    public partial class PortableNameDialog : Window
    {
        private const int MaxNameLength = 120;

        /// <summary>Введённое имя; имеет смысл только при DialogResult == true.</summary>
        public string ProgramName { get; private set; } = "";

        public PortableNameDialog(string folderPath, string suggestedName)
        {
            InitializeComponent();
            TitleText.Text = "Добавить переносимую программу";
            PathText.Text = folderPath;
            NameBox.Text = suggestedName;
            NameBox.MaxLength = MaxNameLength;
            Loaded += (_, _) =>
            {
                NameBox.Focus();
                NameBox.SelectAll();
            };
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            var name = (NameBox.Text ?? "").Trim();
            if (name.Length == 0)
            {
                ShowError("Введите имя программы.");
                return;
            }

            // имя — обычная подпись; символы пути в нём не имеют смысла
            if (name.IndexOfAny(new[] { System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar }) >= 0)
            {
                ShowError("В имени не должно быть символов «\\» и «/».");
                return;
            }

            ProgramName = name;
            DialogResult = true;
        }

        private void ShowError(string message)
        {
            ErrorText.Text = message;
            ErrorText.Visibility = Visibility.Visible;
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
            // поле ввода и кнопки обрабатывают нажатие сами и сюда не доходят
            try { DragMove(); } catch { }
        }
    }
}
