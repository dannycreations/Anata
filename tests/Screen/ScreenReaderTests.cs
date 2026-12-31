using System.Drawing;
using Anata.Core;
using Xunit;

namespace Anata.Tests;

public sealed class ScreenReaderTests
{
    [Fact]
    public void ScreenFixtures_MatchTheirExpectedValues()
    {
        // OCR emits formatting (spaces, '%', marker glyph); the filename stores the canonical value.
        // The builders badge uses '/' between free and total; the filename value uses '-'.
        static string NormalizeRaw(string text) =>
            new([.. text.Select(c => c == '/' ? '-' : c).Where(c => char.IsDigit(c) || c == '-')]);

        foreach (var entry in ScreenFixtures.ValuedEntries())
        {
            var frame = entry.Load();
            var text = Reader.Default.Read(frame, new Rectangle(0, 0, frame.Width, frame.Height));

            Assert.Equal(entry.Expected, NormalizeRaw(text));
        }
    }
}
