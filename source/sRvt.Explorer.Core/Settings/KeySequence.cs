using System.Diagnostics.CodeAnalysis;

namespace sRvt.Explorer;

/// <summary>Reads keys as a person writes them, and gives the one form that every explorer compares with.</summary>
/// <remarks>
/// The form of a key is <c>ctrl+alt+shift+meta+name</c>, with only the modifiers that are held. A letter without ctrl, alt or
/// meta has its case in place of shift (<c>G</c>), and other signs are what the keyboard types (<c>?</c>), so that a
/// binding does not depend on the layout of the keyboard. <c>keyOf</c> in web/commands.js makes the same form of an event.
/// </remarks>
internal static class KeySequence
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["esc"] = "escape", ["return"] = "enter", ["del"] = "delete",
        ["arrowup"] = "up", ["arrowdown"] = "down", ["arrowleft"] = "left", ["arrowright"] = "right"
    };

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "escape", "enter", "space", "tab", "backspace", "delete", "insert", "home", "end", "pageup", "pagedown", "up", "down", "left", "right"
    };

    /// <summary>Keys pressed one after another stand apart by a space.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out IReadOnlyList<string>? keys)
    {
        var parsed = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(One).ToList();
        keys = parsed.Count > 0 && parsed.All(k => k is not null) ? parsed.OfType<string>().ToList() : null;
        return keys is not null;
    }

    private static string? One(string text)
    {
        // The last sign is a key even when it is the plus itself, as in ctrl++.
        var at = text.Length > 1 ? text.LastIndexOf('+', text.Length - 2) : -1;
        var name = text[(at + 1)..];
        bool ctrl = false, alt = false, shift = false, meta = false;
        foreach (var modifier in at < 0 ? [] : text[..at].Split('+'))
        {
            switch (modifier.ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; break;
                case "alt" or "option": alt = true; break;
                case "shift": shift = true; break;
                case "meta" or "cmd" or "win": meta = true; break;
                default: return null;
            }
        }

        if (name.EnumerateRunes().Count() == 1)
        {
            var letter = name.ToUpperInvariant() != name.ToLowerInvariant();
            if (letter && (ctrl || alt || meta))
                name = name.ToLowerInvariant();
            else
            {
                if (letter && shift)
                    name = name.ToUpperInvariant();
                shift = false;
            }
        }
        else
        {
            name = Names.GetValueOrDefault(name, name.ToLowerInvariant());
            var function = name.Length is 2 or 3 && name[0] == 'f' && int.TryParse(name.AsSpan(1), out var number) && number is >= 1 and <= 24;
            if (!function && !Known.Contains(name))
                return null;
        }

        return (ctrl ? "ctrl+" : "") + (alt ? "alt+" : "") + (shift ? "shift+" : "") + (meta ? "meta+" : "") + name;
    }
}
