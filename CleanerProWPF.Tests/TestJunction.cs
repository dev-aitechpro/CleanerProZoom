using System.Diagnostics;
using System.IO;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Общий тестовый хелпер: junction через mklink /J (без прав администратора).
    /// </summary>
    internal static class TestJunction
    {
        public static void Create(string link, string target)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var process = Process.Start(psi))
            {
                var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                if (!process.WaitForExit(10000))
                    process.Kill();
                Assert.True(Directory.Exists(link), $"junction не создалась: {output.Trim()}");
            }
        }
    }
}
