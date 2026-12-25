using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>
/// Damaged and hostile files, made from the fixtures by a fixed sequence of edits: every reader either reads the file or
/// refuses it with one of the exceptions it documents, never another (docs/FORMAT.md, "Limits").
/// </summary>
public sealed class CaptureFuzzTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sRvtTests", Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort, as in StreamingCaptureTests.
        }
    }

    private string PathFor(string name) => Path.Combine(_root, name);

    private static readonly string Data = Path.Combine("TestData", "ProjectCapture");

    /// <summary>Each fixture, and the sample in the line layout, as bytes.</summary>
    private static List<(string Name, byte[] Bytes)> Fixtures()
    {
        var fixtures = Directory.GetFiles(Path.Combine(Data, "Versions"), "*.json")
            .Append(Path.Combine(Data, "small.capture.json"))
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => (Path.GetFileName(p), File.ReadAllBytes(p)))
            .ToList();
        var lines = Path.Combine(Path.GetTempPath(), "sRvtTests", Guid.NewGuid().ToString("N") + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(lines)!);
        DocumentCaptureFile.Save(SampleCapture.Populated(), lines);
        fixtures.Add(("sample.lines.json", File.ReadAllBytes(lines)));
        File.Delete(lines);
        return fixtures;
    }

    /// <summary>What a reader may throw for a damaged file; anything else is a bug.</summary>
    private static bool Documented(Exception exception, bool zipped) =>
        exception is JsonException or NotSupportedException || (zipped && exception is IOException or InvalidDataException);

    /// <summary>Every reader of a file. Each reads what it can; a node or shape a fetch could read is read.</summary>
    private Dictionary<string, Action> Readers(string path)
    {
        var output = PathFor("out.json");
        return new Dictionary<string, Action>
        {
            ["Checked stream"] = () => Drain(CaptureLimits.Checked(CanonicalJson.OpenRead(path))),
            ["ReadText"] = () => CanonicalJson.ReadText(path),
            ["Read"] = () => DocumentCaptureFile.Read(path),
            ["DetectKind"] = () => DocumentCaptureFile.DetectKind(CanonicalJson.ReadText(path)),
            ["ValidateFile"] = () => DocumentCaptureValidator.ValidateFile(path),
            ["TryValidateFile"] = () => DocumentCaptureValidator.TryValidateFile(path, out _),
            ["SaveFile"] = () => DocumentCaptureFile.SaveFile(path, output),
            ["Fetch source"] = () =>
            {
                using var source = CaptureFileSource.Open(path, _root);
                foreach (var key in source.Keys().ToList())
                {
                    var node = source.Node(key);
                    foreach (var hash in node?.Geometry?.Shapes.Select(s => s.Shape) ?? [])
                        if (hash is not null) source.Shape(hash);
                }
            },
            ["ValidateText"] = () =>
            {
                // Text a caller hands over: the bytes as UTF-8, which a reader of a file never makes of bad bytes.
                var text = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path));
                DocumentCaptureValidator.ValidateText(text);
            },
        };
    }

    /// <summary>Runs every reader on the bytes; returns the failures that are not documented.</summary>
    private List<string> Undocumented(string name, byte[] bytes, bool zipped = false)
    {
        var path = PathFor(zipped ? "fuzz.json.gz" : "fuzz.json");
        File.WriteAllBytes(path, bytes);
        var failures = new List<string>();
        foreach (var (reader, read) in Readers(path))
        {
            try
            {
                read();
            }
            catch (DecoderFallbackException) when (reader == "ValidateText")
            {
                // Not text, so not an input of ValidateText.
            }
            catch (Exception exception) when (!Documented(exception, zipped))
            {
                failures.Add($"{name}, {reader}: {exception}");
            }
            catch (Exception)
            {
                // Refused as documented.
            }
        }

        if (File.Exists(PathFor("out.json"))) File.Delete(PathFor("out.json"));
        Directory.GetFiles(_root, "sRvt-*").Should().BeEmpty($"{name}: no temporary copy is left");
        return failures;
    }

    private static readonly byte[][] Tokens = new[]
        {
            "\"", "\\", "{", "}", "[", "]", ",", ":", " ", "\n", "NaN", "-Infinity", "Infinity", "1e999", "-0", "0.5e-400",
            new string('9', 70), "\\ud800", "\\udc00", "\\u0000", "\\uZZZZ", "\"\\ud83d\\ude00\"", new string(' ', 5000), "null", "true",
            "\"nodes\":{},", "\"tables\":{},", "\"Tables\":{},", "\"geometry\":[],", "\"kind\":\"project\",", "\"kind\":\"family\",",
            "\"schemaVersion\":2,", "\"schemaVersion\":1,", "\"declarations\":{},", "\"declarations\":{\"types\":{\"A\":{\"x\":\"q\"}}},",
            new string('[', 70), "\"class\":\"X\",", "\"stub\":true,", "{\"kind\":\"ref\",\"ref\":\"nowhere\"}"
        }
        .Select(t => Encoding.UTF8.GetBytes(t))
        .Concat(new[] { new byte[] { 0xFF }, new byte[] { 0xC0, 0xAF }, new byte[] { 0xED, 0xA0, 0x80 }, new byte[] { 0xEF, 0xBB, 0xBF }, new byte[] { 0 }, new byte[] { 0xF4, 0x90, 0x80, 0x80 } })
        .ToArray();

    private static byte[] Mutate(byte[] bytes, Random random)
    {
        var list = new List<byte>(bytes);
        for (var n = random.Next(1, 4); n > 0 && list.Count > 0; n--)
        {
            var at = random.Next(list.Count);
            switch (random.Next(6))
            {
                case 0:
                    list[at] = (byte)random.Next(256);
                    break;
                case 1:
                    list.InsertRange(at, Tokens[random.Next(Tokens.Length)]);
                    break;
                case 2:
                    list.RemoveRange(at, Math.Min(list.Count - at, random.Next(1, 64)));
                    break;
                case 3:
                {
                    var from = random.Next(list.Count);
                    var length = Math.Min(list.Count - from, random.Next(1, 512));
                    list.InsertRange(at, list.GetRange(from, length));
                    break;
                }
                case 4:
                    list.RemoveRange(at, list.Count - at);
                    break;
                default:
                {
                    // A digit becomes another kind of number.
                    var digit = list.FindIndex(at, b => b is >= (byte)'0' and <= (byte)'9');
                    if (digit >= 0) list.InsertRange(digit + 1, Encoding.UTF8.GetBytes(new[] { ".5", "e3", "000000000000000000000", ".0" }[random.Next(4)]));
                    break;
                }
            }
        }

        return list.ToArray();
    }

    [Fact]
    public void Mutated_fixtures_are_read_or_refused_as_documented()
    {
        // A fixed sequence of edits; the clock only ends it early on a slow machine. SRVT_FUZZ_SEED and SRVT_FUZZ_RUNS
        // explore further by hand.
        var seed = int.TryParse(Environment.GetEnvironmentVariable("SRVT_FUZZ_SEED"), out var s) ? s : 20261221;
        var count = int.TryParse(Environment.GetEnvironmentVariable("SRVT_FUZZ_RUNS"), out var c) ? c : 600;
        var random = new Random(seed);
        var fixtures = Fixtures();
        var failures = new List<string>();
        var clock = Stopwatch.StartNew();
        var runs = 0;
        for (var i = 0; i < count && (count != 600 || clock.Elapsed < TimeSpan.FromSeconds(40)); i++, runs++)
        {
            var (name, bytes) = fixtures[i % fixtures.Count];
            var zipped = random.Next(8) == 0;
            var mutated = Mutate(bytes, random);
            failures.AddRange(Undocumented($"#{i} {name}", zipped ? Gzip(mutated) : mutated, zipped));
        }

        failures.Should().BeEmpty();
        runs.Should().BeGreaterThan(50, "the test must have run");
    }

    [Fact]
    public void A_fixture_cut_at_every_byte_is_refused_as_documented()
    {
        var failures = new List<string>();
        foreach (var name in new[] { "v1.capture.json", "v2.capture.json" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(Data, "Versions", name));
            for (var length = 0; length < bytes.Length; length++)
                failures.AddRange(Undocumented($"{name} cut at {length}", bytes.Take(length).ToArray()));
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public void Concatenated_gzip_members_and_trailing_data_are_refused()
    {
        var v2 = File.ReadAllBytes(Path.Combine(Data, "Versions", "v2.capture.json"));
        var path = PathFor("two.json.gz");
        File.WriteAllBytes(path, Gzip(v2).Concat(Gzip(v2)).ToArray());
        Undocumented("two members", File.ReadAllBytes(path), zipped: true).Should().BeEmpty();
        FluentActions.Invoking(() => DocumentCaptureFile.Read(path)).Should().Throw<IOException>().WithMessage("The file holds several gzip members joined together*");

        File.WriteAllBytes(path, Gzip(v2).Concat(new byte[] { 1, 2, 3 }).ToArray());
        Undocumented("trailing bytes", File.ReadAllBytes(path), zipped: true).Should().BeEmpty();
    }

    // ---- the checks of the text, a byte at a time ----

    public static TheoryData<string> Texts() => new(TextCases.Keys.OrderBy(k => k, StringComparer.Ordinal));

    /// <summary>Texts whose tokens a small buffer splits anywhere: escapes, surrogate pairs, UTF-8 sequences, numbers, words.</summary>
    private static readonly Dictionary<string, string> TextCases = new()
    {
        ["v1"] = File.ReadAllText(Path.Combine(Data, "Versions", "v1.capture.json")),
        ["v2"] = File.ReadAllText(Path.Combine(Data, "Versions", "v2.capture.json")),
        ["escapes"] = "{\"a\\\"b\":\"\\u00e9\\ud83d\\ude00\\n\\/\\\\\",\"\u00e9\u20ac\ud83d\ude00\":[-0.5e-3,1E+2,0,true,false,null,{}]}",
        ["half pair"] = "{\"a\":\"\\ud83d x\"}",
        ["long number"] = "{\"a\":" + new string('1', 65) + "}",
        ["deep"] = "{\"a\":" + new string('[', 65) + new string(']', 65) + "}",
        ["deep at the limit"] = new string('[', 64) + new string(']', 64),
        ["empty arrays"] = "{\"a\":[" + string.Join(",", Enumerable.Repeat("[[],[[]]]", 2000)) + "]}",
        ["twice"] = "{\"a\":{\"b\":1,\"c\":2,\"b\":3}}",
        ["white space"] = "{" + new string(' ', 4097) + "}",
        ["trailing"] = "{} x",
        ["NaN"] = "{\"a\":-NaN}",
        ["cut"] = "{\"a\":[1,2",
        ["control"] = "{\"a\":\"\u0001\"}",
    };

    [Theory]
    [MemberData(nameof(Texts))]
    public void The_checks_of_the_text_say_the_same_whatever_the_reads_split(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(TextCases[name]);
        var whole = Outcome(() => Drain(CaptureLimits.Checked(new MemoryStream(bytes))));

        foreach (var size in new[] { 1, 2, 3, 5, 7, 64 })
            Outcome(() => Drain(CaptureLimits.Checked(new Trickle(bytes, size)), size)).Should().Be(whole, $"reads of {size} byte(s)");
    }

    [Fact]
    public void A_key_longer_than_a_text_may_be_is_refused()
    {
        var read = () => Drain(CaptureLimits.Checked(new CaptureBoundsTests.Generated("{\"nodes\":{\"", (byte)'k', CaptureLimits.MaxStringBytes + 1, "\":{}}}")));
        read.Should().Throw<JsonException>().WithMessage("A text in the document is longer than 16 MiB at byte *");
    }

    // ---- the checked stream reads ahead on another thread ----

    /// <summary>A document of about 6 MiB, well past what one read ahead takes.</summary>
    private static byte[] LongDocument(string end = "]") =>
        Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Range(0, 400_000).Select(i => "{\"k\":" + i + "}")) + end);

    [Fact]
    public void The_checked_stream_hands_out_every_byte_as_it_is()
    {
        var bytes = LongDocument();
        using var read = new MemoryStream();
        using (var stream = CaptureLimits.Checked(new MemoryStream(bytes)))
        {
            var buffer = new byte[12_345];
            int n;
            while ((n = stream.Read(buffer, 0, buffer.Length)) > 0) read.Write(buffer, 0, n);
        }

        read.ToArray().Should().Equal(bytes);
    }

    [Fact]
    public void A_refusal_far_into_the_text_comes_after_every_byte_before_it_and_no_byte_after()
    {
        var bytes = LongDocument("] x");
        var failing = bytes.Length - 1;
        var received = new MemoryStream();
        var read = () =>
        {
            using var stream = CaptureLimits.Checked(new MemoryStream(bytes));
            var buffer = new byte[4096];
            int n;
            while ((n = stream.Read(buffer, 0, buffer.Length)) > 0) received.Write(buffer, 0, n);
        };

        read.Should().Throw<JsonException>().WithMessage($"The document goes on after its end at byte {failing}*");
        var got = received.ToArray();
        got.Length.Should().BeLessThan(failing, "the chunk that holds the refused byte is not handed out");
        got.Length.Should().BeGreaterThan(failing - (1 << 17), "every chunk before it is");
        got.Should().Equal(bytes.Take(got.Length));
    }

    [Fact]
    public void Disposing_the_checked_stream_ends_its_reading_ahead_before_the_source_is_disposed()
    {
        for (var run = 0; run < 20; run++)
        {
            var source = new Watched(LongDocument());
            var stream = CaptureLimits.Checked(source);
            stream.Read(new byte[10], 0, 10).Should().BeGreaterThan(0);
            stream.Dispose();

            source.ReadsInFlight.Should().Be(0, "no read of the source runs once the stream is disposed");
            source.Disposed.Should().BeTrue();
            var reads = source.Reads;
            System.Threading.Thread.Sleep(20);
            source.Reads.Should().Be(reads, "nothing reads the source after the stream is disposed");
            source.Overlapped.Should().BeFalse("one read of the source at a time");
            FluentActions.Invoking(() => stream.Read(new byte[10], 0, 10)).Should().Throw<ObjectDisposedException>();
        }
    }

    /// <summary>A source that records how it is read, and refuses a read once disposed.</summary>
    private sealed class Watched(byte[] bytes) : MemoryStream(bytes)
    {
        private int _inFlight;

        public int ReadsInFlight => System.Threading.Volatile.Read(ref _inFlight);
        public int Reads;
        public bool Overlapped;
        public bool Disposed;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (System.Threading.Interlocked.Increment(ref _inFlight) > 1) Overlapped = true;
            try
            {
                if (Disposed) throw new ObjectDisposedException(nameof(Watched));
                System.Threading.Interlocked.Increment(ref Reads);
                System.Threading.Thread.SpinWait(200);
                return base.Read(buffer, offset, count);
            }
            finally
            {
                System.Threading.Interlocked.Decrement(ref _inFlight);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (ReadsInFlight > 0) Overlapped = true;
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private static string Outcome(Action read)
    {
        try
        {
            read();
            return "read";
        }
        catch (JsonException exception)
        {
            return exception.Message;
        }
    }

    // ---- helpers ----

    private static byte[] Gzip(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(bytes, 0, bytes.Length);
        return output.ToArray();
    }

    private static void Drain(Stream stream, int size = 1 << 16)
    {
        using (stream)
        {
            var buffer = new byte[size];
            while (stream.Read(buffer, 0, buffer.Length) > 0)
            {
            }
        }
    }

    /// <summary>Gives at most a few bytes a read, so that every token is split somewhere.</summary>
    private sealed class Trickle(byte[] bytes, int size) : Stream
    {
        private int _at;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(Math.Min(count, size), bytes.Length - _at);
            Buffer.BlockCopy(bytes, _at, buffer, offset, n);
            _at += n;
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
