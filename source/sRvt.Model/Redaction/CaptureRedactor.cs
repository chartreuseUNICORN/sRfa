// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using sRvt.Identity;
using sRvt.Serialization;

namespace sRvt;

/// <summary>
/// Produces a copy of a <see cref="DocumentCapture"/> without the fields a
/// <see cref="RedactionPolicy"/> names.
/// </summary>
/// <remarks>
/// <para>
/// <b>Known fields only.</b> Notes, descriptions, names and geometry can identify a project and
/// are not examined beyond the sweep below. docs/REDACTION.md lists what is and is not covered.
/// </para>
/// <para>
/// <b>Visible.</b> A replaced value becomes <c>denied</c> with reason <see cref="Redacted"/>, a
/// replaced envelope field or node name becomes that word, and <see cref="DocumentCapture.Warnings"/>
/// ends with one entry naming the categories: <c>redacted: client, location</c>. A covered slot is
/// marked even when it was blank, so a mark does not say whether there was a value. Nothing derived
/// from a removed value is recorded.
/// </para>
/// <para>
/// <b>The sweep.</b> One value is often typed into several places, so a value removed under a rule
/// with <see cref="RedactionRule.Sweep"/> is also removed elsewhere. In the graph that means a string
/// value, display string or node name whose <b>whole</b> text it is: removing every text that contains
/// "Steel" because a client is called Steel would destroy unrelated data. A file name is specific
/// enough to look for inside a longer text (<c>Tower.rvt : 2 : location X</c>), but only with its
/// extension, except in the node it names.
/// </para>
/// <para>
/// <b>Link texts.</b> A capture writes a reference into a linked file as a text with the name and the class of
/// the element, <c>(7)Tower.rvt &lt;RevitLinkType&gt;</c>. The name in it counts as a whole text, and as the name of a
/// node of that class, because the element itself can be in the linked file only.
/// </para>
/// <para>
/// <see cref="DocumentCapture.Source"/> and the warnings are prose nothing is rebuilt from, so there
/// every occurrence is cut out, inside longer words and API names too. Enum members, type ids, refs
/// and dictionary keys are structure and are never swept, except a key that is a link text.
/// </para>
/// </remarks>
public static class CaptureRedactor
{
    /// <summary>
    /// The <see cref="ValueNode.Reason"/> of a replaced value, and the text of a replaced envelope
    /// field or node name. Wire format: never rename it.
    /// </summary>
    public const string Redacted = "redacted";

    private const string MarkerPrefix = Redacted + ": ";

    /// <summary>Shorter values ("42", "JS") equal too much unrelated text to sweep the graph for; in prose they go as whole words.</summary>
    private const int MinimumSweepLength = 3;

    /// <summary>
    /// A place on some machine, anywhere in the text. Library texture paths are relative
    /// (<c>1\mats\steel.png</c>) and web addresses are not paths; neither matches.
    /// </summary>
    private static readonly Regex AbsolutePath = new(
        string.Join("|",
            @"(?<![A-Za-z0-9])[A-Za-z]:[\\/]",                        // C:\ or C:/
            @"(?<!\\)\\\\[^\\/\s]+[\\/][^\\/\s]",                    // \\server\share, whatever precedes it
            @"(?<![A-Za-z0-9\\])\\\\[^\\/\s]",                       // \\server
            @"(?<![A-Za-z0-9:/])//[^/\s]+/[^/\s]",                   // //server/share, not the one in https://
            @"(?<![^\s|;,""'(=<>:])\\[^\\/\s]+\\[^\\/\s]",           // \folder\file from the root of a drive
            @"(?<=[\[{])\\[^\\/\s\[\]{}]+\\[^\\/\s\[\]{}]",       // the same in brackets
            @"\\(?:Users|home|Documents and Settings)\\",           // ..\..\Users\name
            @"(?<![A-Za-z0-9./])/(?:Users|home)/",                   // /home/name
            @"%[A-Za-z_]+%[\\/]",                                    // %APPDATA%\
            @"(?<!\bhttps?|\bftp)://"),                              // RSN://, BIM 360://, file://
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Extension = new(
        @"\.(?=[0-9]*[A-Za-z])[A-Za-z0-9]{2,}$", RegexOptions.CultureInvariant);

    /// <summary>In a workshared model each user has a default 3D view, <c>{3D - ada}</c>. Copies add to the name.</summary>
    private static readonly Regex UserView = new(
        @"(?<before>\{3D\s*-\s*)(?<user>[^\s}][^}\r\n]*)\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Between the file name, the number and the location in the name of a link instance.</summary>
    private const string PartSeparator = " : ";

    /// <summary>
    /// The text a capture writes for a link or an element in one, <c>(ElementId)Name &lt;Class&gt;</c>. A name can have
    /// any character, also brackets, so it goes on to the last <c>&lt;Class&gt;</c>.
    /// </summary>
    private static readonly Regex LinkText = new(
        @"\A\s*\(-?[0-9]+\)(?<name>.*) <(?<class>[^\s<>]+)>\s*\z", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>A mark anywhere in the key of a category: a file name can go from the middle of a name.</summary>
    private static readonly Regex AnyMarkInKey = new(
        @"(?<![\p{L}\p{N}])" + Redacted + @"(?:#[0-9]+)*(?![\p{L}\p{N}])", RegexOptions.CultureInvariant);

    /// <summary>One name in the key of a category, after it was removed.</summary>
    private static readonly Regex MarkInKey = new(@"(?<=/)" + Redacted + @"(?:#[0-9]+)*(?=/|$)", RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether the warnings say that <paramref name="capture"/> was redacted. Only then does
    /// <see cref="Redacted"/> in it stand for an unknown text: an object can have that name.
    /// </summary>
    internal static bool IsMarked(DocumentCapture capture) =>
        capture.Warnings?.Any(w => TryReadMarker(w, out _)) == true;

    /// <summary>Whether a name in a redacted capture is the mark, or has it in place of a user.</summary>
    internal static bool IsMarkedName(string? name) =>
        name is not null && (name == Redacted || UserView.Matches(name).Cast<Match>().Any(m => m.Groups["user"].Value == Redacted));

    /// <summary>
    /// Whether a ref in a redacted capture is the key of a category that lost its name or a parent's.
    /// The marks are numbered in the order of the names in that capture, so in another one the same key
    /// can be another category.
    /// </summary>
    internal static bool IsMarkedKey(string? key) =>
        key is not null && key.StartsWith(CategoryKey, StringComparison.Ordinal) && AnyMarkInKey.IsMatch(key);

    private const string CategoryKey = "Category:";

    /// <summary>
    /// A redacted copy of <paramref name="capture"/>, which is not changed. Redacting the result
    /// again with the same arguments gives identical bytes; redacting it with other categories adds
    /// them to the one entry in the warnings. A capture that passes
    /// <see cref="DocumentCaptureValidator"/> still does afterwards.
    /// </summary>
    /// <param name="capture">The capture to copy.</param>
    /// <param name="policy">Null for <see cref="RedactionPolicy.LoadDefault"/>.</param>
    /// <param name="categories">The categories to redact; null for every category the policy has.</param>
    /// <exception cref="NotSupportedException">
    /// Another document kind or schema version, which may hold sensitive slots this pass does not know.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="categories"/> is empty or names one the policy has no rule for.
    /// </exception>
    /// <exception cref="FormatException">The policy is invalid.</exception>
    public static DocumentCapture Redact(
        DocumentCapture capture, RedactionPolicy? policy = null, IEnumerable<string>? categories = null) =>
        Redact(capture, policy, categories, out _);

    /// <summary>As the other overload.</summary>
    /// <param name="counts">How much was removed, for a report. It holds no text of the capture.</param>
    public static DocumentCapture Redact(
        DocumentCapture capture, RedactionPolicy? policy, IEnumerable<string>? categories, out RedactionCounts counts)
    {
        if (capture is null) throw new ArgumentNullException(nameof(capture));

        if (capture.Kind != DocumentKinds.Project || capture.SchemaVersion != SchemaVersions.DocumentCaptureCurrent)
        {
            throw new NotSupportedException(
                $"redaction supports document kind '{DocumentKinds.Project}', schema version "
                + $"{SchemaVersions.DocumentCaptureCurrent}; this capture declares something else.");
        }

        policy ??= RedactionPolicy.LoadDefault();
        policy.Check();

        var available = new HashSet<string>(policy.Rules.Select(r => r.Category!), StringComparer.Ordinal);
        var chosen = categories is null ? available : new HashSet<string>(categories, StringComparer.Ordinal);
        if (chosen.Count == 0)
            throw new ArgumentException("no redaction category was given.");
        foreach (var category in chosen)
        {
            if (!available.Contains(category))
            {
                throw new ArgumentException(
                    $"unknown redaction category '{category}'; the policy has {string.Join(", ", available.OrderBy(c => c, StringComparer.Ordinal))}.");
            }
        }

        var copy = Copy(capture);
        var pass = new Pass(policy, chosen);
        pass.Run(copy);
        counts = new RedactionCounts(
            chosen.ToDictionary(c => c, c => pass.Counts.TryGetValue(c, out var n) ? n : 0, StringComparer.Ordinal), pass.Repeats);
        NameCategories(copy, chosen, c => available.Contains(c) && ChangesNothing(copy, policy, c));
        return copy;
    }

    /// <summary>
    /// One last entry in the warnings for every category redacted, now or before. Any file can
    /// contain such an entry, so an earlier claim is repeated only when it <paramref name="holds"/>.
    /// </summary>
    private static void NameCategories(DocumentCapture capture, HashSet<string> chosen, Func<string, bool> holds)
    {
        var applied = new HashSet<string>(chosen, StringComparer.Ordinal);
        foreach (var warning in capture.Warnings)
        {
            if (TryReadMarker(warning, out var claimed))
                applied.UnionWith(claimed.Except(applied).Distinct().Where(holds).ToList());
        }

        var warnings = capture.Warnings
            .Where(w => !TryReadMarker(w, out var claimed) || !applied.IsSupersetOf(claimed))
            .Select(w => TryReadMarker(w, out _) ? Redacted : w)
            .ToList();
        warnings.Add(MarkerPrefix + string.Join(", ", applied.OrderBy(c => c, StringComparer.Ordinal)));
        capture.Warnings = warnings;
    }

    /// <summary>Whether <paramref name="category"/> finds nothing left to do, blank fields that are not marked included.</summary>
    private static bool ChangesNothing(DocumentCapture capture, RedactionPolicy policy, string category)
    {
        var before = Digest(capture);
        var copy = Copy(capture);
        new Pass(policy, new HashSet<string>(StringComparer.Ordinal) { category }).Run(copy);
        return Digest(copy).SequenceEqual(before);
    }

    /// <summary>
    /// A deep copy, through canonical JSON without indentation: the bytes once, rather than the text and the
    /// tree that sorts it, which for a large capture is several times the graph (issue 20).
    /// </summary>
    private static DocumentCapture Copy(DocumentCapture capture)
    {
        using var bytes = new MemoryStream();
        CanonicalJson.Write(capture, bytes, indented: false);
        bytes.Position = 0;
        return JsonDependencies.Guard(() => JsonSerializer.Deserialize<DocumentCapture>(bytes, CanonicalJson.Options.DeserializeOptions))
               ?? throw new JsonException("Deserialization returned null.");
    }

    /// <summary>The SHA-256 of the canonical JSON of a capture, which is equal exactly when the text is.</summary>
    private static byte[] Digest(DocumentCapture capture)
    {
        using var sha = SHA256.Create();
        using (var hashing = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write))
            CanonicalJson.Write(capture, hashing, indented: false);
        return sha.Hash!;
    }

    private static bool TryReadMarker(string? warning, out string[] categories)
    {
        categories = Array.Empty<string>();
        if (warning is null || !warning.StartsWith(MarkerPrefix, StringComparison.Ordinal))
            return false;

        categories = warning.Substring(MarkerPrefix.Length).Split(new[] { ", " }, StringSplitOptions.None);
        return categories.All(c => RedactionCategories.All.Contains(c));
    }

    private sealed class Pass
    {
        private readonly Dictionary<string, RedactionRule> _rules = new(StringComparer.Ordinal);
        private readonly HashSet<string> _ignored;
        private readonly bool _redactPaths;
        private readonly RedactionRule? _drawingRule;
        private readonly RedactionRule? _userRule;

        /// <summary>Swept values, normalized by <see cref="Normalize"/>: what a whole text is compared with.</summary>
        private readonly HashSet<string> _values = NewSet();

        /// <summary>Swept file names that have an extension: looked for inside any text.</summary>
        private readonly HashSet<string> _files = NewSet();

        /// <summary>Everything swept, file names without extension included: cut out of prose.</summary>
        private readonly HashSet<string> _prose = NewSet();

        /// <summary>Swept file names, without extension and as they were: what the name in a link text is compared with.</summary>
        private readonly HashSet<string> _linkNames = NewSet();

        /// <summary>The file names a node itself carries, without extension: looked for inside that node.</summary>
        private readonly Dictionary<Node, HashSet<string>> _own = new();

        private readonly Lazy<List<Regex>> _prosePatterns;

        /// <summary>Old to new key of every category node whose key named something that was removed.</summary>
        private readonly Dictionary<string, string> _renamedNodes = new(StringComparer.Ordinal);

        /// <summary>The categories whose own name is a drawing's: that of the file, or a layer named after another file.</summary>
        private readonly HashSet<Node> _drawings = new();

        /// <summary>The built-in categories. Their names are Revit's own words, whatever else is called the same.</summary>
        private readonly HashSet<Node> _builtIn = new();

        /// <summary>The names of those.</summary>
        private readonly HashSet<string> _vocabulary = NewSet();

        /// <summary>Whether the geometry of a node was dropped.</summary>
        private bool _unplaced;

        /// <summary>Old to new key of every shape that a text was removed from, or the mark if it is gone.</summary>
        private readonly Dictionary<string, string> _renamed = new(StringComparer.Ordinal);

        private Regex? _filePattern;
        private Regex? _ownPattern;

        /// <summary>The name a rule removes from the node being redacted. Its parameters can repeat it under a key every element has.</summary>
        private string? _ownName;

        public Pass(RedactionPolicy policy, HashSet<string> categories)
        {
            _ignored = new HashSet<string>(policy.SweepIgnore.Select(Normalize), StringComparer.OrdinalIgnoreCase) { Redacted };

            foreach (var rule in policy.Rules.Where(r => categories.Contains(r.Category!)))
                _rules.Add(rule.Selector(out _)!, rule);

            _prosePatterns = new Lazy<List<Regex>>(ProsePatterns);
            _redactPaths = Rule("text " + RedactionRule.AbsolutePath) is not null;
            _drawingRule = Rule("text " + RedactionRule.DrawingCategory);
            _userRule = Rule("text " + RedactionRule.UserView);
        }

        /// <summary>Fields marked or dropped under a rule, and texts removed for a path in them, by category.</summary>
        public Dictionary<string, int> Counts { get; } = new(StringComparer.Ordinal);

        /// <summary>Texts removed because they repeat a removed value.</summary>
        public int Repeats { get; private set; }

        private void Count(RedactionRule rule) => Count(rule.Category!);

        private void Count(string category) =>
            Counts[category] = Counts.TryGetValue(category, out var n) ? n + 1 : 1;

        public void Run(DocumentCapture capture)
        {
            var nodes = (capture.Nodes ?? new Dictionary<string, Node>()).Values.Where(n => n is not null).ToList();

            foreach (var pair in capture.Nodes ?? new Dictionary<string, Node>())
            {
                if (pair.Value is null || !pair.Key.StartsWith(BuiltInRefs.CategoryPrefix, StringComparison.Ordinal) || !BuiltInRefs.IsBuiltIn(pair.Key)) continue;
                _builtIn.Add(pair.Value);
                if (!string.IsNullOrWhiteSpace(pair.Value.Name)) _vocabulary.Add(Normalize(pair.Value.Name!));
            }

            // Every swept value first: it can be repeated in a node that comes before its own.
            var shapes = capture.Geometry ?? new Dictionary<string, GeometryBlob>();
            foreach (var node in nodes)
            {
                _own[node] = NewSet();
                Sweep(Rule("nodeName " + SimpleName(node.Class)), node.Name, node);
                SweepText(node.Name);
                CollectMembers(node.Class, node.Members, node);
                foreach (var parameter in Parameters(node))
                {
                    var rule = RuleFor(parameter);
                    Sweep(rule, parameter.Value, node);
                    Sweep(rule, parameter.Display, node);
                    SweepText(parameter.Display);
                    Collect(parameter.Value, node);
                }
            }
            foreach (var primitive in shapes.Values.SelectMany(TypeUses.Primitives))
                CollectMembers(primitive.Type, primitive.Members, null);
            Sweep(Rule("envelope source"), capture.Source, null);
            SweepText(capture.Source);
            foreach (var warning in capture.Warnings ?? new List<string>()) SweepText(warning);
            var drawings = Drawings(capture);

            _filePattern = FileNames();
            RenameCategories(capture, drawings);
            foreach (var node in nodes)
            {
                _ownPattern = WholeWords(_own[node]);
                _ownName = string.IsNullOrWhiteSpace(node.Name) || node.Name == Redacted
                    || (Rule("nodeName " + SimpleName(node.Class)) is null && !_drawings.Contains(node))
                    ? null
                    : Normalize(node.Name!);
                RedactNode(node);
            }
            _ownPattern = null;
            _ownName = null;
            var dropped = DropUnused(shapes, nodes);
            RedactShapes(shapes, nodes);
            // Unless another shape has become the same one, which puts the key back in the file.
            foreach (var key in dropped.Where(key => !shapes.ContainsKey(key)))
                _renamed[key] = Redacted;

            RedactSource(capture);
            RedactScope(capture.Scope);
            RedactWarnings(capture);
            RedactTypes(capture);
            foreach (var area in capture.Coverage?.NotCaptured ?? new List<NotCapturedArea>())
            {
                // Fixed text from the scope manifest, so like a reason it is not swept: a gap in a
                // sentence anyone can look up would say what was removed.
                if (IsPath(area?.Area)) area!.Area = Redacted;
                if (IsPath(area?.Reason)) area!.Reason = Redacted;
            }
        }

        // ---- rules ----

        private RedactionRule? Rule(string selector) => _rules.TryGetValue(selector, out var rule) ? rule : null;

        private RedactionRule? RuleFor(string? type, string member) => Rule("member " + SimpleName(type) + "." + member);

        /// <summary>
        /// The rule that removes the name of the element a link text names, by the class in the text. For some
        /// classes, such as <c>ProjectInfo</c>, the policy has only the member that gives the name.
        /// </summary>
        private RedactionRule? LinkTextRule(string? text) =>
            TryReadLinkText(text, out _, out var type)
                ? Rule("nodeName " + SimpleName(type)) ?? RuleFor(type, nameof(Node.Name))
                : null;

        private RedactionRule? RuleFor(ParameterEntry parameter)
        {
            var kind = "parameter " + parameter.Kind + " ";
            var key = parameter.Key ?? "";
            return Rule(kind + key) ?? Rule(kind + TypeUses.WithoutRepeatSuffix(key));
        }

        private static string? SimpleName(string? type) => type?.Substring(type.LastIndexOf('.') + 1);

        private static bool TryReadLinkText(string? text, out string name, out string type)
        {
            var match = text is null ? Match.Empty : LinkText.Match(text);
            name = match.Groups["name"].Value;
            type = match.Groups["class"].Value;
            return match.Success;
        }

        private static IEnumerable<ParameterEntry> Parameters(Node node) =>
            (node.Parameters ?? new List<ParameterEntry>()).Where(p => p is not null);

        // ---- collecting swept values ----

        private void CollectMembers(string? type, Dictionary<string, ValueNode>? members, Node? node)
        {
            foreach (var member in members ?? new Dictionary<string, ValueNode>())
            {
                Sweep(RuleFor(type, member.Key), member.Value, node);
                Collect(member.Value, node);
            }
        }

        private void Collect(ValueNode? value, Node? node)
        {
            if (value is null) return;
            if (IsText(value)) SweepText(value.AsString);
            CollectMembers(value.TypeName, value.Members, node);
            foreach (var item in value.Items ?? new List<ValueNode>()) Collect(item, node);
            foreach (var entry in value.Entries ?? new Dictionary<string, ValueNode>())
            {
                SweepText(entry.Key);
                Collect(entry.Value, node);
            }
        }

        private void Sweep(RedactionRule? rule, ValueNode? value, Node? node)
        {
            if (rule?.Sweep is null || value is null) return;
            if (IsText(value)) Sweep(rule, value.AsString, node);
            foreach (var member in value.Members ?? new Dictionary<string, ValueNode>()) Sweep(rule, member.Value, node);
            foreach (var item in value.Items ?? new List<ValueNode>()) Sweep(rule, item, node);
            foreach (var entry in value.Entries ?? new Dictionary<string, ValueNode>()) Sweep(rule, entry.Value, node);
        }

        private void Sweep(RedactionRule? rule, string? text, Node? node)
        {
            if (rule?.Sweep is null || text is null) return;

            if (rule.Sweep == RedactionSweeps.FileName)
            {
                SweepFileName(text, node);
                return;
            }

            SweepValue(text);
        }

        private void SweepValue(string text)
        {
            var value = Normalize(text);
            if (!Identifies(value)) return;
            _prose.Add(value);
            if (value.Length >= MinimumSweepLength)
                _values.Add(value);
        }

        /// <summary>
        /// What any text can say that is removed elsewhere too. A name in a link text is not the node's own, so
        /// without its extension it is not looked for inside the other texts of the node.
        /// </summary>
        private void SweepText(string? text)
        {
            SweepUsers(text);
            if (TryReadLinkText(text, out var name, out var type))
                Sweep(Rule("nodeName " + SimpleName(type)), name, null);
        }

        private void SweepUsers(string? text)
        {
            if (_userRule is null || text is null) return;
            foreach (Match view in UserView.Matches(text)) SweepValue(view.Groups["user"].Value);
        }

        /// <summary>
        /// <paramref name="text"/> is a file name, a path, or a link instance's name, which puts
        /// <c> : 2 : location X</c> after the file name.
        /// </summary>
        private void SweepFileName(string text, Node? node, bool inLinkTexts = true)
        {
            var parts = text.Split(new[] { PartSeparator, "|" }, StringSplitOptions.None)
                .Select(p => Normalize(p.Substring(p.LastIndexOfAny(new[] { '\\', '/' }) + 1)))
                .ToList();
            var files = parts.Where(p => Extension.IsMatch(p)).ToList();
            if (inLinkTexts) SweepLinkName(Normalize(text));

            foreach (var part in files.Count > 0 ? files : parts.Take(1))
            {
                // Tower.ifc.rvt is also known as Tower.ifc and as Tower. After the first extension a
                // dot may belong to the name: St.Marys.rvt is St.Marys, and not St.
                var name = part;
                for (var stem = Extension.Replace(name, "");
                     stem != name && Identifies(stem) && (name == part || stem.Length >= MinimumSweepLength);
                     stem = Extension.Replace(name, ""))
                {
                    _files.Add(name);
                    _prose.Add(name);
                    name = stem;
                }

                if (!Identifies(name)) continue;
                _prose.Add(name);
                if (inLinkTexts) SweepLinkName(name);
                if (node is not null) _own[node].Add(name);
            }
        }

        private void SweepLinkName(string name)
        {
            if (Identifies(name) && name.Length >= MinimumSweepLength) _linkNames.Add(name);
        }

        private bool Identifies(string value) => value.Any(char.IsLetterOrDigit) && !_ignored.Contains(value);

        private static HashSet<string> NewSet() => new(StringComparer.OrdinalIgnoreCase);

        private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

        /// <summary>Enum members, type ids and the spelled-out non-finite doubles are vocabulary, not text anyone typed.</summary>
        private static bool IsText(ValueNode value) =>
            value.AsString is not null
            && value.Kind != ValueKinds.Enum && value.Kind != ValueKinds.TypeId && value.Kind != ValueKinds.Double;

        // ---- looking for them ----

        /// <summary>Any of <paramref name="values"/>, longest first, with any white space where they have some.</summary>
        private static string AnyOf(IEnumerable<string> values) =>
            string.Join("|", values
                .OrderByDescending(v => v.Length).ThenBy(v => v, StringComparer.Ordinal)
                .Select(v => string.Join(@"\s+", v.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape))));

        /// <summary>Brick_1.png does not name 1.png: so short a name has to stand by itself.</summary>
        private Regex? FileNames()
        {
            if (_files.Count == 0) return null;

            var shorter = _files.Where(f => Extension.Replace(f, "").Length < MinimumSweepLength).ToList();
            var patterns = new List<string>();
            if (shorter.Count < _files.Count) patterns.Add(AnyOf(_files.Except(shorter)));
            if (shorter.Count > 0) patterns.Add(@"(?<![_.\-])(?:" + AnyOf(shorter) + ")");
            return new Regex(WholeWord(string.Join("|", patterns)), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static string WholeWord(string pattern) => @"(?<![\p{L}\p{N}])(?:" + pattern + @")(?![\p{L}\p{N}])";

        private static Regex? WholeWords(HashSet<string> values) =>
            values.Count == 0 ? null : new Regex(WholeWord(AnyOf(values)), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private bool IsPath(string? text) => _redactPaths && text is not null && AbsolutePath.IsMatch(text);

        private bool IsSensitive(string? text) => IsPath(text) || LinkTextRule(text) is not null || IsRepeat(text);

        private bool IsRepeat(string? text) =>
            text is not null
            && (IsWhole(text) || _filePattern?.IsMatch(text) == true || _ownPattern?.IsMatch(text) == true
                || (TryReadLinkText(text, out var name, out _) && (IsWhole(name) || IsLinkName(name))));

        /// <summary>Whether a removed file name is all of <paramref name="name"/>, or all that is before <c> : 2 : location X</c>.</summary>
        private bool IsLinkName(string name) =>
            _linkNames.Contains(Normalize(name))
            || (name.IndexOf(PartSeparator, StringComparison.Ordinal) is var end and > 0 && _linkNames.Contains(Normalize(name.Substring(0, end))));

        private bool IsWhole(string text) =>
            Normalize(text) is var whole && (_values.Contains(whole) || (_ownName is not null && whole == _ownName));

        /// <summary>For a text that <see cref="IsSensitive"/> is about to remove.</summary>
        private void CountText(string? text)
        {
            if (IsPath(text)) Count(RedactionCategories.Path);
            else if (LinkTextRule(text) is { } rule) Count(rule);
            else Repeats++;
        }

        /// <summary>
        /// Two values can overlap ("Acme Tower" and "Tower North" in "Acme Tower North"), so every
        /// occurrence is found in the original text before any of it is replaced.
        /// </summary>
        private string CutFromProse(string text)
        {
            var found = _prosePatterns.Value.SelectMany(p => Occurrences(p, text)).OrderBy(f => f.Start).ToList();
            if (found.Count == 0) return text;

            var result = new StringBuilder();
            var end = 0;
            foreach (var (start, stop) in found)
            {
                if (start >= end)
                    result.Append(text, end, start - end).Append(Redacted);
                end = Math.Max(end, stop);
            }
            return result.Append(text, end, text.Length - end).ToString();
        }

        private static IEnumerable<(int Start, int Stop)> Occurrences(Regex pattern, string text)
        {
            // From the next character, not from the end of the match: a value can overlap itself.
            for (var match = pattern.Match(text); match.Success; match = pattern.Match(text, match.Index + 1))
                yield return (match.Index, match.Index + match.Length);
        }

        private List<Regex> ProsePatterns() => _prose
            .Select(v => AnyOf(new[] { v }) is var p && v.Length < MinimumSweepLength ? WholeWord(p) : p)
            .Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .ToList();

        /// <summary>The same text without the user in the name of a default 3D view.</summary>
        private string? WithoutUsers(string? text, bool count = true) =>
            _userRule is null || text is null
                ? text
                : UserView.Replace(text, view =>
                {
                    if (view.Groups["user"].Value == Redacted) return view.Value;
                    if (count) Count(_userRule);
                    return view.Groups["before"].Value + Redacted + "}";
                });

        // ---- categories without a built-in name ----

        /// <summary>A layer of a drawing inside the drawing, as AutoCAD names it: <c>Survey|Walls</c>, or bound, <c>Survey$0$Walls</c>.</summary>
        private static readonly Regex LayerOfAnotherFile = new(@"\||\$[0-9]+\$", RegexOptions.CultureInvariant);

        private static bool IsMark(string name) => MarkInKey.Match("/" + name) is { Success: true } mark && mark.Length == name.Length;

        /// <summary>
        /// Where the name of a drawing stands in the key of its category or of a layer below it. A
        /// category with neither a built-in name nor a parent is an imported or linked file's: Revit
        /// and its API let a user add subcategories only. So no node has to say what was imported.
        /// </summary>
        private Dictionary<string, (int Start, int Length)> Drawings(DocumentCapture capture)
        {
            var drawings = new Dictionary<string, (int Start, int Length)>(StringComparer.Ordinal);
            if (_drawingRule is null || capture.Nodes is null) return drawings;

            foreach (var pair in capture.Nodes.OrderBy(n => n.Key, StringComparer.Ordinal))
            {
                var (key, node) = (pair.Key, pair.Value);
                var start = 0;
                while (string.CompareOrdinal(key, start, CategoryKey, 0, CategoryKey.Length) == 0) start += CategoryKey.Length;
                if (start == 0 || start == key.Length || key[start] != '/') continue;

                var file = key.Substring(++start);
                if (start == CategoryKey.Length + 1)
                {
                    if (node is not null) _drawings.Add(node);
                }
                else
                {
                    // The name of the file ends where that of the layer begins, and either can have a slash.
                    var layer = IsMark(file.Substring(file.LastIndexOf('/') + 1)) && node?.Name == Redacted
                        ? file.Substring(file.LastIndexOf('/') + 1)
                        : node?.Name;
                    if (!string.IsNullOrEmpty(layer) && file.EndsWith("/" + layer, StringComparison.Ordinal))
                    {
                        file = file.Substring(0, file.Length - layer!.Length - 1);
                        if (LayerOfAnotherFile.IsMatch(layer))
                        {
                            _drawings.Add(node!);
                            SweepValue(layer);
                        }
                    }
                }

                drawings[key] = (start, file.Length);
                if (IsMark(file)) continue;
                var common = !Extension.IsMatch(Normalize(file)) && _vocabulary.Contains(Normalize(file));
                SweepFileName(file, node is not null && _drawings.Contains(node) ? node : null, inLinkTexts: !common);
                if (Extension.IsMatch(Normalize(file))) continue;

                // Called like a built-in category, its name is not looked for everywhere: it says nothing
                // by itself, and would take the category of every wall with it. Its styles repeat it.
                if (common) OwnStyles(capture.Nodes, key, node, file);
                else SweepValue(file);
            }
            return drawings;
        }

        private void OwnStyles(Dictionary<string, Node> nodes, string key, Node? category, string file)
        {
            if (category is null || !_drawings.Contains(category)) return;

            var styles = (KeyRules.Find(category.Members, KeyRules.StyleOwnerMember)?.Entries?.Values ?? Enumerable.Empty<ValueNode>())
                .Select(style => style?.Ref is { } id && nodes.TryGetValue(id, out var named) ? named : null)
                .Concat(nodes.Values.Where(n => KeyRules.Find(n?.Members, "GraphicsStyleCategory")?.Ref == key));
            foreach (var style in styles)
            {
                if (style is not null) _own[style].Add(Normalize(file));
            }
        }

        /// <summary>
        /// The key of such a category is made of its own name and its parents', and the category of an
        /// imported drawing is called after the file. So the key says again what the name said. Every
        /// removed name gets its own mark, because two categories cannot share a key.
        /// </summary>
        private void RenameCategories(DocumentCapture capture, Dictionary<string, (int Start, int Length)> drawings)
        {
            var nodes = capture.Nodes;
            if (nodes is null) return;

            var patterns = new List<string>();
            if (_values.Count > 0) patterns.Add("(?<=/)(?:" + AnyOf(_values) + ")(?=/|$)");
            if (_filePattern is not null) patterns.Add(_filePattern.ToString());
            var pattern = patterns.Count == 0
                ? null
                : new Regex(string.Join("|", patterns), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            var keys = nodes.Keys.Where(k => k.StartsWith(CategoryKey, StringComparison.Ordinal))
                .OrderBy(k => k, StringComparer.Ordinal).ToList();

            // A mark that an earlier run left stands for another name.
            var used = new HashSet<string>(keys.SelectMany(k => AnyMarkInKey.Matches(k).Cast<Match>()).Select(m => m.Value), StringComparer.Ordinal);
            var marks = new Dictionary<string, string>(StringComparer.Ordinal);
            string MarkFor(string name)
            {
                if (marks.TryGetValue(name, out var mark)) return mark;
                mark = Redacted;
                for (var n = 2; !used.Add(mark); n++)
                    mark = Redacted + "#" + n;
                return marks[name] = mark;
            }

            string WithMarks(string text) => pattern?.Replace(text, m => MarkFor(m.Value)) ?? text;

            string WithoutDrawing(string key, int start, int length)
            {
                var file = key.Substring(start, length);
                var layer = key.Substring(start + length);
                return key.Substring(0, start) + (IsMark(file) ? file : MarkFor(file))
                    + (layer.Length > 1 && _drawings.Contains(nodes[key]) && !IsMark(layer.Substring(1))
                        ? "/" + MarkFor(layer.Substring(1))
                        : WithMarks(layer));
            }

            foreach (var key in keys)
            {
                // A path has slashes of its own, so nothing says where the name of a parent ends.
                var renamed = IsPath(key) ? CategoryKey + "/" + MarkFor(key)
                    : drawings.TryGetValue(key, out var drawing) ? WithoutDrawing(key, drawing.Start, drawing.Length)
                    : WithMarks(key);
                if (renamed == key) continue;

                var free = renamed;
                for (var n = 2; nodes.ContainsKey(free); n++)
                    free = renamed + "#" + n;
                nodes.Add(free, nodes[key]);
                nodes.Remove(key);
                _renamedNodes[key] = free;
            }
        }

        private string NewNodeKey(string key) => _renamedNodes.TryGetValue(key, out var renamed) ? renamed : key;

        // ---- redacting ----

        /// <summary>
        /// The scope should hold only names from the API and UniqueIds, but nothing stops a caller
        /// putting something else there. A class or a category is vocabulary, so like a reason it is
        /// checked for paths only.
        /// </summary>
        private void RedactScope(CaptureScope? scope)
        {
            if (scope is null) return;

            if (IsPath(scope.Geometry)) scope.Geometry = Redacted;
            RedactList(scope.Selection?.Classes, IsPath);
            RedactList(scope.Selection?.Categories, IsPath);
            RedactList(scope.Selection?.Views, IsSensitive);
            RedactList(scope.Selection?.UniqueIds, IsSensitive);

            void RedactList(List<string>? list, Func<string?, bool> isSensitive)
            {
                for (var i = 0; i < (list?.Count ?? 0); i++)
                {
                    list![i] = WithoutUsers(list[i])!;
                    if (!isSensitive(list[i])) continue;
                    CountText(list[i]);
                    list[i] = Redacted;
                }
            }
        }

        private void RedactNode(Node node)
        {
            var nameRule = Rule("nodeName " + SimpleName(node.Class));
            if (nameRule is not null)
            {
                if (node.Name != Redacted) Count(nameRule);
                node.Name = nameRule.Action == RedactionActions.Drop ? null : Redacted;
            }
            else if (_builtIn.Contains(node) ? IsPath(node.Name) : IsSensitive(node.Name))
            {
                CountText(node.Name);
                node.Name = Redacted;
            }
            else
            {
                node.Name = WithoutUsers(node.Name);
            }

            if (node.Geometry is not null && Rule("nodeGeometry " + SimpleName(node.Class)) is { } geometryRule)
            {
                Count(geometryRule);
                node.Geometry = null;
                _unplaced = true;
            }

            RedactMembers(node.Class, node.Members);

            foreach (var parameter in Parameters(node).ToList())
            {
                var rule = RuleFor(parameter);
                if (rule?.Action == RedactionActions.Drop)
                {
                    Count(rule);
                    node.Parameters.Remove(parameter);
                    continue;
                }

                var before = parameter.Value;
                if (rule is not null)
                    parameter.Value = Mark(before, rule);
                else if (before is not null)
                    parameter.Value = Redact(before);

                // An id of the API says nothing private, and anything else has no place here.
                if (parameter.Spec is not null && !TypeIds.IsWellFormed(parameter.Spec))
                {
                    if (IsSensitive(parameter.Spec)) CountText(parameter.Spec);
                    parameter.Spec = null;
                }

                // Display says the value again, in words.
                if (rule is not null || !ReferenceEquals(before, parameter.Value))
                {
                    parameter.Display = null;
                }
                else if (IsSensitive(parameter.Display))
                {
                    CountText(parameter.Display);
                    parameter.Display = null;
                }
                else
                {
                    parameter.Display = WithoutUsers(parameter.Display);
                }
            }
        }

        private void RedactMembers(string? type, Dictionary<string, ValueNode>? members)
        {
            if (members is null) return;

            foreach (var name in members.Keys.ToList())
            {
                var rule = RuleFor(type, name);
                if (rule?.Action == RedactionActions.Drop)
                {
                    Count(rule);
                    members.Remove(name);
                }
                else if (rule is not null)
                    members[name] = Mark(members[name], rule);
                else if (members[name] is { } value)
                    members[name] = Redact(value);
            }
        }

        /// <summary>The same instance, redacted inside, or a mark when the value itself is sensitive text.</summary>
        private ValueNode Redact(ValueNode value)
        {
            if (IsText(value) ? IsSensitive(value.AsString) : IsPath(value.AsString))
            {
                CountText(value.AsString);
                return ValueNode.Denied(Redacted);
            }
            if (IsText(value))
                value.AsString = WithoutUsers(value.AsString);
            if (value.Kind == ValueKinds.Ref && value.Ref is not null)
                value.Ref = NewNodeKey(value.Ref);

            RedactMembers(value.TypeName, value.Members);

            for (var i = 0; i < (value.Items?.Count ?? 0); i++)
            {
                if (value.Items![i] is { } item)
                    value.Items[i] = Redact(item);
            }

            foreach (var key in value.Entries?.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList() ?? new List<string>())
            {
                if (value.Entries![key] is { } entry)
                    value.Entries[key] = Redact(entry);

                // A map can have categories as its keys, or views. Two users' views then need two keys.
                var renamed = WithoutUsers(NewNodeKey(key))!;
                if (TryReadLinkText(key, out _, out _) && IsSensitive(key))
                {
                    CountText(key);
                    renamed = Redacted;
                }
                if (renamed == key) continue;
                var free = renamed;
                for (var n = 2; value.Entries.ContainsKey(free); n++)
                    free = renamed + "#" + n;
                value.Entries.Add(free, value.Entries[key]);
                value.Entries.Remove(key);
            }

            return WithoutPathLabels(value);
        }

        /// <summary>A reason and an exception type name are vocabulary, but nothing stops a writer putting a message there.</summary>
        private ValueNode WithoutPathLabels(ValueNode value)
        {
            if (IsPath(value.Reason)) value.Reason = Redacted;
            if (IsPath(value.TypeName)) value.TypeName = Redacted;
            return value;
        }

        /// <summary>A value the capture itself denied holds nothing, so it keeps the true reason it is missing.</summary>
        private ValueNode Mark(ValueNode? value, RedactionRule rule)
        {
            var empty = value is
            {
                Kind: ValueKinds.Denied, AsString: null, AsDouble: null, AsInteger: null, AsBool: null,
                Ref: null, TypeName: null, Members: null, Items: null, Entries: null, Count: null
            };
            if (empty) return WithoutPathLabels(value!);
            Count(rule);
            return ValueNode.Denied(Redacted);
        }

        // ---- shapes ----

        /// <summary>
        /// A shape can be in model coordinates itself, so once a node's geometry is dropped, only the
        /// shapes that the remaining nodes use are kept. Nothing kept can then name one that is gone.
        /// Returns the keys of the others.
        /// </summary>
        private List<string> DropUnused(Dictionary<string, GeometryBlob> shapes, List<Node> nodes)
        {
            if (!_unplaced) return new List<string>();

            var used = new HashSet<string>(
                InnerFirst(shapes, nodes.SelectMany(n => Placed(n).Concat(Named(Values(n))))), StringComparer.Ordinal);
            var dropped = shapes.Keys.Where(key => !used.Contains(key)).ToList();
            foreach (var key in dropped)
                shapes.Remove(key);
            return dropped;
        }

        /// <summary>
        /// These shapes and all they name, each once and after the ones it names. In a cycle, which no
        /// valid capture has, one comes before a shape it names.
        /// </summary>
        private static List<string> InnerFirst(Dictionary<string, GeometryBlob> shapes, IEnumerable<string> keys)
        {
            var order = new List<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            // Not recursive: a chain of shapes can be as long as the file.
            var next = new Stack<(string Key, bool NamedAreDone)>(keys.Select(key => (key, false)));
            while (next.Count > 0)
            {
                var (key, namedAreDone) = next.Pop();
                if (namedAreDone)
                {
                    order.Add(key);
                }
                else if (shapes.TryGetValue(key, out var shape) && visited.Add(key))
                {
                    next.Push((key, true));
                    foreach (var named in Named(Values(shape)))
                        next.Push((named, false));
                }
            }
            return order;
        }

        private static IEnumerable<string> Placed(Node node) =>
            (node.Geometry?.Shapes ?? new List<PlacedShape>()).Where(s => s?.Shape is not null).Select(s => s.Shape!);

        private static IEnumerable<string> Named(IEnumerable<ValueNode> values) =>
            values.Where(v => v.Kind == ValueKinds.Geometry && v.Ref is not null).Select(v => v.Ref!);

        private static IEnumerable<ValueNode> Values(Node node) =>
            (node.Members?.Values ?? Enumerable.Empty<ValueNode>())
            .Concat(Parameters(node).Select(p => p.Value!))
            .SelectMany(WithNested);

        private static IEnumerable<ValueNode> Values(GeometryBlob shape) =>
            TypeUses.Primitives(shape).SelectMany(p => p.Members?.Values ?? Enumerable.Empty<ValueNode>()).SelectMany(WithNested);

        /// <summary>
        /// Curves and surfaces are whatever reflection read, so they can hold text. A shape's key is the
        /// hash of them: one that changes gets its new key everywhere, because the old one would be a
        /// hash of what was removed.
        /// </summary>
        private void RedactShapes(Dictionary<string, GeometryBlob> shapes, List<Node> nodes)
        {
            var changed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var shape in shapes)
            {
                foreach (var primitive in TypeUses.Primitives(shape.Value))
                {
                    var before = HashedText(primitive);
                    RedactMembers(primitive.Type, primitive.Members);
                    if (IsPath(primitive.Type)) primitive.Type = Redacted;
                    if (HashedText(primitive) != before) changed.Add(shape.Key);
                }
            }
            if (changed.Count == 0) return;

            // A shape can name another one, whose key is then part of its own hash.
            var orders = new Dictionary<string, CanonicalOrder>(StringComparer.Ordinal);
            foreach (var key in InnerFirst(shapes, shapes.Keys))
            {
                foreach (var value in Values(shapes[key]).Where(v => NewKey(v) != v.Ref))
                {
                    value.Ref = NewKey(value);
                    changed.Add(key);
                }
                if (changed.Contains(key) && PutInOrder(key)) _renamed[key] = GeometryHasher.Shape(shapes[key]);
            }

            // One that was there already can be what another has become, with its faces in another order.
            foreach (var key in _renamed.Values.Where(key => shapes.ContainsKey(key) && !orders.ContainsKey(key)).Distinct().ToList())
                PutInOrder(key);

            foreach (var node in nodes)
            {
                foreach (var value in Values(node))
                    value.Ref = NewKey(value);

                var placed = node.Geometry?.Shapes?.Where(s => s?.Shape is not null && orders.ContainsKey(s.Shape)).ToList();
                if (placed is null || placed.Count == 0) continue;
                foreach (var shape in placed)
                {
                    shape.FaceMaterials = InOrder(shape.FaceMaterials, orders[shape.Shape!]);
                    shape.Shape = NewKey(shape.Shape);
                }
                node.Geometry!.Shapes = GeometryHasher.Order(node.Geometry.Shapes);
            }

            // Shapes that differed only in what was removed are now one, and stored once.
            foreach (var renamed in _renamed)
            {
                var shape = shapes[renamed.Key];
                shapes.Remove(renamed.Key);
                if (!shapes.ContainsKey(renamed.Value)) shapes.Add(renamed.Value, shape);
            }

            // Equal shapes then have their faces in the same order. False for a malformed shape, which
            // has no hash and never had a valid key.
            bool PutInOrder(string key)
            {
                try
                {
                    shapes[key] = BRepCanonicalizer.Canonicalize(shapes[key], out var order);
                    orders[key] = order;
                    return true;
                }
                catch (ArgumentException)
                {
                    return false;
                }
            }
        }

        private string? NewKey(ValueNode value) => value.Kind == ValueKinds.Geometry ? NewKey(value.Ref) : value.Ref;

        private string? NewKey(string? key) => key is not null && _renamed.TryGetValue(key, out var renamed) ? renamed : key;

        /// <summary>One material per face, solid by solid, then one per mesh; or one for all of them.</summary>
        private static List<string?>? InOrder(List<string?>? materials, CanonicalOrder order)
        {
            var faces = order.Faces.Sum(f => f.Count);
            if (materials is null || materials.Count == 1 || materials.Count != faces + order.Meshes.Count) return materials;

            // Where each solid's faces start, in the order the materials are in now.
            var starts = new int[order.Solids.Count];
            var next = 0;
            foreach (var (solid, position) in order.Solids.Select((solid, position) => (solid, position)).OrderBy(s => s.solid))
            {
                starts[position] = next;
                next += order.Faces[position].Count;
            }

            return order.Faces.SelectMany((solid, position) => solid.Select(face => materials[starts[position] + face]))
                .Concat(order.Meshes.Select(mesh => materials[faces + mesh]))
                .ToList();
        }

        /// <summary>What the shape's hash is taken over, or null when the primitive is malformed.</summary>
        private static string? HashedText(PrimitiveDef primitive)
        {
            try
            {
                return GeometryText.Exact.Primitive(primitive, "");
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static IEnumerable<ValueNode> WithNested(ValueNode? value)
        {
            if (value is null) return Enumerable.Empty<ValueNode>();

            return new[] { value }
                .Concat((value.Members?.Values ?? Enumerable.Empty<ValueNode>()).SelectMany(WithNested))
                .Concat((value.Items ?? Enumerable.Empty<ValueNode>()).SelectMany(WithNested))
                .Concat((value.Entries?.Values ?? Enumerable.Empty<ValueNode>()).SelectMany(WithNested));
        }

        /// <summary>
        /// Last, when every value that goes is gone: a name that only a removed value used would say
        /// what it was. So the table keeps what is still used, and the bases of that.
        /// </summary>
        private void RedactTypes(DocumentCapture capture)
        {
            if (capture.Types is null) return;

            var types = capture.Types.Where(t => !IsPath(t.Key)).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);
            foreach (var type in types.Values)
            {
                if (type is not null && IsPath(type.Base)) type.Base = null;
            }
            capture.Types = TypeUses.Of(capture).Needed(types);
        }

        private void RedactSource(DocumentCapture capture)
        {
            var rule = Rule("envelope source");
            if (rule is not null)
            {
                if (capture.Source is not null && capture.Source != Redacted) Count(rule);
                capture.Source = rule.Action == RedactionActions.Drop ? null : Redacted;
            }
            else if (capture.Source is not null)
                capture.Source = IsPath(capture.Source) ? Redacted : CutFromProse(WithoutUsers(capture.Source, count: false)!);
        }

        /// <summary>Entries that name categories are left for <see cref="NameCategories"/>.</summary>
        private void RedactWarnings(DocumentCapture capture)
        {
            capture.Warnings = (capture.Warnings ?? new List<string>())
                .Select(w => w is null || TryReadMarker(w, out _) ? w! : RedactWarning(w))
                .ToList();
        }

        /// <summary>In one pass, because what one shape becomes can be the old key of another.</summary>
        private string WithNewKeys(string warning)
        {
            const int length = 64;
            if (_renamed.Count == 0 || warning.Length < length) return warning;

            var text = new StringBuilder();
            var i = 0;
            while (i < warning.Length)
            {
                if (i + length <= warning.Length
                    && _renamed.TryGetValue(warning.Substring(i, length).ToLowerInvariant(), out var renamed))
                {
                    text.Append(renamed);
                    i += length;
                }
                else
                {
                    text.Append(warning[i++]);
                }
            }
            return text.ToString();
        }

        private string RedactWarning(string warning)
        {
            // A path has no reliable end in prose, so it takes the whole entry with it.
            if (IsPath(warning) || LinkTextRule(warning) is not null) return Redacted;

            warning = WithoutUsers(WithNewKeys(warning), count: false)!;

            // "Contoso: person" must not come out as an entry that claims person was redacted, and a
            // cut must not leave something the next run would take for a path.
            var kept = CutFromProse(warning);
            return TryReadMarker(kept, out _) || IsPath(kept) ? Redacted : kept;
        }
    }
}

/// <summary>How much <see cref="CaptureRedactor"/> removed. Numbers and category names only, so a report can show all of it.</summary>
public sealed class RedactionCounts
{
    internal RedactionCounts(IReadOnlyDictionary<string, int> byCategory, int repeats)
    {
        ByCategory = byCategory;
        Repeats = repeats;
    }

    /// <summary>
    /// For every category redacted, the fields that were marked or dropped, blank ones included, and the link texts
    /// that name an element whose name a rule of that category removes. Under
    /// <c>path</c> also the other texts removed for an absolute path in them. Zero when there was nothing.
    /// </summary>
    public IReadOnlyDictionary<string, int> ByCategory { get; }

    /// <summary>Other texts in the elements that were removed because they repeat a removed value.</summary>
    public int Repeats { get; }
}
