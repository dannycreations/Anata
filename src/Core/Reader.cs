using System.Drawing;
using System.Globalization;
using Anata.Catalog;

namespace Anata.Core;

internal sealed class Reader
{
    private const string Digits = "0123456789";

    private static readonly Lazy<Reader> Shared = new(LoadDefault);

    private readonly Decoder decoder;

    public Reader(Stream stream)
        : this(new Decoder(stream)) { }

    public Reader(Decoder decoder)
    {
        this.decoder = decoder ?? throw new ArgumentNullException(nameof(decoder));
    }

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

    internal static Reader Default => Shared.Value;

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

        cancellationToken.ThrowIfCancellationRequested();

        var rgb = new byte[checked(clip.Width * clip.Height * 3)];
        int dst = 0;
        for (int y = 0; y < clip.Height; y++)
        {
            int srcRow = (clip.Y + y) * frame.Width + clip.X;
            for (int x = 0; x < clip.Width; x++)
            {
                int p = (srcRow + x) * 4;
                rgb[dst++] = frame.Rgba[p];
                rgb[dst++] = frame.Rgba[p + 1];
                rgb[dst++] = frame.Rgba[p + 2];
            }
        }

        return decoder.Read(rgb, clip.Width, clip.Height, allow, cancellationToken);
    }

    public static (long Value, bool Valid) ReadLoot(
        ImageFrame frame,
        Rectangle region,
        CancellationToken cancellationToken = default
    )
    {
        var text = Default.Read(frame, region, cancellationToken: cancellationToken);
        var value = TryParseLong(text);
        return value is { } parsed ? (parsed, true) : (0L, false);
    }

    public static int ReadBonusPercent(
        ImageFrame frame,
        Rectangle region,
        CancellationToken cancellationToken = default
    ) => TryParseDigits(Default.Read(frame, region, Digits, cancellationToken)) ?? 0;

    public static string ReadDamageText(
        ImageFrame frame,
        CancellationToken cancellationToken = default
    ) => Default.Read(frame, ScreenCatalog.BattlePercent, Digits, cancellationToken);

    public static string ReadQuantity(
        ImageFrame frame,
        Rectangle region,
        CancellationToken cancellationToken = default
    ) => Default.Read(frame, region, Digits, cancellationToken);

    public static (int Free, int Total, bool Valid) ReadBuilders(
        ImageFrame frame,
        CancellationToken cancellationToken = default
    ) =>
        ParseBuilders(
            Default.Read(frame, ScreenCatalog.VillageBuilder, cancellationToken: cancellationToken)
        );

    public static int ParseQuantity(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        long value = 0;
        foreach (var character in text)
        {
            if (character is >= '0' and <= '9')
            {
                value = (value * 10) + (character - '0');
                if (value > int.MaxValue)
                    return 0;
            }
        }

        return (int)value;
    }

    public static int ParseDamage(string? text) => Math.Clamp(ParseQuantity(text), 0, 100);

    public static int? TryParseDigits(string? text) =>
        TryParseLong(text) is { } value && value <= int.MaxValue ? (int)value : null;

    public static (int Free, int Total, bool Valid) ParseBuilders(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (0, 0, false);

        var parts = text.Split('/');
        if (
            parts.Length != 2
            || !int.TryParse(
                parts[0].Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var free
            )
            || !int.TryParse(
                parts[1].Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var total
            )
        )
        {
            return (0, 0, false);
        }

        var valid = total >= 1 && free <= total;
        return valid ? (free, total, true) : (0, 0, false);
    }

    public static long? TryParseLong(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var span = text.AsSpan().Trim();
        if (span[0] == '+')
            span = span[1..];

        long value = 0;
        var hasDigits = false;
        foreach (var character in span)
        {
            if (character is >= '0' and <= '9')
            {
                hasDigits = true;
                var digit = character - '0';
                if (value > (long.MaxValue - digit) / 10)
                    return null;

                value = (value * 10) + digit;
            }
            else if (character is not (' ' or '\t' or '\r' or '\n'))
            {
                return null;
            }
        }

        return hasDigits ? value : null;
    }
}
