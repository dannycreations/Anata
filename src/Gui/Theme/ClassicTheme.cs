using System.Drawing;
using System.Runtime.InteropServices;

namespace Anata.Gui.Theme;

internal static class ClassicTheme
{
    private const int SbVert = 1;
    private const uint SifRange = 0x0001;
    private const uint SifPage = 0x0002;
    private const uint SifPos = 0x0004;
    private const int WmSetRedraw = 0x000B;
    private const int WmGetFont = 0x0031;
    private const int WmVScroll = 0x0115;
    private const int SbBottom = 7;
    private const int EmGetSel = 0x00B0;
    private const int EmSetSel = 0x00B1;
    private const int EmGetRect = 0x00B2;
    private const int EmLineScroll = 0x00B6;
    private const int EmReplaceSel = 0x00C2;
    private const int EmGetFirstVisibleLine = 0x00CE;
    private const int EmGetMargins = 0x00D4;
    private const uint RdwInvalidate = 0x0001;
    private const uint RdwErase = 0x0004;
    private const uint RdwFrame = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollInfo
    {
        public uint Size;
        public uint Mask;
        public int Min;
        public int Max;
        public uint Page;
        public int Pos;
        public int TrackPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    private sealed class BufferedLabel : Label
    {
        public BufferedLabel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.CacheText, true);
        }
    }

    private sealed class BufferedGroupBox : GroupBox
    {
        public BufferedGroupBox() => DoubleBuffered = true;
    }

    private sealed class BufferedPanel : Panel
    {
        public BufferedPanel() => DoubleBuffered = true;
    }

    private sealed class BufferedTableLayoutPanel : TableLayoutPanel
    {
        public BufferedTableLayoutPanel() => DoubleBuffered = true;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, out int wParam, out int lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(
        IntPtr hWnd,
        int msg,
        IntPtr wParam,
        out NativeRect lParam
    );

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTextExtentPoint32W(
        IntPtr hdc,
        string lpString,
        int c,
        out NativeSize psizl
    );

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollInfo(IntPtr hWnd, int nBar, ref ScrollInfo lpsi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(
        IntPtr hWnd,
        IntPtr lprcUpdate,
        IntPtr hrgnUpdate,
        uint flags
    );

    public static readonly Color Face = Color.FromArgb(255, 255, 255);

    public static readonly Color SubtleSurface = Color.FromArgb(245, 247, 250);

    public static readonly Color BorderColor = Color.FromArgb(212, 218, 226);

    public static readonly Pen BorderPen = new(BorderColor);

    public static readonly Color MutedText = Color.FromArgb(96, 106, 120);

    public static readonly Color RunningColor = Color.FromArgb(0, 128, 0);

    public static readonly Color FailedColor = Color.FromArgb(192, 0, 0);

    public static readonly Color StoppingColor = Color.FromArgb(192, 128, 0);

    public static readonly Color PausedColor = Color.FromArgb(255, 255, 0);

    public static readonly Font UiFont = new("Tahoma", 8.25f);

    public static readonly Font MonoFont = new("Consolas", 9f);

    public static Panel MakePanel() => new BufferedPanel();

    public static TableLayoutPanel MakeTableLayoutPanel() => new BufferedTableLayoutPanel();

    public static Button MakeButton(ToolTip tips, string text, string? tip = null, int width = 84)
    {
        var button = new Button()
        {
            Text = text,
            Width = width,
            Height = 23,
            Font = UiFont,
            FlatStyle = FlatStyle.System,
            TabStop = false,
        };
        if (!string.IsNullOrWhiteSpace(tip))
        {
            tips.SetToolTip(button, tip);
        }

        return button;
    }

    public static Label MakeLabel(ToolTip tips, string text, string? tip = null)
    {
        var label = new BufferedLabel()
        {
            Text = text,
            Font = UiFont,
            ForeColor = SystemColors.ControlText,
            AutoSize = true,
        };
        if (!string.IsNullOrWhiteSpace(tip))
        {
            tips.SetToolTip(label, tip);
        }

        return label;
    }

    public static GroupBox MakeGroupBox(ToolTip tips, string text, string? tip = null)
    {
        var box = new BufferedGroupBox()
        {
            Text = text,
            Font = UiFont,
            ForeColor = SystemColors.ControlText,
        };
        if (!string.IsNullOrWhiteSpace(tip))
        {
            tips.SetToolTip(box, tip);
        }

        return box;
    }

    public static TextBox MakeTextBox(ToolTip tips, string? tip = null)
    {
        var box = new TextBox()
        {
            Font = UiFont,
            BorderStyle = BorderStyle.Fixed3D,
            BackColor = SystemColors.Window,
        };
        if (!string.IsNullOrWhiteSpace(tip))
        {
            tips.SetToolTip(box, tip);
        }

        return box;
    }

    public static TextBox MakeLogBox() =>
        new()
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = MonoFont,
            BorderStyle = BorderStyle.Fixed3D,
            BackColor = SystemColors.Window,
            MaxLength = 0,
        };

    public static void AddHorizontalBorder(Control control, bool top = false, bool bottom = false)
    {
        if (!top && !bottom)
        {
            return;
        }

        control.Paint += (_, e) =>
        {
            if (top)
            {
                e.Graphics.DrawLine(BorderPen, 0, 0, control.ClientSize.Width, 0);
            }

            if (bottom)
            {
                var y = control.ClientSize.Height - 1;
                e.Graphics.DrawLine(BorderPen, 0, y, control.ClientSize.Width, y);
            }
        };
        control.Resize += (_, _) => control.Invalidate();
    }

    public static void RunOnUiThread(Control control, Action action)
    {
        if (control.IsDisposed)
        {
            return;
        }

        if (control.InvokeRequired)
        {
            try
            {
                control.BeginInvoke(() =>
                {
                    if (!control.IsDisposed)
                    {
                        action();
                    }
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // Control handle is gone while shutting down.
            }

            return;
        }

        action();
    }

    public static int GetEditCharCapacity(TextBox box)
    {
        if (!box.IsHandleCreated)
        {
            return 0;
        }

        var handle = box.Handle;
        SendMessage(handle, EmGetRect, IntPtr.Zero, out var formatRect);
        var margins = SendMessage(handle, EmGetMargins, IntPtr.Zero, IntPtr.Zero).ToInt64();
        var leftMargin = (int)(margins & 0xFFFF);
        var rightMargin = (int)((margins >> 16) & 0xFFFF);
        var rectWidth =
            formatRect.Right > formatRect.Left
                ? formatRect.Right - formatRect.Left
                : box.ClientSize.Width;
        var contentWidth = Math.Min(rectWidth, box.ClientSize.Width - leftMargin - rightMargin);
        if (contentWidth <= 0)
        {
            return 0;
        }

        var hdc = GetDC(handle);
        if (hdc == IntPtr.Zero)
        {
            return 0;
        }

        try
        {
            var hFont = SendMessage(handle, WmGetFont, IntPtr.Zero, IntPtr.Zero);
            var oldFont = hFont != IntPtr.Zero ? SelectObject(hdc, hFont) : IntPtr.Zero;
            try
            {
                const string sample = "=";
                if (
                    !GetTextExtentPoint32W(hdc, sample, sample.Length, out var extent)
                    || extent.Width <= 0
                )
                {
                    return 0;
                }

                // Leave a small cushion so Win32 EDIT keeps the horizontal scrollbar disabled.
                var usableWidth = Math.Max(0, contentWidth - 4);
                return usableWidth / extent.Width;
            }
            finally
            {
                if (oldFont != IntPtr.Zero)
                {
                    SelectObject(hdc, oldFont);
                }
            }
        }
        finally
        {
            _ = ReleaseDC(handle, hdc);
        }
    }

    public static bool IsScrolledToBottom(TextBox box, int marginLines)
    {
        if (!box.IsHandleCreated)
        {
            return true;
        }

        var info = new ScrollInfo
        {
            Size = (uint)Marshal.SizeOf<ScrollInfo>(),
            Mask = SifRange | SifPage | SifPos,
        };
        if (!GetScrollInfo(box.Handle, SbVert, ref info))
        {
            return true;
        }

        var range = (long)info.Max - info.Min + 1;
        if (info.Page == 0 || range <= info.Page)
        {
            return true;
        }

        var maxPos = (long)info.Max - info.Page + 1;
        return info.Pos >= maxPos - Math.Max(0, marginLines);
    }

    public static void ScrollLogToBottom(TextBox box)
    {
        if (!box.IsHandleCreated)
        {
            return;
        }

        var handle = box.Handle;
        var end = new IntPtr(box.TextLength);
        SendMessage(handle, EmSetSel, end, end);
        SendMessage(handle, WmVScroll, new IntPtr(SbBottom), IntPtr.Zero);
    }

    public static void SetLogText(TextBox box, string text, bool scrollToBottom)
    {
        if (text.Length == 0 && box.TextLength == 0)
        {
            return;
        }

        if (!box.IsHandleCreated)
        {
            box.Text = text;
            return;
        }

        var handle = box.Handle;
        var suspendRedraw = box.Visible;
        if (suspendRedraw)
        {
            SendMessage(handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
        }

        try
        {
            box.Text = text;
            if (scrollToBottom && text.Length > 0)
            {
                ScrollLogToBottom(box);
            }
        }
        finally
        {
            if (suspendRedraw)
            {
                SendMessage(handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                RedrawWindow(handle, IntPtr.Zero, IntPtr.Zero, RdwInvalidate | RdwErase | RdwFrame);
            }
        }
    }

    public static void AppendLogLine(
        TextBox box,
        string line,
        int maxLength,
        int trimLength,
        bool scroll
    )
    {
        if (!box.IsHandleCreated)
        {
            if (box.TextLength > maxLength)
            {
                var text = box.Text;
                var safeTrim = Math.Clamp(trimLength, 0, text.Length);
                var newline = text.IndexOf('\n', safeTrim);
                var cutLength = newline >= 0 ? newline + 1 : safeTrim;
                box.Text = text[cutLength..] + line + Environment.NewLine;
                return;
            }

            box.AppendText(line + Environment.NewLine);
            return;
        }

        var handle = box.Handle;
        var savedSelStart = 0;
        var savedSelEnd = 0;
        var savedFirstLine = 0;
        if (!scroll)
        {
            SendMessage(handle, EmGetSel, out savedSelStart, out savedSelEnd);
            savedFirstLine = (int)SendMessage(
                handle,
                EmGetFirstVisibleLine,
                IntPtr.Zero,
                IntPtr.Zero
            );
        }

        var suspendRedraw = box.Visible;
        if (suspendRedraw)
        {
            SendMessage(handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
        }

        var linesRemoved = 0;
        try
        {
            if (box.TextLength > maxLength)
            {
                var (cutLength, removed) = ComputeTrimRange(box, trimLength);
                linesRemoved = removed;
                SendMessage(handle, EmSetSel, IntPtr.Zero, new IntPtr(cutLength));
                SendMessage(handle, EmReplaceSel, IntPtr.Zero, string.Empty);

                if (!scroll)
                {
                    savedSelStart = Math.Max(0, savedSelStart - cutLength);
                    savedSelEnd = Math.Max(0, savedSelEnd - cutLength);
                    savedFirstLine = Math.Max(0, savedFirstLine - linesRemoved);
                }
            }

            // Use EM_SETSEL + EM_REPLACESEL instead of TextBox.AppendText because
            // AppendText calls ScrollToCaret internally even when scroll is false.
            var end = new IntPtr(box.TextLength);
            SendMessage(handle, EmSetSel, end, end);
            SendMessage(handle, EmReplaceSel, IntPtr.Zero, line + Environment.NewLine);

            if (scroll)
            {
                SendMessage(handle, WmVScroll, new IntPtr(SbBottom), IntPtr.Zero);
            }
            else
            {
                SendMessage(handle, EmSetSel, new IntPtr(savedSelStart), new IntPtr(savedSelEnd));
                var currentFirstLine = (int)SendMessage(
                    handle,
                    EmGetFirstVisibleLine,
                    IntPtr.Zero,
                    IntPtr.Zero
                );
                if (currentFirstLine != savedFirstLine)
                {
                    SendMessage(
                        handle,
                        EmLineScroll,
                        IntPtr.Zero,
                        new IntPtr(savedFirstLine - currentFirstLine)
                    );
                }
            }
        }
        finally
        {
            if (suspendRedraw)
            {
                SendMessage(handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                var flags = RdwInvalidate | RdwFrame;
                if (linesRemoved > 0)
                {
                    flags |= RdwErase;
                }

                RedrawWindow(handle, IntPtr.Zero, IntPtr.Zero, flags);
            }
        }
    }

    private static (int CutLength, int LinesRemoved) ComputeTrimRange(TextBox box, int trimLength)
    {
        var textLength = box.TextLength;
        var safeTrim = Math.Clamp(trimLength, 0, textLength);
        var cutLine = box.GetLineFromCharIndex(safeTrim) + 1;
        var nextLineStart = box.GetFirstCharIndexFromLine(cutLine);
        var cutLength = nextLineStart > 0 ? Math.Min(nextLineStart, textLength) : safeTrim;
        var linesRemoved =
            nextLineStart > 0 && cutLength == nextLineStart
                ? cutLine
                : box.GetLineFromCharIndex(cutLength);
        return (cutLength, linesRemoved);
    }
}
