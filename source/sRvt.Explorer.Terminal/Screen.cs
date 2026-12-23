using System.Runtime.InteropServices;
using System.Text;

namespace sRvt.Explorer.Terminal;

/// <summary>The terminal while the program runs: a screen of its own, which gives back what was there before.</summary>
internal sealed class Screen : IDisposable
{
    private const string Escape = "\u001b[";

    private readonly TextWriter _out;
    private readonly (IntPtr Handle, uint Mode)? _windows;
    private Canvas? _shown;

    public Screen()
    {
        if (OperatingSystem.IsWindows())
        {
            var handle = GetStdHandle(StandardOutput);
            // An older console window obeys escape sequences only when asked.
            if (GetConsoleMode(handle, out var mode) && SetConsoleMode(handle, mode | ProcessOutput | VirtualTerminal))
                _windows = (handle, mode);
        }

        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.TreatControlCAsInput = true;
        _out = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), 1 << 16);
        _out.Write($"{Escape}?1049h{Escape}?25l{Escape}2J");
        _out.Flush();
    }

    /// <summary>Send what changed since the last time.</summary>
    public void Show(Canvas canvas)
    {
        var before = _shown is { } shown && shown.Width == canvas.Width && shown.Height == canvas.Height ? shown : null;
        var text = new StringBuilder();
        if (before is null)
            text.Append($"{Escape}0m{Escape}2J");
        Style? style = null;
        for (var y = 0; y < canvas.Height; y++)
        {
            var next = -1; // where the terminal would write
            for (var x = 0; x < canvas.Width; x++)
            {
                var cell = canvas[x, y];
                // The half of a wide character is sent with its other half.
                if (cell.Text == "" || (before is not null && before[x, y] == cell && !(x + 1 < canvas.Width && canvas[x + 1, y].Text == "" && before[x + 1, y] != canvas[x + 1, y])))
                    continue;
                if (next != x)
                    text.Append($"{Escape}{y + 1};{x + 1}H");
                if (style != cell.Style)
                    text.Append(Sequence(cell.Style));
                style = cell.Style;
                text.Append(cell.Text);
                next = x + (x + 1 < canvas.Width && canvas[x + 1, y].Text == "" ? 2 : 1);
            }
        }

        _shown = canvas;
        if (text.Length == 0)
            return;
        // Terminals that know the first and last sequence show it all at once; others ignore them.
        _out.Write($"{Escape}?2026h{text}{Escape}?2026l");
        _out.Flush();
    }

    /// <summary>Ask the terminal to put a text on the clipboard. It does not say whether it did.</summary>
    public void Copy(string text)
    {
        _out.Write($"\u001b]52;c;{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}\u0007");
        _out.Flush();
    }

    public void Dispose()
    {
        _out.Write($"{Escape}0m{Escape}?25h{Escape}?1049l");
        _out.Flush();
        Console.TreatControlCAsInput = false;
        if (_windows is { } console)
            SetConsoleMode(console.Handle, console.Mode);
    }

    private static string Sequence(Style style)
    {
        var text = new StringBuilder(Escape).Append('0');
        if (style.Bold)
            text.Append(";1");
        if (style.Italic)
            text.Append(";3");
        if (style.Underline)
            text.Append(";4");
        if (style.Text is { } front)
            text.Append($";38;2;{front.Red};{front.Green};{front.Blue}");
        if (style.Back is { } back)
            text.Append($";48;2;{back.Red};{back.Green};{back.Blue}");
        return text.Append('m').ToString();
    }

    private const int StandardOutput = -11;
    private const uint ProcessOutput = 1;
    private const uint VirtualTerminal = 4;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int which);

    [DllImport("kernel32.dll")]
    private static extern bool GetConsoleMode(IntPtr console, out uint mode);

    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleMode(IntPtr console, uint mode);
}
