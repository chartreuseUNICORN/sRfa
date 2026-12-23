using System.Text.RegularExpressions;

namespace sRvt.Explorer.Browsing;

/// <summary>The pattern of a jump to a row. The rules are those of <c>container.js</c>.</summary>
internal sealed partial class RowPattern
{
    /// <summary>For one text, when the pattern is one that can take very long.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(50);

    private readonly Regex _regex;

    private RowPattern(string text, Regex regex) => (Text, _regex) = (text, regex);

    public string Text { get; }

    /// <summary>Null when the text is empty or no regular expression. As in vim with smartcase, a capital makes the case matter.</summary>
    public static RowPattern? Parse(string text)
    {
        if (text == "")
            return null;
        // Without an escaped letter, as \W is no capital.
        var options = RegexOptions.CultureInvariant | (Escaped().Replace(text, "").Any(char.IsUpper) ? RegexOptions.None : RegexOptions.IgnoreCase);
        try
        {
            try
            {
                return new RowPattern(text, new Regex(text, options | RegexOptions.NonBacktracking));
            }
            catch (NotSupportedException)
            {
                // It looks around or back.
                return new RowPattern(text, new Regex(text, options, Longest));
            }
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Whether it is in one of the texts of a row. Each by itself, so that ^ and $ are the ends of a name or a value.</summary>
    public bool IsIn(Row row) => new[] { row.Name, row.Text, row.Hint }.Any(t => !string.IsNullOrEmpty(t) && Is(() => _regex.IsMatch(t)));

    /// <summary>Where it is in a text.</summary>
    public IReadOnlyList<(int Start, int End)> In(string text)
    {
        var found = new List<(int, int)>();
        Is(() =>
        {
            found.AddRange(_regex.Matches(text).Where(m => m.Length > 0).Select(m => (m.Index, m.Index + m.Length)));
            return true;
        });
        return found;
    }

    private static bool Is(Func<bool> test)
    {
        try
        {
            return test();
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"\\.")]
    private static partial Regex Escaped();
}
