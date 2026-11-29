using System;
using System.IO;
using System.Windows;
using CleanerProWPF.Services;

namespace CleanerProWPF
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // wpf-41: необработанные исключения UI-потока логируются и показываются честно,
            // вместо дефолтного краш-диалога Windows.
            DispatcherUnhandledException += (s, args) =>
            {
                try
                {
                    File.AppendAllText(
                        Path.Combine(AppContext.BaseDirectory, "crash.log"),
                        DateTime.Now + Environment.NewLine + args.Exception + Environment.NewLine + Environment.NewLine);
                }
                catch { }

                MessageBox.Show(
                    "Программа столкнулась с ошибкой и будет закрыта.\n" +
                    "Подробности записаны в crash.log рядом с программой.\n\n" +
                    args.Exception.Message,
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
                Shutdown();
            };

            // Повышенный воркер: exe запущен с правами администратора для очистки системных задач.
            if (e.Args.Length >= 2 && e.Args[0] == ElevatedCleanRunner.CommandLineFlag)
            {
                // Воркер headless: падение не должно показывать диалог — честная запись в crash.log
                try
                {
                    ElevatedCleanRunner.Run(e.Args[1]);
                }
                catch (Exception ex)
                {
                    try
                    {
                        File.AppendAllText(
                            Path.Combine(AppContext.BaseDirectory, "crash.log"),
                            DateTime.Now + " (elevated worker)" + Environment.NewLine + ex + Environment.NewLine + Environment.NewLine);
                    }
                    catch { }
                }
                Shutdown();
                return;
            }

            base.OnStartup(e);

            // Сохранённая тема — до создания окна, без вспышки неправильных цветов
            try
            {
                var savedTheme = new CleanerProWPF.Services.SettingsStore().Load().Theme;
                CleanerProWPF.MainWindow.ApplyThemeDictionary(string.Equals(savedTheme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark");
            }
            catch { }

            var window = new MainWindow();
            window.Show();
        }
    }
}
