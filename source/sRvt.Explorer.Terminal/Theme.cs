namespace sRvt.Explorer.Terminal;

/// <param name="Red">0 to 255, as the others.</param>
internal readonly record struct Color(byte Red, byte Green, byte Blue);

/// <param name="Text">Null for that of the terminal.</param>
/// <param name="Back">Null for that of the terminal.</param>
internal readonly record struct Style(Color? Text = null, Color? Back = null, bool Bold = false);

/// <summary>Every color of the interface. Text has the colors of the terminal, so these must be readable on a dark and a light one.</summary>
internal static class Theme
{
    private static readonly Color Accent = new(0x2a, 0x9d, 0xa5);
    private static readonly Color Second = new(0xc0, 0x8a, 0x2c);
    private static readonly Color Muted = new(0x7f, 0x8b, 0x92);
    private static readonly Color Dark = new(0x14, 0x18, 0x1a);
    private static readonly Color Light = new(0xf4, 0xf6, 0xf7);

    public static Style Plain { get; } = new();

    public static Style Opens { get; } = new(Bold: true);

    public static Style Soft { get; } = new(Muted);

    /// <summary>What the capture does not have, and why.</summary>
    public static Style Note { get; } = new(Second);

    public static Style Frame { get; } = new(Muted);

    public static Style ActiveFrame { get; } = new(Accent, Bold: true);

    public static Style ActivePath { get; } = new(Dark, Accent, Bold: true);

    public static Style Section { get; } = new(Light, new Color(0x43, 0x4e, 0x54), Bold: true);

    /// <summary>The row under the cursor of the active panel.</summary>
    public static Style Cursor { get; } = new(Light, new Color(0x1d, 0x55, 0x5a));

    /// <summary>The same of a panel that is not active.</summary>
    public static Style OtherCursor { get; } = new(Light, new Color(0x3b, 0x46, 0x4c));

    public static Style Status { get; } = new(Light, new Color(0x2c, 0x34, 0x39));

    public static Style StatusPanel { get; } = new(Dark, Second, Bold: true);

    public static Style StatusMode { get; } = new(Dark, new Color(0x9f, 0xb0, 0xf5), Bold: true);
}
