using System;
using CleanerProWPF.Services;
using Xunit;

namespace CleanerProWPF.Tests
{
    /// <summary>
    /// Проверка обновлений (v1.3 тикет 03): чистая логика разбора тегов
    /// и сравнения версий. Сетевой вызов не тестируется (машинозависим).
    /// </summary>
    public class UpdateCheckerTests
    {
        [Theory]
        [InlineData("v1.3.0", 1, 3, 0)]
        [InlineData("V2.10.1", 2, 10, 1)]
        [InlineData("1.2.3", 1, 2, 3)]
        [InlineData("v1.2", 1, 2, -1)] // двухкомпонентный тег — Build = -1
        public void ParseTag_ValidTags(string tag, int major, int minor, int build)
        {
            var version = UpdateChecker.ParseTag(tag);

            Assert.NotNull(version);
            Assert.Equal(major, version.Major);
            Assert.Equal(minor, version.Minor);
            Assert.Equal(build, version.Build);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("garbage")]
        [InlineData("release-candidate")]
        [InlineData("v")]
        public void ParseTag_BadTags_ReturnNull(string tag)
        {
            Assert.Null(UpdateChecker.ParseTag(tag));
        }

        [Fact]
        public void IsNewer_StrictlyNewerOnly()
        {
            Assert.True(UpdateChecker.IsNewer(new Version(1, 3, 0), new Version(1, 2, 0)));
            Assert.False(UpdateChecker.IsNewer(new Version(1, 2, 0), new Version(1, 2, 0)), "равная версия — не обновление");
            Assert.False(UpdateChecker.IsNewer(new Version(1, 1, 9), new Version(1, 2, 0)));
            Assert.False(UpdateChecker.IsNewer(null, new Version(1, 2, 0)));
            Assert.False(UpdateChecker.IsNewer(new Version(1, 3, 0), null));
        }

        [Fact]
        public void CurrentVersion_ReturnsAssemblyVersion()
        {
            var version = UpdateChecker.CurrentVersion();

            Assert.NotNull(version);
            Assert.True(version.Major >= 0);
        }
    }
}
