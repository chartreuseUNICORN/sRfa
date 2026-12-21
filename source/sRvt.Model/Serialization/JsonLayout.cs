using System.IO;
using System.Text;

namespace sRvt.Serialization;

/// <summary>
/// Changes the white space of JSON text and nothing else, so fields nobody here knows, the order, the text of
/// numbers and the escapes all stay. The two layouts are those of <see cref="CanonicalJson"/>.
/// </summary>
internal static class JsonLayout
{
    /// <param name="json">Well-formed JSON. That is not checked.</param>
    /// <param name="destination">Gets UTF-8 without a byte-order mark, ending in one LF. Left open.</param>
    /// <param name="indented">Two spaces for each level, or no white space at all.</param>
    public static void Write(string json, Stream destination, bool indented)
    {
        using var reader = new StringReader(json);
        Write(reader, destination, indented);
    }

    /// <summary>As the other overload, reading the JSON a part at a time.</summary>
    public static void Write(TextReader json, Stream destination, bool indented)
    {
        using var writer = new StreamWriter(destination, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 64 * 1024, leaveOpen: true);
        var depth = 0;
        int read;
        while ((read = json.Read()) >= 0)
        {
            var c = (char)read;
            switch (c)
            {
                case ' ' or '\t' or '\r' or '\n':
                    break;

                case '"':
                    writer.Write(c);
                    do
                    {
                        c = Next();
                        writer.Write(c);
                        if (c == '\\') writer.Write(Next());
                    } while (c != '"');
                    break;

                case '{' or '[':
                    writer.Write(c);
                    while (json.Peek() is ' ' or '\t' or '\r' or '\n') json.Read();
                    if (json.Peek() is '}' or ']')
                    {
                        writer.Write(Next());
                        break;
                    }

                    depth++;
                    NewLine();
                    break;

                case '}' or ']':
                    depth--;
                    NewLine();
                    writer.Write(c);
                    break;

                case ',':
                    writer.Write(c);
                    NewLine();
                    break;

                case ':':
                    writer.Write(c);
                    if (indented) writer.Write(' ');
                    break;

                default:
                    writer.Write(c);
                    break;
            }
        }

        writer.Write('\n');

        char Next() => json.Read() is var next and >= 0 ? (char)next : throw new EndOfStreamException("The JSON ends inside a value.");

        void NewLine()
        {
            if (!indented) return;
            writer.Write('\n');
            for (var level = 0; level < depth; level++) writer.Write("  ");
        }
    }
}
