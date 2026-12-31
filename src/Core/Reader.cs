using System.Drawing;
using System.Globalization;
using Anata.Catalog;

namespace Anata.Core;

internal sealed class Reader
{
    private static readonly Lazy<Reader> Shared = new(LoadDefault);

    private readonly Decoder decoder;

    private Reader(Stream stream) => decoder = new Decoder(stream);

    private static Reader LoadDefault()
    {
        using var stream = typeof(Reader).Assembly.GetManifestResourceStream(
            "Anata.Ocr.weights.bin"
        )
            ?? throw new InvalidOperationException(
                "Embedded OCR resource 'Anata.Ocr.weights.bin' is missing."
            );
        return new Reader(stream);
    }

    public static Reader Default => Shared.Value;

    internal string Read(
        ImageFrame frame,
        Rectangle region,
        string? allow = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(frame);

        var clip = Rectangle.Intersect(region, new Rectangle(0, 0, frame.Width, frame.Height));
        if (clip.IsEmpty)
            return string.Empty;

        return decoder.Read(
            frame.Rgba.AsSpan((clip.Y * frame.Width + clip.X) * 4),
            clip.Width,
            clip.Height,
            frame.Width * 4,
            allow,
            cancellationToken
        );
    }

    public static long? ReadNumber(
        ImageFrame frame,
        Rectangle region,
        CancellationToken cancellationToken = default
    )
    {
        var text = Default.Read(frame, region, "0123456789", cancellationToken);
        if (text.Contains(' '))
        {
            text = text.Replace(" ", "", StringComparison.Ordinal);
        }
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }
}
