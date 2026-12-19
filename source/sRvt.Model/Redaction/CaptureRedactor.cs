// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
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
/// <see cref="DocumentCapture.Source"/> and the warnings are prose nothing is rebuilt from, so there
/// every occurrence is cut out, inside longer words and API names too. Enum members, type ids, refs
/// and dictionary keys are structure and are never swept.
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

        var copy = CanonicalJson.Deserialize<DocumentCapture>(CanonicalJson.Serialize(capture));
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
        var before = CanonicalJson.Serialize(capture);
        var copy = CanonicalJson.Deserialize<DocumentCapture>(before);
        new Pass(policy, new HashSet<string>(StringComparer.Ordinal) { category }).Run(copy);
        return CanonicalJson.Serialize(copy) == before;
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

        /// <summary>Swept values, normalized by <see cref="Normalize"/>: what a whole text is compared with.</summary>
        private readonly HashSet<string> _values = NewSet();

        /// <summary>Swept file names that have an extension: looked for inside any text.</summary>
        private readonly HashSet<string> _files = NewSet();

        /// <summary>Everything swept, file names without extension included: cut out of prose.</summary>
        private readonly HashSet<string> _prose = NewSet();

        /// <summary>The file names a node itself carries, without extension: looked for inside that node.</summary>
        private readonly Dictionary<Node, HashSet<string>> _own = new();

        private readonly Lazy<List<Regex>> _prosePatterns;

        /// <summary>Old to new key of every category node whose key named something that was removed.</summary>
        private readonly Dictionary<string, string> _renamedNodes = new(StringComparer.Ordinal);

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

            // Every swept value first: it can be repeated in a node that comes before its own.
            var shapes = capture.Geometry ?? new Dictionary<string, GeometryBlob>();
            foreach (var node in nodes)
            {
                _own[node] = NewSet();
                Sweep(Rule("nodeName " + SimpleName(node.Class)), node.Name, node);
                CollectMembers(node.Class, node.Members, node);
                foreach (var parameter in Parameters(node))
                {
                    var rule = RuleFor(parameter);
                    Sweep(rule, parameter.Value, node);
                    Sweep(rule, parameter.Display, node);
                    Collect(parameter.Value, node);
                }
            }
            foreach (var primitive in shapes.Values.SelectMany(TypeUses.Primitives))
                CollectMembers(primitive.Type, primitive.Members, null);
            Sweep(Rule("envelope source"), capture.Source, null);

            _filePattern = FileNames();
            RenameCategories(capture);
            foreach (var node in nodes)
            {
                _ownPattern = WholeWords(_own[node]);
                _ownName = string.IsNullOrWhiteSpace(node.Name) || node.Name == Redacted
                    || Rule("nodeName " + SimpleName(node.Class)) is null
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

        private RedactionRule? RuleFor(ParameterEntry parameter)
        {
            var kind = "parameter " + parameter.Kind + " ";
            var key = parameter.Key ?? "";
            return Rule(kind + key) ?? Rule(kind + TypeUses.WithoutRepeatSuffix(key));
        }

        private static string? SimpleName(string? type) => type?.Substring(type.LastIndexOf('.') + 1);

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
            CollectMembers(value.TypeName, value.Members, node);
            foreach (var item in value.Items ?? new List<ValueNode>()) Collect(item, node);
            foreach (var entry in value.Entries ?? new Dictionary<string, ValueNode>()) Collect(entry.Value, node);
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

            var value = Normalize(text);
            if (!Identifies(value)) return;
            _prose.Add(value);
            if (value.Length >= MinimumSweepLength)
                _values.Add(value);
        }

        /// <summary>
        /// <paramref name="text"/> is a file name, a path, or a link instance's name, which puts
        /// <c> : 2 : location X</c> after the file name.
        /// </summary>
        private void SweepFileName(string text, Node? node)
        {
            var parts = text.Split(new[] { " : ", "|" }, StringSplitOptions.None)
                .Select(p => Normalize(p.Substring(p.LastIndexOfAny(new[] { '\\', '/' }) + 1)))
                .ToList();
            var files = parts.Where(p => Extension.IsMatch(p)).ToList();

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
                if (node is not null) _own[node].Add(name);
            }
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

        private bool IsSensitive(string? text) => IsPath(text) || IsRepeat(text);

        private bool IsRepeat(string? text) =>
            text is not null
            && (_values.Contains(Normalize(text)) || (_ownName is not null && Normalize(text) == _ownName)
                || _filePattern?.IsMatch(text) == true || _ownPattern?.IsMatch(text) == true);

        /// <summary>For a text that <see cref="IsSensitive"/> is about to remove.</summary>
        private void CountText(string? text)
        {
            if (IsPath(text)) Count(RedactionCategories.Path);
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

        // ---- categories without a built-in name ----

        private const string CategoryKey = "Category:";

        /// <summary>
        /// The key of such a category is made of its own name and its parents', and the category of an
        /// imported drawing is called after the file. So the key says again what the name said. Every
        /// removed name gets its own mark, because two categories cannot share a key.
        /// </summary>
        private void RenameCategories(DocumentCapture capture)
        {
            var nodes = capture.Nodes;
            if (nodes is null) return;

            var patterns = new List<string>();
            if (_values.Count > 0) patterns.Add("(?<=/)(?:" + AnyOf(_values) + ")(?=/|$)");
            if (_filePattern is not null) patterns.Add(_filePattern.ToString());
            var pattern = patterns.Count == 0
                ? null
                : new Regex(string.Join("|", patterns), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            var marks = new Dictionary<string, string>(StringComparer.Ordinal);
            string MarkFor(string name)
            {
                if (!marks.TryGetValue(name, out var mark))
                    marks[name] = mark = marks.Count == 0 ? Redacted : Redacted + "#" + (marks.Count + 1);
                return mark;
            }

            foreach (var key in nodes.Keys.Where(k => k.StartsWith(CategoryKey, StringComparison.Ordinal))
                         .OrderBy(k => k, StringComparer.Ordinal).ToList())
            {
                // A path has slashes of its own, so nothing says where the name of a parent ends.
                var renamed = IsPath(key)
                    ? CategoryKey + "/" + MarkFor(key)
                    : pattern?.Replace(key, m => MarkFor(m.Value)) ?? key;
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
                    if (!isSensitive(list![i])) continue;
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
            else if (IsSensitive(node.Name))
            {
                CountText(node.Name);
                node.Name = Redacted;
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
            if (value.Kind == ValueKinds.Ref && value.Ref is not null)
                value.Ref = NewNodeKey(value.Ref);

            RedactMembers(value.TypeName, value.Members);

            for (var i = 0; i < (value.Items?.Count ?? 0); i++)
            {
                if (value.Items![i] is { } item)
                    value.Items[i] = Redact(item);
            }

            foreach (var key in value.Entries?.Keys.ToList() ?? new List<string>())
            {
                if (value.Entries![key] is { } entry)
                    value.Entries[key] = Redact(entry);

                // A map can have categories as its keys.
                var renamed = NewNodeKey(key);
                if (renamed == key) continue;
                value.Entries.Add(renamed, value.Entries[key]);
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

            var uses = TypeUses.Of(capture);
            var kept = new Dictionary<string, TypeDef>(StringComparer.Ordinal);
            foreach (var used in uses.Types.Concat(uses.EnumNames.Keys))
            {
                for (var name = used;
                     name is not null && !IsPath(name) && !kept.ContainsKey(name) && capture.Types.TryGetValue(name, out var type) && type is not null;
                     name = type.Base)
                {
                    if (IsPath(type.Base)) type.Base = null;
                    if (type.Values is not null)
                    {
                        type.Values = type.Values
                            .Where(v => uses.EnumNames.TryGetValue(name, out var names) && names.Contains(v.Key))
                            .ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
                    }
                    kept.Add(name, type);
                }
            }
            capture.Types = kept;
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
                capture.Source = IsPath(capture.Source) ? Redacted : CutFromProse(capture.Source);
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
            if (IsPath(warning)) return Redacted;

            warning = WithNewKeys(warning);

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
    /// For every category redacted, the fields that were marked or dropped, blank ones included. Under
    /// <c>path</c> also the other texts removed for an absolute path in them. Zero when there was nothing.
    /// </summary>
    public IReadOnlyDictionary<string, int> ByCategory { get; }

    /// <summary>Other texts in the elements that were removed because they repeat a removed value.</summary>
    public int Repeats { get; }
}
