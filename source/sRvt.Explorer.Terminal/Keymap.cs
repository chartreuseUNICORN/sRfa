using System.Text.Json;

namespace sRvt.Explorer.Terminal;

/// <summary>Finds the commands for keys, by the bindings of the user. The rules are those of <c>web/commands.js</c>.</summary>
internal sealed class Keymap(IReadOnlyList<Keybinding> bindings)
{
    /// <summary>The parts of the program that can have the keys. A binding that names none does not reach into the last two.</summary>
    private static readonly string[] Zones = ["view", "map", "filter", "find", "help", "command"];

    /// <summary>In which the next key of a sequence must come.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    private (IReadOnlyList<string> Keys, DateTime At)? _begun;

    /// <param name="contexts">The names in a <c>when</c> that hold.</param>
    /// <param name="run">Does a command. False when it does not apply now; the next binding that fits is then tried.</param>
    /// <returns>Whether the key was used.</returns>
    public bool Press(string key, IReadOnlySet<string> contexts, Func<string, JsonElement?, bool> run)
    {
        var before = _begun is { } begun && DateTime.UtcNow - begun.At < Pause ? begun.Keys : [];
        _begun = null;
        foreach (var keys in before.Count > 0 ? new[] { [.. before, key], new[] { key } } : [[key]])
        {
            foreach (var binding in bindings.Reverse().Where(b => b.Keys.Take(keys.Length).SequenceEqual(keys) && Applies(b, key, contexts)))
            {
                if (binding.Keys.Count > keys.Length)
                {
                    _begun = (keys, DateTime.UtcNow);
                    return true;
                }

                if (run(binding.Command, binding.Args))
                    return true;
            }
        }

        return false;
    }

    /// <summary>The keys of a command as people write them, without those that a later binding took or that only the page has.</summary>
    public IReadOnlyList<string> KeysOf(string command)
    {
        var keys = bindings.Where((b, i) => b.Command == command && !b.When.Contains("map") && !b.When.Contains("!terminal")
                && !bindings.Skip(i + 1).Any(o => o.Command != command && o.Keys.SequenceEqual(b.Keys) && o.When.SequenceEqual(b.When)))
            .Select(b => string.Join(b.Keys.All(k => k.Length == 1) ? "" : " ", b.Keys)).Distinct().ToList();
        // Ctrl+1 to Ctrl+9 as one.
        return keys.Count > 3 && keys.All(k => char.IsAsciiDigit(k[^1]))
            ? keys.GroupBy(k => k[..^1]).Select(g => $"{g.First()}-{g.Last()[^1]}").ToList() : keys;
    }

    private static bool Applies(Keybinding binding, string key, IReadOnlySet<string> contexts)
    {
        var named = binding.When.Any(w => w == "typing" || Zones.Contains(w));
        if (!named && (contexts.Contains("help") || contexts.Contains("command")))
            return false;
        // A text field keeps its letters and arrows, unless the binding is for that field.
        if (!named && contexts.Contains("typing") && key != "escape" && !key.StartsWith("ctrl+", StringComparison.Ordinal) && !key.StartsWith("alt+", StringComparison.Ordinal)
            && !(key.Length > 1 && key[0] == 'f' && char.IsAsciiDigit(key[1])))
            return false;
        return binding.When.All(w => w[0] == '!' ? !contexts.Contains(w[1..]) : contexts.Contains(w));
    }

    /// <summary>A key in the form of <see cref="KeySequence"/>. Null for one without a name.</summary>
    public static string? NameOf(ConsoleKeyInfo key)
    {
        var (ctrl, alt, shift) = (key.Modifiers.HasFlag(ConsoleModifiers.Control), key.Modifiers.HasFlag(ConsoleModifiers.Alt), key.Modifiers.HasFlag(ConsoleModifiers.Shift));
        var printed = key.KeyChar > ' ' && !char.IsControl(key.KeyChar);
        // Ctrl and Alt together type a sign on many keyboards.
        if (printed && ctrl == alt)
            return key.KeyChar.ToString();

        var name = key.Key switch
        {
            ConsoleKey.Enter => "enter", ConsoleKey.Escape => "escape", ConsoleKey.Backspace => "backspace", ConsoleKey.Tab => "tab", ConsoleKey.Spacebar => "space",
            ConsoleKey.UpArrow => "up", ConsoleKey.DownArrow => "down", ConsoleKey.LeftArrow => "left", ConsoleKey.RightArrow => "right",
            ConsoleKey.PageUp => "pageup", ConsoleKey.PageDown => "pagedown", ConsoleKey.Home => "home", ConsoleKey.End => "end",
            ConsoleKey.Insert => "insert", ConsoleKey.Delete => "delete", ConsoleKey.OemPeriod => ".", ConsoleKey.OemComma => ",",
            >= ConsoleKey.A and <= ConsoleKey.Z => ((char)('a' + (key.Key - ConsoleKey.A))).ToString(),
            >= ConsoleKey.D0 and <= ConsoleKey.D9 => ((char)('0' + (key.Key - ConsoleKey.D0))).ToString(),
            >= ConsoleKey.F1 and <= ConsoleKey.F24 => $"f{key.Key - ConsoleKey.F1 + 1}",
            _ when printed => key.KeyChar.ToString(),
            _ => null
        };
        // A terminal that sends Ctrl+h as the old Backspace: the key was one of the two, and going back is the harmless one.
        if (name is null or "backspace")
            return name;
        if (alt && printed && char.IsUpper(key.KeyChar))
            shift = true;
        if (name.Length == 1 && !char.IsAsciiLetter(name[0]))
            shift = false;
        return (ctrl ? "ctrl+" : "") + (alt ? "alt+" : "") + (shift ? "shift+" : "") + name;
    }
}
