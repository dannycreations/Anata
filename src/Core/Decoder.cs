using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Anata.Core;

internal sealed class Decoder
{
    private const byte FlagRelu = 1;
    private const byte FlagSave = 2;
    private const byte FlagAdd = 4;

    private readonly int modelHeight;
    private readonly string[] symbols;
    private readonly Layer[] layers;
    private volatile AllowedCache? _lastAllowed;

    private sealed record AllowedCache(string Allow, int[] Indices);

    private readonly record struct Tensor(int C, int H, int W, float[] Data);

    private readonly record struct FilterTap(int Start, float[] Weights);

    private readonly record struct Layer(
        byte Flags,
        int Cin,
        int Cout,
        int Groups,
        int Kh,
        int Kw,
        int Sh,
        int Sw,
        int Dh,
        int Dw,
        int Ph,
        int Pw,
        float[] Weight,
        float[] Bias
    );

    public Decoder(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var ms =
            stream.CanSeek && stream.Length - stream.Position is > 0 and <= int.MaxValue
                ? new MemoryStream((int)(stream.Length - stream.Position))
                : new MemoryStream();
        stream.CopyTo(ms);
        (modelHeight, symbols, layers) = ParseModel(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }

    public string Read(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int rowStride,
        string? allow = null,
        CancellationToken cancellationToken = default
    )
    {
        if (width <= 0 || height <= 0)
            return string.Empty;
        int minRowBytes = checked(width * 4);
        if (rowStride < minRowBytes)
            throw new ArgumentOutOfRangeException(
                nameof(rowStride),
                "Row stride must be at least width * 4."
            );
        if (rgba.Length < checked((long)(height - 1) * rowStride + minRowBytes))
            throw new ArgumentException(
                "RGBA buffer is smaller than required for width, height, and rowStride.",
                nameof(rgba)
            );

        cancellationToken.ThrowIfCancellationRequested();

        int outW = checked((int)Math.Max(1L, ((long)width * modelHeight + height / 2) / height));
        var input = Resize(rgba, width, height, rowStride, outW, modelHeight);
        float[]? toReturn = input.Data;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            toReturn = null;
            var scores = Run(layers, input);
            toReturn = scores.Data;
            if (scores.C != symbols.Length || scores.H != 1)
            {
                throw new InvalidDataException(
                    $"Unexpected output shape ({scores.C}, {scores.H}, {scores.W}); expected ({symbols.Length}, 1, T)."
                );
            }

            int[]? allowed = null;
            if (allow is not null)
            {
                var cached = _lastAllowed;
                if (
                    cached is not null
                    && string.Equals(cached.Allow, allow, StringComparison.Ordinal)
                )
                {
                    allowed = cached.Indices;
                }
                else
                {
                    allowed = BuildAllowed(allow);
                    _lastAllowed = new AllowedCache(allow, allowed);
                }
            }

            int count = allowed?.Length ?? symbols.Length;
            int frames = scores.W;
            var sb = new StringBuilder();
            int previous = 0;

            for (int t = 0; t < frames; t++)
            {
                int best = allowed is null ? 0 : allowed[0];
                float top = scores.Data[best * frames + t];
                for (int k = 1; k < count; k++)
                {
                    int idx = allowed is null ? k : allowed[k];
                    float v = scores.Data[idx * frames + t];
                    if (v > top)
                    {
                        top = v;
                        best = idx;
                    }
                }

                if (best != 0 && best != previous)
                    sb.Append(symbols[best]);
                previous = best;
            }

            return sb.ToString().Trim();
        }
        finally
        {
            if (toReturn is not null)
            {
                ArrayPool<float>.Shared.Return(toReturn);
            }
        }
    }

    private int[] BuildAllowed(string allow)
    {
        var allowed = new List<int>(symbols.Length) { 0, 1 };
        for (int i = 2; i < symbols.Length; i++)
        {
            var sym = symbols[i];
            if (sym.Length > 0 && allow.Contains(sym, StringComparison.Ordinal))
                allowed.Add(i);
        }
        return [.. allowed];
    }

    private static (int Height, string[] Symbols, Layer[] Layers) ParseModel(
        ReadOnlySpan<byte> data
    )
    {
        int pos = 0;

        Require(data, pos, 8);
        if (!data.Slice(pos, 4).SequenceEqual("FOCR"u8) || data[pos + 4] != 2)
            throw new InvalidDataException("Not an FOCR v2 model.");

        int height = data[pos + 5];
        if (height == 0)
            throw new InvalidDataException("Invalid FOCR v2 model height.");

        ushort charCount = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos + 6, 2));
        pos += 8;

        var symbols = new string[charCount + 2];
        symbols[0] = "";
        symbols[1] = " ";
        for (int i = 0; i < charCount; i++)
        {
            byte len = ReadByte(data, ref pos);
            Require(data, pos, len);
            symbols[i + 2] = Encoding.UTF8.GetString(data.Slice(pos, len));
            pos += len;
        }

        var layers = ReadLayers(data, ref pos);
        return (height, symbols, layers);
    }

    private static void Require(ReadOnlySpan<byte> data, int pos, int count)
    {
        if (count < 0 || data.Length - pos < count)
            throw new InvalidDataException("Truncated FOCR v2 model.");
    }

    private static byte ReadByte(ReadOnlySpan<byte> data, ref int pos)
    {
        Require(data, pos, 1);
        return data[pos++];
    }

    private static Layer[] ReadLayers(ReadOnlySpan<byte> data, ref int pos)
    {
        byte layerCount = ReadByte(data, ref pos);
        if (layerCount == 0)
            throw new InvalidDataException("FOCR v2 model contains no layers.");

        var layers = new Layer[layerCount];
        for (int l = 0; l < layerCount; l++)
        {
            Require(data, pos, 15);
            byte flags = data[pos];
            int cin = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos + 1, 2));
            int cout = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos + 3, 2));
            int groups = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos + 5, 2));
            int kh = data[pos + 7];
            int kw = data[pos + 8];
            int sh = data[pos + 9];
            int sw = data[pos + 10];
            int dh = data[pos + 11];
            int dw = data[pos + 12];
            int ph = data[pos + 13];
            int pw = data[pos + 14];
            pos += 15;

            if (
                groups == 0
                || cin == 0
                || cout == 0
                || cin % groups != 0
                || cout % groups != 0
                || kh == 0
                || kw == 0
                || sh == 0
                || sw == 0
                || dh == 0
                || dw == 0
            )
            {
                throw new InvalidDataException($"Invalid layer shape in FOCR v2 layer {l}.");
            }

            int floatBytes = checked(cout * 4);
            Require(data, pos, floatBytes);
            var scale = new float[cout];
            for (int c = 0; c < cout; c++)
                scale[c] = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(pos + c * 4, 4));
            pos += floatBytes;

            Require(data, pos, floatBytes);
            var bias = new float[cout];
            for (int c = 0; c < cout; c++)
                bias[c] = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(pos + c * 4, 4));
            pos += floatBytes;

            int per = checked((cin / groups) * kh * kw);
            int qCount = checked(cout * per);
            Require(data, pos, qCount);
            var weight = new float[qCount];
            for (int c = 0; c < cout; c++)
            {
                float s = scale[c];
                int offset = c * per;
                for (int i = 0; i < per; i++)
                    weight[offset + i] = (sbyte)data[pos + offset + i] * s;
            }
            pos += qCount;

            layers[l] = new Layer(
                flags,
                cin,
                cout,
                groups,
                kh,
                kw,
                sh,
                sw,
                dh,
                dw,
                ph,
                pw,
                weight,
                bias
            );
        }
        return layers;
    }

    private static Tensor Resize(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int rowStride,
        int outW,
        int outH
    )
    {
        var across = BuildResizeTaps(width, outW);
        var down = BuildResizeTaps(height, outH);
        int tmpLength = checked(height * outW);
        int dstLength = checked(3 * outH * outW);
        var tmp = ArrayPool<float>.Shared.Rent(tmpLength);
        var dst = ArrayPool<float>.Shared.Rent(dstLength);
        try
        {
            dst.AsSpan(0, dstLength).Clear();

            for (int c = 0; c < 3; c++)
            {
                for (int y = 0; y < height; y++)
                {
                    int srcRow = y * rowStride + c;
                    int tmpRow = y * outW;
                    for (int x = 0; x < outW; x++)
                    {
                        var tap = across[x];
                        var weights = tap.Weights;
                        int srcBase = srcRow + tap.Start * 4;
                        float sum = 0f;
                        for (int k = 0; k < weights.Length; k++)
                            sum += weights[k] * rgba[srcBase + k * 4];
                        tmp[tmpRow + x] = sum;
                    }
                }

                int dstPlane = c * outH * outW;
                for (int y = 0; y < outH; y++)
                {
                    var dstRow = dst.AsSpan(dstPlane + y * outW, outW);
                    var tap = down[y];
                    var weights = tap.Weights;
                    for (int k = 0; k < weights.Length; k++)
                        AccumulateScaled(
                            dstRow,
                            tmp.AsSpan((tap.Start + k) * outW, outW),
                            weights[k]
                        );
                }
            }

            return new Tensor(3, outH, outW, dst);
        }
        catch
        {
            ArrayPool<float>.Shared.Return(dst);
            throw;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(tmp);
        }
    }

    private static FilterTap[] BuildResizeTaps(int inSize, int outSize)
    {
        double scale = (double)inSize / outSize;
        double support = Math.Max(scale, 1.0);
        var taps = new FilterTap[outSize];

        for (int i = 0; i < outSize; i++)
        {
            double centre = scale * (i + 0.5);
            int lo = Math.Max((int)(centre - support + 0.5), 0);
            int hi = Math.Min((int)(centre + support + 0.5), inSize);
            int count = hi - lo;
            double total = 0.0;

            for (int x = lo; x < hi; x++)
                total += TriangleWeight(x, centre, support);

            var weights = new float[count];
            for (int k = 0; k < count; k++)
                weights[k] = (float)(TriangleWeight(lo + k, centre, support) / total);

            taps[i] = new FilterTap(lo, weights);
        }

        return taps;
    }

    private static double TriangleWeight(int x, double centre, double support) =>
        Math.Max(0.0, 1.0 - Math.Abs((x - centre + 0.5) / support));

    private static Tensor Run(Layer[] layers, Tensor x)
    {
        Tensor? saved = null;
        try
        {
            foreach (var layer in layers)
            {
                if ((layer.Flags & FlagSave) != 0)
                {
                    if (saved is { } previousSaved && !ReferenceEquals(previousSaved.Data, x.Data))
                    {
                        ArrayPool<float>.Shared.Return(previousSaved.Data);
                    }
                    saved = x;
                }

                var next = RunLayer(layer, x, saved);
                var previous = x.Data;
                x = next;
                if (!ReferenceEquals(previous, saved?.Data))
                {
                    ArrayPool<float>.Shared.Return(previous);
                }
            }

            return x;
        }
        catch
        {
            ArrayPool<float>.Shared.Return(x.Data);
            throw;
        }
        finally
        {
            if (saved is { } finalSaved && !ReferenceEquals(finalSaved.Data, x.Data))
            {
                ArrayPool<float>.Shared.Return(finalSaved.Data);
            }
        }
    }

    private static Tensor RunLayer(Layer layer, Tensor x, Tensor? saved)
    {
        int inC = x.C;
        int inH = x.H;
        int inW = x.W;
        if (layer.Cin != inC)
        {
            throw new InvalidDataException(
                $"Convolution input channel mismatch: expected {layer.Cin}, got {inC}."
            );
        }

        int numH = inH + 2 * layer.Ph - layer.Dh * (layer.Kh - 1) - 1;
        int numW = inW + 2 * layer.Pw - layer.Dw * (layer.Kw - 1) - 1;
        if (numH < 0 || numW < 0)
            throw new InvalidDataException("Convolution produced non-positive dimensions.");

        int outH = numH / layer.Sh + 1;
        int outW = numW / layer.Sw + 1;
        int inHW = inH * inW;
        int outHW = outH * outW;
        int cinPerGroup = layer.Cin / layer.Groups;
        int coutPerGroup = layer.Cout / layer.Groups;
        int kHW = layer.Kh * layer.Kw;
        int perOut = cinPerGroup * kHW;

        bool hasRelu = (layer.Flags & FlagRelu) != 0;
        bool hasAdd = (layer.Flags & FlagAdd) != 0;
        if (hasAdd)
        {
            if (saved is not { } s)
                throw new InvalidDataException("Invalid FOCR v2 residual op: no saved tensor.");
            if (s.C != layer.Cout || s.H != outH || s.W != outW)
                throw new InvalidDataException("Residual add shape mismatch.");
        }

        var outData = ArrayPool<float>.Shared.Rent(checked(layer.Cout * outHW));
        try
        {
            bool isPointwise =
                layer.Kh == 1
                && layer.Kw == 1
                && layer.Sh == 1
                && layer.Sw == 1
                && layer.Ph == 0
                && layer.Pw == 0;

            if (isPointwise)
            {
                for (int c = 0; c < layer.Cout; c++)
                {
                    int oPlane = c * outHW;
                    var oSpan = outData.AsSpan(oPlane, outHW);
                    oSpan.Fill(layer.Bias[c]);

                    int icFirst = (c / coutPerGroup) * cinPerGroup;
                    int wBase = c * perOut;
                    for (int i = 0; i < cinPerGroup; i++)
                    {
                        float w = layer.Weight[wBase + i];
                        if (w == 0f)
                            continue;
                        AccumulateScaled(oSpan, x.Data.AsSpan((icFirst + i) * inHW, inHW), w);
                    }

                    if (hasRelu)
                        ApplyRelu(oSpan);
                    if (hasAdd)
                        AddInPlace(oSpan, saved!.Value.Data.AsSpan(oPlane, outHW));
                }
            }
            else
            {
                Span<int> ohStarts = layer.Kh <= 16 ? stackalloc int[layer.Kh] : new int[layer.Kh];
                Span<int> ohEnds = layer.Kh <= 16 ? stackalloc int[layer.Kh] : new int[layer.Kh];
                Span<int> owStarts = layer.Kw <= 16 ? stackalloc int[layer.Kw] : new int[layer.Kw];
                Span<int> owEnds = layer.Kw <= 16 ? stackalloc int[layer.Kw] : new int[layer.Kw];

                for (int ky = 0; ky < layer.Kh; ky++)
                {
                    int kyDh = ky * layer.Dh;
                    int ohMinNum = layer.Ph - kyDh;
                    ohStarts[ky] = ohMinNum > 0 ? (ohMinNum + layer.Sh - 1) / layer.Sh : 0;
                    int ohMaxNum = inH - 1 + layer.Ph - kyDh;
                    ohEnds[ky] = ohMaxNum < 0 ? 0 : Math.Min(outH, ohMaxNum / layer.Sh + 1);
                }

                for (int kx = 0; kx < layer.Kw; kx++)
                {
                    int kxDw = kx * layer.Dw;
                    int owMinNum = layer.Pw - kxDw;
                    owStarts[kx] = owMinNum > 0 ? (owMinNum + layer.Sw - 1) / layer.Sw : 0;
                    int owMaxNum = inW - 1 + layer.Pw - kxDw;
                    owEnds[kx] = owMaxNum < 0 ? 0 : Math.Min(outW, owMaxNum / layer.Sw + 1);
                }

                for (int c = 0; c < layer.Cout; c++)
                {
                    int oPlane = c * outHW;
                    var oSpan = outData.AsSpan(oPlane, outHW);
                    oSpan.Fill(layer.Bias[c]);

                    int icFirst = (c / coutPerGroup) * cinPerGroup;
                    int wBase = c * perOut;
                    for (int i = 0; i < cinPerGroup; i++)
                    {
                        int xPlane = (icFirst + i) * inHW;
                        int wi = wBase + i * kHW;
                        for (int ky = 0; ky < layer.Kh; ky++)
                        {
                            int ohStart = ohStarts[ky];
                            int ohEnd = ohEnds[ky];
                            if (ohStart >= ohEnd)
                                continue;

                            int kyDh = ky * layer.Dh;
                            for (int kx = 0; kx < layer.Kw; kx++)
                            {
                                float w = layer.Weight[wi + ky * layer.Kw + kx];
                                if (w == 0f)
                                    continue;

                                int owStart = owStarts[kx];
                                int owEnd = owEnds[kx];
                                if (owStart >= owEnd)
                                    continue;

                                AccumulateTap(
                                    x.Data,
                                    xPlane,
                                    inW,
                                    outData,
                                    oPlane,
                                    outW,
                                    w,
                                    ohStart,
                                    ohEnd,
                                    owStart,
                                    owEnd,
                                    layer.Sh,
                                    layer.Sw,
                                    layer.Ph,
                                    layer.Pw,
                                    kyDh,
                                    kx * layer.Dw
                                );
                            }
                        }
                    }

                    if (hasRelu)
                        ApplyRelu(oSpan);
                    if (hasAdd)
                        AddInPlace(oSpan, saved!.Value.Data.AsSpan(oPlane, outHW));
                }
            }

            return new Tensor(layer.Cout, outH, outW, outData);
        }
        catch
        {
            ArrayPool<float>.Shared.Return(outData);
            throw;
        }
    }

    private static void AccumulateTap(
        float[] xData,
        int xPlane,
        int inW,
        float[] outData,
        int oPlane,
        int outW,
        float w,
        int ohStart,
        int ohEnd,
        int owStart,
        int owEnd,
        int sh,
        int sw,
        int ph,
        int pw,
        int kyDh,
        int kxDw
    )
    {
        int icColBase = owStart * sw + kxDw - pw;
        int len = owEnd - owStart;

        for (int oh = ohStart; oh < ohEnd; oh++)
        {
            int ir = oh * sh + kyDh - ph;
            int xRow = xPlane + ir * inW;
            int oRow = oPlane + oh * outW;

            if (sw == 1)
            {
                AccumulateScaled(
                    outData.AsSpan(oRow + owStart, len),
                    xData.AsSpan(xRow + icColBase, len),
                    w
                );
            }
            else
            {
                int icCol = icColBase;
                for (int ow = owStart; ow < owEnd; ow++)
                {
                    outData[oRow + ow] += w * xData[xRow + icCol];
                    icCol += sw;
                }
            }
        }
    }

    private static void AccumulateScaled(Span<float> dst, ReadOnlySpan<float> src, float scale)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated && dst.Length >= Vector<float>.Count)
        {
            var vScale = new Vector<float>(scale);
            int limit = dst.Length - Vector<float>.Count;
            for (; i <= limit; i += Vector<float>.Count)
            {
                var vd = new Vector<float>(dst.Slice(i, Vector<float>.Count));
                var vs = new Vector<float>(src.Slice(i, Vector<float>.Count));
                (vd + vs * vScale).CopyTo(dst.Slice(i, Vector<float>.Count));
            }
        }
        for (; i < dst.Length; i++)
            dst[i] += scale * src[i];
    }

    private static void AddInPlace(Span<float> dst, ReadOnlySpan<float> src)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated && dst.Length >= Vector<float>.Count)
        {
            int limit = dst.Length - Vector<float>.Count;
            for (; i <= limit; i += Vector<float>.Count)
            {
                var vd = new Vector<float>(dst.Slice(i, Vector<float>.Count));
                var vs = new Vector<float>(src.Slice(i, Vector<float>.Count));
                (vd + vs).CopyTo(dst.Slice(i, Vector<float>.Count));
            }
        }
        for (; i < dst.Length; i++)
            dst[i] += src[i];
    }

    private static void ApplyRelu(Span<float> values)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated && values.Length >= Vector<float>.Count)
        {
            var zero = Vector<float>.Zero;
            int limit = values.Length - Vector<float>.Count;
            for (; i <= limit; i += Vector<float>.Count)
            {
                var v = new Vector<float>(values.Slice(i, Vector<float>.Count));
                Vector.Max(v, zero).CopyTo(values.Slice(i, Vector<float>.Count));
            }
        }
        for (; i < values.Length; i++)
        {
            if (values[i] < 0f)
                values[i] = 0f;
        }
    }
}
