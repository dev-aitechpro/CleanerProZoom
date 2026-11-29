using System;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Встроенная задача «Очистка корзины» (v1.2 тикет 03): псевдопуть recycle://
    /// маршрутизируется в сервисе, анализ показывает суммарный размер,
    /// очистка опустошает корзину без повышения прав.
    /// Очистка выполняется только при ПУСТОЙ корзине: тест не имеет права
    /// стирать пользовательские файлы из реальной корзины.
    /// </summary>
    public class RecycleBinTests : IDisposable
    {
        private readonly CleaningService _service = new CleaningService();

        public void Dispose() { }

        /// <summary>
        /// На CI-раннере у учётной записи нет реальной корзины (SHQueryRecycleBin/
        /// SHEmptyRecycleBin ведут себя недетерминированно) — shell-тесты только на машине
        /// пользователя; чистая логика маршрутизации тестируется везде.
        /// </summary>
        private static bool OnCi()
        {
            return Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";
        }

        [Fact]
        public void Analyze_RecycleBin_ReturnsSizeWithoutFailure()
        {
            if (OnCi())
                return; // shell-корзина недоступна на раннере

            var result = _service.Analyze(1, CleaningService.RecycleBinPath);

            Assert.False(result.Failed, "метрики корзины доступны без прав администратора");
            Assert.False(result.Missing);
            Assert.True(result.Size >= 0);
        }

        [Fact]
        public void Clean_RecycleBin_EmptyBinIsNoOp()
        {
            if (OnCi())
                return; // SHEmptyRecycleBin на раннере падает: корзины у учётки нет
            if (!_service.TryReadRecycleBin(out _, out var items) || items > 0)
                return; // корзина не пуста — опустошать её в тесте нельзя

            var result = _service.Clean(1, CleaningService.RecycleBinPath);

            Assert.True(result.Cleaned);
            Assert.Equal(0, result.RemainingBytes);
        }

        [Fact]
        public void NeedsElevation_RecycleBin_False()
        {
            Assert.False(_service.NeedsElevation(CleaningService.RecycleBinPath));
        }

        [Fact]
        public void IsRecycleBinTask_MatchesPseudoPathOnly()
        {
            Assert.True(CleaningService.IsRecycleBinTask("recycle://"));
            Assert.True(CleaningService.IsRecycleBinTask("RECYCLE://"));
            Assert.False(CleaningService.IsRecycleBinTask("D:\\temp"));
            Assert.False(CleaningService.IsRecycleBinTask("cmd://ipconfig"));
            Assert.False(CleaningService.IsRecycleBinTask(""));
        }

        [Fact]
        public void Analyze_RecycleBin_MatchesDirectQuery()
        {
            if (OnCi())
                return; // shell-корзина недоступна на раннере

            _service.TryReadRecycleBin(out var expectedBytes, out _);

            var result = _service.Analyze(1, CleaningService.RecycleBinPath);

            Assert.Equal(expectedBytes, result.Size);
        }
    }
}
