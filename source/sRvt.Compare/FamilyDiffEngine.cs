// Ported from FamilyDiff\FamilyDiff\DiffEngine\FamilyDiffEngine.cs (phase 2), retargeted at the
// canonical schema v1 model. Semantics are preserved exactly except for the one deviation below:
// formula-first cell evaluation, UniqueId-then-Category+Name element matching, and
// Kind+endpoint-signature relation matching all behave as they do in FamilyDiff.
//
// FORMATTING IS THE ORIGINAL'S, DELIBERATELY — see the header of FamilyDiffResult.cs.
//
// DELIBERATE DEVIATION: the relation-baseline gate is gone. FamilyDiff inferred "the reference
// predates schema v4, so it has no dimension baseline" from `reference.SchemaVersion < 4`, and on
// that basis suppressed relation reporting and filtered the v4-new element categories (Reference
// Plane, Geometry) out of the element diff. sRvt's legacy readers promote every famref
// version to canonical v1, so that test would be true for every model this library produces and the
// dimension diff would report nothing, silently. Rather than re-encode the version signal, this
// engine analyses the data it is given: a difference in the data is reported as a difference. The
// cost is that diffing against a capture that predates a coverage area reads as an add/remove flood
// rather than being suppressed — accepted deliberately while the format is still in development.
// See docs\PLAN.md, phase 2.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace sRvt.Compare {
    /// <summary>
    /// The diff engine: compares a reference snapshot against a current one and produces a
    /// <see cref="FamilyDiffResult"/>.
    /// </summary>
    public static class FamilyDiffEngine {
        /// <summary>Doubles are internal-unit values from Revit; compare with a small tolerance.</summary>
        private const double DoubleTolerance = 1e-9;

        /// <summary>Pseudo-column key for an element parameter's value cell (element reports).</summary>
        public const string ElementValueColumn = "Value";
        /// <summary>Pseudo-column key for an element parameter's association cell (element reports).</summary>
        public const string ElementAssociationColumn = "Association";

        // Relation-signature delimiters: NUL (0x00) between the Kind and the endpoint list, SOH
        // (0x01) between endpoint identities. Control characters are the point - they cannot occur
        // in a Revit stable-reference string, element UniqueId or reference-type name, so no set of
        // endpoint identities can forge another set's signature. See RelationSignature.
        //
        // Declared as a cast from a number rather than written into a string literal, deliberately.
        // FamilyDiff's original embeds both characters RAW in its source, where they are invisible
        // in an editor and make the whole file read as binary to grep and diff - which is exactly
        // how they were nearly lost when this file was ported. Escape sequences are only marginally
        // better; they do not reliably survive a copy-paste round trip through tooling. A cast from
        // a number is unambiguous at every layer, and DelimiterTests pins the values.
        private static readonly string KindSeparator = ((char)0).ToString();
        private static readonly string EndpointSeparator = ((char)1).ToString();

        /// <summary>
        /// Compare <paramref name="reference"/> against <paramref name="current"/> and report the
        /// added/removed/changed parameters, types, and per-cell value changes.
        /// </summary>
        /// <remarks>
        /// Compares literally — see <see cref="DiffMode.Literal"/>. This overload keeps the exact
        /// signature and behaviour it has always had, so every existing caller is unaffected by the
        /// introduction of modes.
        /// </remarks>
        public static FamilyDiffResult Compare(FamilyReference reference, FamilyReference current) =>
            Compare(reference, current, DiffMode.Literal);

        /// <summary>
        /// Compare <paramref name="reference"/> against <paramref name="current"/> under an explicit
        /// <paramref name="mode"/>, and report the added/removed/changed parameters, types, and
        /// per-cell value changes.
        /// </summary>
        /// <remarks>
        /// Mode selection belongs here rather than in any caller: the choice changes how elements
        /// and relations are <i>paired</i>, not just how their cells are rendered, so a caller
        /// cannot implement it by post-filtering the result.
        /// </remarks>
        public static FamilyDiffResult Compare(
            FamilyReference reference, FamilyReference current, DiffMode mode) {
            if (reference == null) throw new ArgumentNullException(nameof(reference));
            if (current == null) throw new ArgumentNullException(nameof(current));

            var context = DiffContext.Build(reference, current, mode);
            var result = new FamilyDiffResult();

            // --- type-name universe (reference order first, then current-only) ---
            var refTypes = reference.Types ?? new List<FamilyTypeSnapshot>();
            var curTypes = current.Types ?? new List<FamilyTypeSnapshot>();
            Dictionary<string, FamilyTypeSnapshot> refByType = ToTypeMap(refTypes);
            Dictionary<string, FamilyTypeSnapshot> curByType = ToTypeMap(curTypes);

            List<string> typeOrder = UnionOrder(
                refTypes.Select(t => t.Name), curTypes.Select(t => t.Name));

            foreach (string typeName in typeOrder) {
                bool inRef = refByType.ContainsKey(typeName);
                bool inCur = curByType.ContainsKey(typeName);
                if (inCur && !inRef) result.AddedTypes.Add(typeName);
                else if (inRef && !inCur) result.RemovedTypes.Add(typeName);
            }

            // --- parameter universe (reference order first, then current-only) ---
            var refParams = (reference.Parameters ?? new List<ParameterDef>())
                .GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First());
            var curParams = (current.Parameters ?? new List<ParameterDef>())
                .GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First());

            List<string> paramOrder = UnionOrder(
                (reference.Parameters ?? new List<ParameterDef>()).Select(p => p.Name),
                (current.Parameters ?? new List<ParameterDef>()).Select(p => p.Name));

            foreach (string paramName in paramOrder) {
                bool inRef = refParams.TryGetValue(paramName, out ParameterDef refDef);
                bool inCur = curParams.TryGetValue(paramName, out ParameterDef curDef);

                var row = new ParameterDiffRow {
                    ParameterName = paramName,
                    ReferenceDefinition = inRef ? refDef : null,
                    CurrentDefinition = inCur ? curDef : null
                };

                if (inCur && !inRef) row.Kind = RowChangeKind.Added;
                else if (inRef && !inCur) row.Kind = RowChangeKind.Removed;
                else if (!DefinitionEquals(refDef, curDef)) row.Kind = RowChangeKind.DefinitionChanged;
                else row.Kind = RowChangeKind.Unchanged;

                // Formula-first evaluation: a formula is family-wide (one per parameter, all types),
                // and any per-type value of a formula-driven parameter is DERIVED — its drift is
                // caused by input parameters, which flag their own rows. So when either side has a
                // formula, cells compare and display the formula ("= <formula>"); values are only
                // compared when neither side has one.
                string? refFormula = inRef ? NormalizeFormula(refDef!.Formula) : null;
                string? curFormula = inCur ? NormalizeFormula(curDef!.Formula) : null;
                bool formulaDriven = refFormula != null || curFormula != null;

                // Per-type cells across the whole type universe.
                foreach (string typeName in typeOrder) {
                    ParameterValue? refVal = GetValue(refByType, typeName, paramName);
                    ParameterValue? curVal = GetValue(curByType, typeName, paramName);
                    if (refVal == null && curVal == null) continue; // parameter absent from this type on both sides

                    CellChangeKind kind;
                    if (refVal != null && curVal != null) {
                        bool equal = formulaDriven
                            ? string.Equals(refFormula, curFormula, StringComparison.Ordinal)
                            : ValueEquals(refVal, curVal, context);
                        kind = equal ? CellChangeKind.Unchanged : CellChangeKind.Changed;
                    }
                    else if (curVal != null)
                        kind = CellChangeKind.Added;
                    else
                        kind = CellChangeKind.Removed;

                    row.Cells[typeName] = new CellDiff {
                        ReferenceValue = refVal == null ? null : (refFormula != null ? "= " + refFormula : refVal.Display),
                        CurrentValue = curVal == null ? null : (curFormula != null ? "= " + curFormula : curVal.Display),
                        Kind = kind
                    };
                }

                result.Rows.Add(row);
            }

            // Family Category: null on either side = unknown (a source that did not record one) ->
            // not a change.
            if (!string.IsNullOrEmpty(reference.Category) && !string.IsNullOrEmpty(current.Category) &&
                !string.Equals(reference.Category, current.Category, StringComparison.Ordinal)) {
                var categoryRow = new ParameterDiffRow {
                    ParameterName = "Family Category",
                    Kind = RowChangeKind.DefinitionChanged // no ParameterDefs -> no chevron, red label via NameCue
                };
                foreach (string typeName in typeOrder) {
                    categoryRow.Cells[typeName] = new CellDiff {
                        ReferenceValue = reference.Category,
                        CurrentValue = current.Category,
                        Kind = CellChangeKind.Changed
                    };
                }
                result.Rows.Insert(0, categoryRow);
            }

            // --- element-level diffs (materials, images, nested families, connectors) ---
            result.ElementDiffs = CompareElements(reference.Elements, current.Elements, context);

            // --- relation-level diffs (dimension/alignment constraints) ---
            result.RelationDiffs = CompareRelations(reference.Dimensions, current.Dimensions, context);

            result.HasChanges =
                result.AddedTypes.Count > 0 ||
                result.RemovedTypes.Count > 0 ||
                result.Rows.Any(r => r.Kind != RowChangeKind.Unchanged) ||
                result.Rows.Any(r => r.Cells.Values.Any(c => c.Kind != CellChangeKind.Unchanged)) ||
                result.ElementDiffs.Any(e => e.HasChanges) ||
                result.RelationDiffs.Any(r => r.HasChanges);

            return result;
        }

        /// <summary>
        /// Pair reference/current element snapshots (UniqueId first, then Category+Name among the
        /// unmatched — so a delete+recreate with the same name reads as changed, not remove+add)
        /// and build a per-element report. Reference order is preserved; current-only elements
        /// append as Added.
        /// </summary>
        private static List<ElementDiffEntry> CompareElements(
            List<ElementSnapshot>? refElements, List<ElementSnapshot>? curElements, DiffContext ctx) {
            var refs = (refElements ?? new List<ElementSnapshot>()).Where(e => e != null).ToList();
            var curs = (curElements ?? new List<ElementSnapshot>()).Where(e => e != null).ToList();

            var matchedCur = new HashSet<ElementSnapshot>();
            var pairs = new List<KeyValuePair<ElementSnapshot?, ElementSnapshot?>>();
            var unmatchedRefs = new List<ElementSnapshot>();

            if (ctx.Mode == DiffMode.Structure) {
                // Structure mode never consults UniqueId: in a document rebuilt from a capture every
                // one of them is fresh, so a UniqueId pass would match nothing and the whole family
                // would read as removed-and-added. Category+Name is the identity that survives.
                //
                // Duplicate keys - several unnamed reference planes, several connectors sharing a
                // name - pair INDEX-WISE, because the match is greedy in reference order over the
                // still-unmatched current elements: the nth reference element with a key takes the
                // nth current element with that key. That is the same shape AddEndpointRows uses for
                // its leftovers, and it is reproducible because the capture writer emits both lists
                // in a deterministic order. It is correct by order rather than by identity, so a
                // family that genuinely reorders same-named siblings will mispair them here; literal
                // mode remains the ground truth for that case.
                foreach (ElementSnapshot re in refs) {
                    ElementSnapshot ce = curs.FirstOrDefault(c => !matchedCur.Contains(c) &&
                        StructuralKeyEquals(c, re));
                    if (ce != null) matchedCur.Add(ce);
                    pairs.Add(new KeyValuePair<ElementSnapshot?, ElementSnapshot?>(re, ce));
                }
                foreach (ElementSnapshot ce in curs.Where(c => !matchedCur.Contains(c)))
                    pairs.Add(new KeyValuePair<ElementSnapshot?, ElementSnapshot?>(null, ce));

                return pairs.Select(p => BuildElementEntry(p.Key, p.Value, ctx)).ToList();
            }

            // Pass 1: UniqueId identity (survives renames).
            foreach (ElementSnapshot re in refs) {
                ElementSnapshot? ce = string.IsNullOrEmpty(re.UniqueId)
                    ? null
                    : curs.FirstOrDefault(c => !matchedCur.Contains(c) &&
                        string.Equals(c.UniqueId, re.UniqueId, StringComparison.Ordinal));
                if (ce != null) {
                    matchedCur.Add(ce);
                    pairs.Add(new KeyValuePair<ElementSnapshot?, ElementSnapshot?>(re, ce));
                } else {
                    unmatchedRefs.Add(re);
                }
            }

            // Pass 2: Category+Name among the leftovers; anything still unmatched is Removed/Added.
            foreach (ElementSnapshot re in unmatchedRefs) {
                ElementSnapshot ce = curs.FirstOrDefault(c => !matchedCur.Contains(c) &&
                    StructuralKeyEquals(c, re));
                if (ce != null) matchedCur.Add(ce);
                pairs.Add(new KeyValuePair<ElementSnapshot?, ElementSnapshot?>(re, ce));
            }
            foreach (ElementSnapshot ce in curs.Where(c => !matchedCur.Contains(c)))
                pairs.Add(new KeyValuePair<ElementSnapshot?, ElementSnapshot?>(null, ce));

            return pairs.Select(p => BuildElementEntry(p.Key, p.Value, ctx)).ToList();
        }

        /// <summary>
        /// The identity that survives a rebuild: coverage category plus display name, ordinal.
        /// Shared by structure-mode element pairing and structure-mode id resolution so the two
        /// cannot disagree about what "the same element" means.
        /// </summary>
        private static bool StructuralKeyEquals(ElementSnapshot? a, ElementSnapshot? b) {
            if (a == null || b == null) return false;
            return string.Equals(a.Category, b.Category, StringComparison.Ordinal)
                && string.Equals(a.Name, b.Name, StringComparison.Ordinal);
        }

        /// <summary>Build one element's diff entry; either side (but not both) may be null.</summary>
        private static ElementDiffEntry BuildElementEntry(
            ElementSnapshot? re, ElementSnapshot? ce, DiffContext ctx) {
            ElementSnapshot identity = (ce ?? re)!;
            var entry = new ElementDiffEntry {
                Category = identity.Category,
                Name = identity.Name,
                UniqueId = identity.UniqueId,
                Kind = re == null ? RowChangeKind.Added
                     : ce == null ? RowChangeKind.Removed
                     : RowChangeKind.Unchanged
            };

            var report = new FamilyDiffResult();

            // A rename of a uid-matched element must SURFACE (VCS-diff semantics), not stay silent:
            // lead the report with an "Element Name" row showing old -> new. (Name-matched pairs
            // have equal names by construction; one-sided elements carry theirs in the entry.)
            if (re != null && ce != null && !string.Equals(re.Name, ce.Name, StringComparison.Ordinal)) {
                var nameRow = new ParameterDiffRow { ParameterName = "Element Name", Kind = RowChangeKind.Unchanged };
                nameRow.Cells[ElementValueColumn] = new CellDiff {
                    ReferenceValue = re.Name,
                    CurrentValue = ce.Name,
                    Kind = CellChangeKind.Changed
                };
                report.Rows.Add(nameRow);
            }

            // Document-scoped identity, literal mode only. Neither field lives in Values, so without
            // these rows a drifted ElementId or UniqueId would be recorded in the capture and
            // reported by nothing - and "diff every recorded aspect" is the whole definition of
            // literal mode. A UniqueId row can only appear on a pair matched by Category+Name in
            // pass 2, where it carries real meaning: the element was deleted and recreated.
            // Structure mode suppresses both by design; that drift is exactly what it normalizes.
            if (ctx.Mode == DiffMode.Literal && re != null && ce != null) {
                AddIdentityRow(report, "Element Id", re.ElementId, ce.ElementId);
                AddIdentityRow(report, "Element UniqueId", re.UniqueId, ce.UniqueId);
            }

            AddMembersRow(report, entry.Kind, re, ce, ctx);
            entry.Geometry = AddGeometryRows(report, entry.Kind, re, ce, ctx);

            // Union over Values AND Associations keys: an association whose parameter carries no
            // snapshotted value (hand-edited/older graphs) still gets a row instead of vanishing.
            List<string> paramOrder = UnionOrder(
                (re?.Values?.Keys ?? Enumerable.Empty<string>())
                    .Concat(re?.Associations?.Keys ?? Enumerable.Empty<string>()),
                (ce?.Values?.Keys ?? Enumerable.Empty<string>())
                    .Concat(ce?.Associations?.Keys ?? Enumerable.Empty<string>()));

            foreach (string paramName in paramOrder) {
                ParameterValue? refVal = GetElementValue(re, paramName);
                ParameterValue? curVal = GetElementValue(ce, paramName);
                string? refAssoc = GetElementAssociation(re, paramName);
                string? curAssoc = GetElementAssociation(ce, paramName);
                if (refVal == null && curVal == null && refAssoc == null && curAssoc == null) continue;

                // One-sided ELEMENTS keep the entry kind on every row. On MATCHED elements, a
                // parameter present on only one side (no value AND no association on the other)
                // is itself an add/remove, so that row gets the same full-row fill.
                bool onRef = refVal != null || refAssoc != null;
                bool onCur = curVal != null || curAssoc != null;
                RowChangeKind rowKind = entry.Kind != RowChangeKind.Unchanged ? entry.Kind
                    : onCur && !onRef ? RowChangeKind.Added
                    : onRef && !onCur ? RowChangeKind.Removed
                    : RowChangeKind.Unchanged;
                var row = new ParameterDiffRow { ParameterName = paramName, Kind = rowKind };

                if (refVal != null || curVal != null) {
                    CellChangeKind kind;
                    if (refVal != null && curVal != null)
                        kind = ValueEquals(refVal, curVal, ctx) ? CellChangeKind.Unchanged : CellChangeKind.Changed;
                    else if (curVal != null)
                        kind = CellChangeKind.Added;
                    else
                        kind = CellChangeKind.Removed;

                    row.Cells[ElementValueColumn] = new CellDiff {
                        ReferenceValue = refVal?.Display,
                        CurrentValue = curVal?.Display,
                        Kind = kind
                    };
                }

                if (refAssoc != null || curAssoc != null) {
                    CellChangeKind assocKind;
                    if (refAssoc != null && curAssoc != null)
                        assocKind = string.Equals(refAssoc, curAssoc, StringComparison.Ordinal)
                            ? CellChangeKind.Unchanged : CellChangeKind.Changed;
                    else if (curAssoc != null)
                        assocKind = CellChangeKind.Added;
                    else
                        assocKind = CellChangeKind.Removed;

                    row.Cells[ElementAssociationColumn] = new CellDiff {
                        ReferenceValue = refAssoc,
                        CurrentValue = curAssoc,
                        Kind = assocKind
                    };
                }

                report.Rows.Add(row);
            }

            report.HasChanges =
                report.Rows.Any(r => r.Kind != RowChangeKind.Unchanged) ||
                report.Rows.Any(r => r.Cells.Values.Any(c => c.Kind != CellChangeKind.Unchanged));
            entry.Report = report;
            return entry;
        }

        /// <summary>
        /// Pair reference/current dimension snapshots and build a per-relation report. Match in two
        /// passes — UniqueId first, then a Kind+endpoint-identity signature among the leftovers
        /// (absorbs stable-reference drift). Reference order is preserved; current-only relations
        /// append as Added.
        /// </summary>
        private static List<RelationDiffEntry> CompareRelations(
            List<DimensionSnapshot>? refDims, List<DimensionSnapshot>? curDims, DiffContext ctx) {
            var curs = (curDims ?? new List<DimensionSnapshot>()).Where(d => d != null).ToList();
            var refs = (refDims ?? new List<DimensionSnapshot>()).Where(d => d != null).ToList();

            var matchedCur = new HashSet<DimensionSnapshot>();
            var pairs = new List<KeyValuePair<DimensionSnapshot?, DimensionSnapshot?>>();
            var unmatchedRefs = new List<DimensionSnapshot>();

            // Pass 1: UniqueId identity (survives stable-reference drift). Structure mode skips
            // straight to the signature pass - the signature is already built from endpoint
            // identity, which structure mode has made portable, so pass 2 alone does the whole job.
            if (ctx.Mode == DiffMode.Structure) {
                unmatchedRefs.AddRange(refs);
            } else {
                foreach (DimensionSnapshot re in refs) {
                    DimensionSnapshot? ce = string.IsNullOrEmpty(re.UniqueId)
                        ? null
                        : curs.FirstOrDefault(c => !matchedCur.Contains(c) &&
                            string.Equals(c.UniqueId, re.UniqueId, StringComparison.Ordinal));
                    if (ce != null) {
                        matchedCur.Add(ce);
                        pairs.Add(new KeyValuePair<DimensionSnapshot?, DimensionSnapshot?>(re, ce));
                    } else {
                        unmatchedRefs.Add(re);
                    }
                }
            }

            // Pass 2: signature = Kind + sorted endpoint-identity multiset, among the leftovers.
            foreach (DimensionSnapshot re in unmatchedRefs) {
                string reSig = RelationSignature(re, ctx);
                DimensionSnapshot ce = curs.FirstOrDefault(c => !matchedCur.Contains(c) &&
                    string.Equals(RelationSignature(c, ctx), reSig, StringComparison.Ordinal));
                if (ce != null) matchedCur.Add(ce);
                pairs.Add(new KeyValuePair<DimensionSnapshot?, DimensionSnapshot?>(re, ce));
            }
            foreach (DimensionSnapshot ce in curs.Where(c => !matchedCur.Contains(c)))
                pairs.Add(new KeyValuePair<DimensionSnapshot?, DimensionSnapshot?>(null, ce));

            return pairs.Select(p => BuildRelationEntry(p.Key, p.Value, ctx)).ToList();
        }

        /// <summary>
        /// Match signature: Kind plus the sorted multiset of endpoint identities.
        /// </summary>
        /// <remarks>
        /// The separators are control characters, and that is load-bearing: they cannot occur in a
        /// Revit stable-reference string, element UniqueId or reference-type name, so no combination
        /// of endpoint identities can forge another combination's signature. A printable separator
        /// would not be safe, and an empty one is actively wrong — joining with "" makes
        /// ["ab", "c"] and ["a", "bc"] produce the same signature, which would pair unrelated
        /// relations in pass 2 of <see cref="CompareRelations"/>.
        ///
        /// See <see cref="KindSeparator"/> and <see cref="EndpointSeparator"/> for why they are
        /// declared as casts from a number rather than written into the literal.
        /// </remarks>
        private static string RelationSignature(DimensionSnapshot d, DiffContext ctx) {
            IEnumerable<string> ids = (d.Endpoints ?? new List<RelationEndpoint>())
                .Select(ep => EndpointIdentity(ep, ctx))
                .OrderBy(s => s, StringComparer.Ordinal);
            return (d.Kind ?? "") + KindSeparator + string.Join(EndpointSeparator, ids);
        }

        /// <summary>
        /// Endpoint identity. Literal: stable reference when present, else element-uid +
        /// reference-type. Structure: the target element's category and name plus the reference
        /// type.
        /// </summary>
        /// <remarks>
        /// Structure mode cannot use the stable reference even though it is the more precise
        /// identity, and that is not an oversight: a stable-reference string is built out of element
        /// ids, so it is exactly as document-scoped as the ids themselves and is fully rewritten by
        /// a rebuild. ElementUniqueId is out for the same reason. What is left - what the endpoint
        /// lands on, by name - is the part a rebuild reproduces.
        /// </remarks>
        private static string EndpointIdentity(RelationEndpoint? ep, DiffContext ctx) {
            if (ep == null) return "";
            if (ctx.Mode == DiffMode.Structure)
                return (ep.ElementCategory ?? "") + "|" + (ep.ElementName ?? "")
                    + "|" + (ep.ReferenceType ?? "");
            if (!string.IsNullOrEmpty(ep.StableReference)) return ep.StableReference!;
            return (ep.ElementUniqueId ?? "") + "|" + (ep.ReferenceType ?? "");
        }

        /// <summary>Build one relation's diff entry; either side (but not both) may be null.</summary>
        private static RelationDiffEntry BuildRelationEntry(
            DimensionSnapshot? re, DimensionSnapshot? ce, DiffContext ctx) {
            DimensionSnapshot identity = (ce ?? re)!;
            var entry = new RelationDiffEntry {
                Category = identity.Kind,
                Name = RelationDisplayName(identity),
                UniqueId = identity.UniqueId,
                ReferenceSnapshot = re,
                CurrentSnapshot = ce,
                Kind = re == null ? RowChangeKind.Added
                     : ce == null ? RowChangeKind.Removed
                     : RowChangeKind.Unchanged
            };

            // One-sided ENTRIES keep the entry kind on every row; matched entries use the Unchanged
            // row kind and carry the signal at cell level (mirrors BuildElementEntry).
            RowChangeKind rowKind = entry.Kind;

            var report = new FamilyDiffResult();

            // Label: only when either side is labeled.
            string? reLabel = re?.Label;
            string? ceLabel = ce?.Label;
            if (reLabel != null || ceLabel != null)
                report.Rows.Add(FieldRow("Label", rowKind, reLabel, ceLabel, StringCellKind(reLabel, ceLabel)));

            // Locked: always present.
            string? reLocked = re == null ? null : (re.IsLocked ? "Yes" : "No");
            string? ceLocked = ce == null ? null : (ce.IsLocked ? "Yes" : "No");
            report.Rows.Add(FieldRow("Locked", rowKind, reLocked, ceLocked, StringCellKind(reLocked, ceLocked)));

            // Value: when either side carries a numeric value or a display string. Equality is on the
            // DOUBLE (with tolerance) when both sides have a value; otherwise ordinal on the display.
            bool reHasValue = re != null && (re.Value.HasValue || !string.IsNullOrEmpty(re.ValueString));
            bool ceHasValue = ce != null && (ce.Value.HasValue || !string.IsNullOrEmpty(ce.ValueString));
            if (reHasValue || ceHasValue) {
                string? reValDisp = re == null ? null : ValueDisplay(re);
                string? ceValDisp = ce == null ? null : ValueDisplay(ce);
                CellChangeKind valKind;
                if (reHasValue && ceHasValue) {
                    bool equal = re!.Value.HasValue && ce!.Value.HasValue
                        ? Math.Abs(re.Value!.Value - ce.Value!.Value) <= DoubleTolerance
                        : string.Equals(reValDisp, ceValDisp, StringComparison.Ordinal);
                    valKind = equal ? CellChangeKind.Unchanged : CellChangeKind.Changed;
                } else if (ceHasValue) {
                    valKind = CellChangeKind.Added;
                } else {
                    valKind = CellChangeKind.Removed;
                }
                report.Rows.Add(FieldRow("Value", rowKind, reValDisp, ceValDisp, valKind));
            }

            // Style: when either side has a style type.
            string? reStyle = re?.StyleType;
            string? ceStyle = ce?.StyleType;
            if (reStyle != null || ceStyle != null)
                report.Rows.Add(FieldRow("Style", rowKind, reStyle, ceStyle, StringCellKind(reStyle, ceStyle)));

            // Equal Constraint: when either side supports the EQ constraint.
            bool reHasEq = re != null && re.AreSegmentsEqual.HasValue;
            bool ceHasEq = ce != null && ce.AreSegmentsEqual.HasValue;
            if (reHasEq || ceHasEq) {
                string? reEq = reHasEq ? (re!.AreSegmentsEqual!.Value ? "Yes" : "No") : null;
                string? ceEq = ceHasEq ? (ce!.AreSegmentsEqual!.Value ? "Yes" : "No") : null;
                report.Rows.Add(FieldRow("Equal Constraint", rowKind, reEq, ceEq, StringCellKind(reEq, ceEq)));
            }

            // Endpoints: pair by identity first (greedy in reference order), then leftovers
            // index-wise. A pure reorder of identical endpoints yields no changed cell; a retarget
            // reads old -> new. Number in reference order; current-only pairs appended.
            AddEndpointRows(report, rowKind, re, ce, ctx);

            report.HasChanges =
                report.Rows.Any(r => r.Kind != RowChangeKind.Unchanged) ||
                report.Rows.Any(r => r.Cells.Values.Any(c => c.Kind != CellChangeKind.Unchanged));
            entry.Report = report;
            return entry;
        }

        private static void AddEndpointRows(
            FamilyDiffResult report, RowChangeKind rowKind,
            DimensionSnapshot? re, DimensionSnapshot? ce, DiffContext ctx) {
            List<RelationEndpoint> reEps = (re?.Endpoints ?? new List<RelationEndpoint>())
                .Where(e => e != null).ToList();
            List<RelationEndpoint> ceEps = (ce?.Endpoints ?? new List<RelationEndpoint>())
                .Where(e => e != null).ToList();

            var matchedCe = new HashSet<RelationEndpoint>();
            var pairOf = new Dictionary<RelationEndpoint, RelationEndpoint?>();
            var leftoverRe = new List<RelationEndpoint>();

            // Pass 1: identity match, greedy in reference order.
            foreach (RelationEndpoint rep in reEps) {
                string id = EndpointIdentity(rep, ctx);
                RelationEndpoint match = ceEps.FirstOrDefault(c => !matchedCe.Contains(c) &&
                    string.Equals(EndpointIdentity(c, ctx), id, StringComparison.Ordinal));
                if (match != null) {
                    matchedCe.Add(match);
                    pairOf[rep] = match;
                } else {
                    leftoverRe.Add(rep);
                }
            }

            // Pass 2: index-wise pairing among the leftovers.
            List<RelationEndpoint> leftoverCe = ceEps.Where(c => !matchedCe.Contains(c)).ToList();
            for (int k = 0; k < leftoverRe.Count; k++) {
                if (k < leftoverCe.Count) {
                    pairOf[leftoverRe[k]] = leftoverCe[k];
                    matchedCe.Add(leftoverCe[k]);
                } else {
                    pairOf[leftoverRe[k]] = null;
                }
            }

            int n = 1;
            foreach (RelationEndpoint rep in reEps) {
                pairOf.TryGetValue(rep, out RelationEndpoint? cep);
                report.Rows.Add(EndpointRow(n++, rowKind, rep, cep, ctx));
            }
            foreach (RelationEndpoint cep in ceEps.Where(c => !matchedCe.Contains(c)))
                report.Rows.Add(EndpointRow(n++, rowKind, null, cep, ctx));
        }

        private static ParameterDiffRow EndpointRow(
            int n, RowChangeKind rowKind, RelationEndpoint? re, RelationEndpoint? ce, DiffContext ctx) {
            string? reDisp = EndpointDisplay(re);
            string? ceDisp = EndpointDisplay(ce);
            CellChangeKind kind;
            if (re != null && ce != null) {
                bool same = string.Equals(
                        EndpointIdentity(re, ctx), EndpointIdentity(ce, ctx), StringComparison.Ordinal)
                    && string.Equals(reDisp, ceDisp, StringComparison.Ordinal);
                kind = same ? CellChangeKind.Unchanged : CellChangeKind.Changed;
            } else if (ce != null) {
                kind = CellChangeKind.Added;
            } else {
                kind = CellChangeKind.Removed;
            }
            return FieldRow("Endpoint " + n, rowKind, reDisp, ceDisp, kind);
        }

        /// <summary>Endpoint display: "Name (Category)", falling back to whatever identity is non-null.</summary>
        private static string? EndpointDisplay(RelationEndpoint? ep) {
            if (ep == null) return null;
            if (!string.IsNullOrEmpty(ep.ElementName)) return ep.ElementName + " (" + ep.ElementCategory + ")";
            if (!string.IsNullOrEmpty(ep.ElementCategory)) return "(" + ep.ElementCategory + ")";
            if (!string.IsNullOrEmpty(ep.StableReference)) return ep.StableReference!;
            if (!string.IsNullOrEmpty(ep.ElementUniqueId)) return ep.ElementUniqueId;
            if (!string.IsNullOrEmpty(ep.ReferenceType)) return ep.ReferenceType;
            return "";
        }

        /// <summary>Display name for a relation: Label, else joined endpoint names, else UniqueId.</summary>
        private static string? RelationDisplayName(DimensionSnapshot d) {
            if (!string.IsNullOrEmpty(d.Label)) return d.Label;
            List<string> names = (d.Endpoints ?? new List<RelationEndpoint>())
                .Where(e => e != null && !string.IsNullOrEmpty(e.ElementName))
                .Select(e => e.ElementName!)
                .ToList();
            if (names.Count > 0) return string.Join(" <-> ", names);
            return d.UniqueId;
        }

        /// <summary>Value display: the units-aware string when present, else the raw double ("R", invariant).</summary>
        private static string? ValueDisplay(DimensionSnapshot d) {
            if (!string.IsNullOrEmpty(d.ValueString)) return d.ValueString;
            if (d.Value.HasValue) return d.Value.Value.ToString("R", CultureInfo.InvariantCulture);
            return null;
        }

        /// <summary>Cell kind for a string-valued relation field: both/one-sided → Changed/Added/Removed.</summary>
        private static CellChangeKind StringCellKind(string? reVal, string? ceVal) {
            if (reVal != null && ceVal != null)
                return string.Equals(reVal, ceVal, StringComparison.Ordinal)
                    ? CellChangeKind.Unchanged : CellChangeKind.Changed;
            if (ceVal != null) return CellChangeKind.Added;
            if (reVal != null) return CellChangeKind.Removed;
            return CellChangeKind.Unchanged;
        }

        /// <summary>One relation-report field row: a single cell under the "Value" pseudo-column.</summary>
        private static ParameterDiffRow FieldRow(
            string name, RowChangeKind rowKind, string? refDisp, string? curDisp, CellChangeKind cellKind) {
            var row = new ParameterDiffRow { ParameterName = name, Kind = rowKind };
            row.Cells[ElementValueColumn] = new CellDiff {
                ReferenceValue = refDisp,
                CurrentValue = curDisp,
                Kind = cellKind
            };
            return row;
        }

        private static ParameterValue? GetElementValue(ElementSnapshot? snap, string paramName) {
            if (snap?.Values == null) return null;
            return snap.Values.TryGetValue(paramName, out ParameterValue v) ? v : null;
        }

        private static string? GetElementAssociation(ElementSnapshot? snap, string paramName) {
            if (snap?.Associations == null) return null;
            return snap.Associations.TryGetValue(paramName, out string assoc) ? assoc : null;
        }

        private static Dictionary<string, FamilyTypeSnapshot> ToTypeMap(IEnumerable<FamilyTypeSnapshot> types) {
            var map = new Dictionary<string, FamilyTypeSnapshot>(StringComparer.Ordinal);
            foreach (var t in types)
                if (t?.Name != null && !map.ContainsKey(t.Name)) map[t.Name] = t;
            return map;
        }

        private static ParameterValue? GetValue(
            Dictionary<string, FamilyTypeSnapshot> byType, string typeName, string paramName) {
            if (!byType.TryGetValue(typeName, out FamilyTypeSnapshot snap) || snap.Values == null) return null;
            return snap.Values.TryGetValue(paramName, out ParameterValue v) ? v : null;
        }

        /// <summary>A blank/whitespace formula counts as "no formula" — only real formula text drives formula-first cells.</summary>
        private static string? NormalizeFormula(string? formula) =>
            string.IsNullOrWhiteSpace(formula) ? null : formula;

        /// <summary>Ordered union: every name from <paramref name="first"/> in order, then names unique to <paramref name="second"/>.</summary>
        private static List<string> UnionOrder(IEnumerable<string?> first, IEnumerable<string?> second) {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (string? n in first) if (n != null && seen.Add(n)) order.Add(n);
            foreach (string? n in second) if (n != null && seen.Add(n)) order.Add(n);
            return order;
        }

        /// <summary>Definition equality across every identity/metadata field except the name.</summary>
        private static bool DefinitionEquals(ParameterDef a, ParameterDef b) {
            return GetDefinitionChanges(a, b).Count == 0;
        }

        /// <summary>
        /// Per-field diff of a parameter's definition/identity metadata: every field
        /// <see cref="DefinitionEquals"/> compares, in the same order, so a caller can render
        /// exactly what changed instead of a bare "DefinitionChanged" flag. Both arguments are
        /// expected non-null; callers guarantee the parameter exists on both sides.
        /// </summary>
        public static List<DefinitionFieldChange> GetDefinitionChanges(ParameterDef reference, ParameterDef current) {
            var changes = new List<DefinitionFieldChange>();

            // Another Revit release can give the same id another version.
            if (!TypeIds.Same(reference.DataTypeId, current.DataTypeId))
                AddIfDifferent(changes, "DataTypeId", reference.DataTypeId, current.DataTypeId);
            if (!TypeIds.Same(reference.GroupTypeId, current.GroupTypeId))
                AddIfDifferent(changes, "GroupTypeId", reference.GroupTypeId, current.GroupTypeId);
            if (reference.IsInstance != current.IsInstance) {
                changes.Add(new DefinitionFieldChange {
                    FieldName = "IsInstance",
                    ReferenceValue = reference.IsInstance ? "Instance" : "Type",
                    CurrentValue = current.IsInstance ? "Instance" : "Type"
                });
            }
            AddIfDifferent(changes, "Formula", reference.Formula, current.Formula);
            AddIfDifferent(changes, "StorageType", reference.StorageType, current.StorageType);
            if (reference.IsShared != current.IsShared) {
                changes.Add(new DefinitionFieldChange {
                    FieldName = "IsShared",
                    ReferenceValue = reference.IsShared.ToString(),
                    CurrentValue = current.IsShared.ToString()
                });
            }
            AddIfDifferent(changes, "SharedGuid", reference.SharedGuid, current.SharedGuid);
            AddIfDifferent(changes, "BuiltInId", reference.BuiltInId, current.BuiltInId);

            return changes;
        }

        private static void AddIfDifferent(
            List<DefinitionFieldChange> changes, string fieldName, string? referenceValue, string? currentValue) {
            if (!string.Equals(referenceValue, currentValue, StringComparison.Ordinal)) {
                changes.Add(new DefinitionFieldChange {
                    FieldName = fieldName,
                    ReferenceValue = referenceValue,
                    CurrentValue = currentValue
                });
            }
        }

        private static bool ValueEquals(ParameterValue a, ParameterValue b, DiffContext ctx) {
            return NullableDoubleEquals(a.AsDouble, b.AsDouble)
                && a.AsInteger == b.AsInteger
                && string.Equals(a.AsString, b.AsString, StringComparison.Ordinal)
                && ElementIdEquals(a, b, ctx);
        }

        /// <summary>
        /// Compare the ElementId slot of two values. Literal: ordinal on the raw number. Structure:
        /// resolve each id to the element it points at and compare that element's identity.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the method the whole ElementId capture exists to make possible. An id-valued
        /// parameter - a nested instance's Type Id, an element's Host Id or Design Option - stores a
        /// bare document-scoped number. Comparing those numbers literally reports a change every
        /// time a family is rebuilt or reloaded, and comparing them not at all loses the retarget
        /// that the number is the only evidence of. Resolving the number to the captured element it
        /// names gives an identity that means the same thing in both documents.
        /// </para>
        /// <para>
        /// The fallbacks are ordered by how much they can be trusted, and every one of them is
        /// reachable in a real capture: not every id names an element the capture contains (a
        /// material, a level, a symbol living outside the family document), and for those the
        /// display string is the best structural evidence available - but only when there IS one.
        /// <c>FamilyDocumentReader.ReadElementValue</c> uses Revit's <c>AsValueString()</c> when it
        /// is non-empty and otherwise echoes the raw id into the display, so a display that equals
        /// its own id is not evidence at all. See <see cref="IsIdEcho"/>.
        /// </para>
        /// </remarks>
        private static bool ElementIdEquals(ParameterValue a, ParameterValue b, DiffContext ctx) {
            string? ra = a.AsElementId;
            string? rb = b.AsElementId;

            if (ctx.Mode == DiffMode.Literal)
                return string.Equals(ra, rb, StringComparison.Ordinal);

            // Neither side is an id-valued parameter at all.
            if (ra == null && rb == null) return true;
            if (ra == null || rb == null) return false;

            // NOTE: there is deliberately no "the two id strings are equal, so return true"
            // shortcut here, tempting as it looks. Equal ids do NOT imply equal targets in the case
            // this mode exists for: a rebuild reassigns ids, so the same number routinely names a
            // different element on each side. Short-circuiting on it made a genuine retarget
            // invisible whenever the old and new ids happened to collide - a false negative in
            // precisely the mode whose job is to catch retargets. Resolve first, always.

            // Ids at or below zero are not document-scoped and so are never drift: -1 is
            // InvalidElementId ("no host", "no design option") and the negatives below it are
            // built-in category and parameter ids, identical in every document. They mean the same
            // thing everywhere, so they are compared as written.
            if (IsStableId(ra) || IsStableId(rb))
                return string.Equals(ra, rb, StringComparison.Ordinal);

            ElementSnapshot? ta = ctx.ResolveReference(ra);
            ElementSnapshot? tb = ctx.ResolveCurrent(rb);
            if (ta != null && tb != null) return StructuralKeyEquals(ta, tb);

            // Unresolvable on at least one side - the target is not among the captured elements, so
            // the display is the only evidence left. When BOTH displays are bare id echoes there is
            // no evidence: comparing them is the raw-number comparison this mode exists to avoid,
            // and the difference between them is renumbering, which is precisely what a display was
            // supposed to see past. Type Id is exactly that case in every real capture - the reader
            // emits no FamilySymbol snapshot, so it resolves on neither side, and Revit returns no
            // value string for it - and comparing those echoes reported every nested instance of a
            // rebuilt family as changed.
            //
            // One echo and one real display still falls through: a side that names its target is
            // evidence, and disagreeing with a side that cannot is a difference worth reporting.
            if (IsIdEcho(a, ra) && IsIdEcho(b, rb)) return true;

            return string.Equals(a.Display, b.Display, StringComparison.Ordinal);
        }

        /// <summary>
        /// Whether a value's display says nothing beyond the id itself - either no display was
        /// recorded, or the reader echoed the raw number because Revit had no value string for the
        /// target. Such a display cannot say WHAT the id names, so neither its agreement nor its
        /// disagreement carries structural meaning.
        /// </summary>
        private static bool IsIdEcho(ParameterValue value, string id) =>
            value.Display == null || string.Equals(value.Display, id, StringComparison.Ordinal);

        /// <summary>
        /// Whether an id is document-independent: <c>InvalidElementId</c> (-1) or a built-in
        /// category/parameter id, all of which are negative and identical across documents. A value
        /// that is not an integer at all is not treated as stable — it goes on to be resolved.
        /// </summary>
        private static bool IsStableId(string id) =>
            long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            && value <= 0;

        /// <summary>
        /// Add a row for a document-scoped identity field, but only when both sides recorded one and
        /// the two actually differ.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Skipping the equal case keeps an unchanged UniqueId on every matched element from burying
        /// the report.
        /// </para>
        /// <para>
        /// Skipping the one-sided case is the schema's absence rule, not a convenience. A null here
        /// means "this capture did not record the field", which is not the same claim as "the field
        /// changed" — and treating it as a change would make every capture taken before ElementIds
        /// existed report every one of its elements as modified when diffed against a current one.
        /// A file that never made a claim cannot be said to disagree.
        /// </para>
        /// </remarks>
        private static void AddIdentityRow(
            FamilyDiffResult report, string name, string? refValue, string? curValue) {
            if (refValue == null || curValue == null) return;
            if (string.Equals(refValue, curValue, StringComparison.Ordinal)) return;
            report.Rows.Add(FieldRow(
                name, RowChangeKind.Unchanged, refValue, curValue, StringCellKind(refValue, curValue)));
        }

        /// <summary>
        /// Compare the members of a combination. Literal: their UniqueIds. Structure: the category and
        /// name of each, as a rebuilt family has new UniqueIds.
        /// </summary>
        /// <remarks>No row for a matched element when one side did not record them: see <see cref="AddIdentityRow"/>.</remarks>
        private static void AddMembersRow(
            FamilyDiffResult report, RowChangeKind entryKind,
            ElementSnapshot? re, ElementSnapshot? ce, DiffContext ctx) {
            if (re?.Members == null && ce?.Members == null) return;
            if (re != null && ce != null && (re.Members == null || ce.Members == null)) return;

            CellChangeKind kind = re == null ? CellChangeKind.Added
                : ce == null ? CellChangeKind.Removed
                : MemberKeys(re.Members!, ctx, ctx.ResolveReferenceMember)
                    .SequenceEqual(MemberKeys(ce.Members!, ctx, ctx.ResolveCurrentMember), StringComparer.Ordinal)
                    ? CellChangeKind.Unchanged : CellChangeKind.Changed;
            report.Rows.Add(FieldRow(
                "Members", entryKind, MembersDisplay(re?.Members), MembersDisplay(ce?.Members), kind));
        }

        private static IEnumerable<string> MemberKeys(
            List<string> members, DiffContext ctx, Func<string, ElementSnapshot?> resolve) =>
            members
                .Select(m => {
                    if (ctx.Mode == DiffMode.Literal) return m;
                    // A member that the capture does not have still counts as one.
                    ElementSnapshot? target = resolve(m);
                    return target == null ? string.Empty : target.Category + KindSeparator + target.Name;
                })
                .OrderBy(k => k, StringComparer.Ordinal);

        private static string? MembersDisplay(List<string>? members) =>
            members == null ? null : string.Join(", ", members);

        /// <summary>
        /// Compare the recorded geometry: one row for the shapes and one for where they are, so that a
        /// moved element and a reshaped one read differently.
        /// </summary>
        /// <remarks>
        /// No rows for a matched element when one capture read no geometry at all, by the absence rule
        /// of <see cref="AddIdentityRow"/>. When both did, an element that has geometry on one side only
        /// has gained or lost it. A change of the materials gets no row, but a summary that left them out
        /// does: it says that there are several, so nobody can say that they are the same.
        /// </remarks>
        /// <returns>Null unless both sides have geometry.</returns>
        private static GeometryChange? AddGeometryRows(
            FamilyDiffResult report, RowChangeKind entryKind,
            ElementSnapshot? re, ElementSnapshot? ce, DiffContext ctx) {
            if (re?.Geometry == null && ce?.Geometry == null) return null;
            if (re != null && ce != null
                && (ctx.ReferenceShapes == null || ctx.CurrentShapes == null)) return null;

            GeometryChange? change = null;
            CellChangeKind shape, placement;
            RowChangeKind rowKind = entryKind;
            if (re?.Geometry != null && ce?.Geometry != null) {
                change = GeometryChanges.Classify(
                    re.Geometry, ce.Geometry, ctx.ReferenceShapes!, ctx.CurrentShapes!);
                shape = change == GeometryChange.ShapeChanged || change == GeometryChange.ShapeChangedAndMoved
                    ? CellChangeKind.Changed : CellChangeKind.Unchanged;
                placement = change == GeometryChange.Moved || change == GeometryChange.ShapeChangedAndMoved
                    ? CellChangeKind.Changed : CellChangeKind.Unchanged;
            } else {
                bool gained = re?.Geometry == null;
                shape = placement = gained ? CellChangeKind.Added : CellChangeKind.Removed;
                if (entryKind == RowChangeKind.Unchanged)
                    rowKind = gained ? RowChangeKind.Added : RowChangeKind.Removed;
            }

            report.Rows.Add(FieldRow(
                "Geometry Shape", rowKind, ShapeDisplay(re?.Geometry), ShapeDisplay(ce?.Geometry), shape));
            report.Rows.Add(FieldRow(
                "Geometry Placement", rowKind,
                PlacementDisplay(re?.Geometry), PlacementDisplay(ce?.Geometry), placement));
            if (re?.Geometry != null && ce?.Geometry != null
                && (GeometryChanges.LeavesOutMaterials(re.Geometry) || GeometryChanges.LeavesOutMaterials(ce.Geometry)))
                report.Rows.Add(FieldRow(
                    "Geometry Materials", rowKind,
                    MaterialsDisplay(re.Geometry), MaterialsDisplay(ce.Geometry), CellChangeKind.NotCompared));
            return change;
        }

        private static string MaterialsDisplay(NodeGeometry geometry) =>
            GeometryChanges.LeavesOutMaterials(geometry) ? "left out by a summary" : "recorded";

        /// <summary>The start of each shape's key, which is enough to find it in the file.</summary>
        private static string? ShapeDisplay(NodeGeometry? geometry) => geometry == null ? null
            : string.Join(", ", geometry.Shapes.Select(s =>
                s.Shape == null ? "?" : s.Shape.Length > 12 ? s.Shape.Substring(0, 12) : s.Shape));

        /// <summary>
        /// Each shape's origin, in feet. A turn about the origin shows the same text on both sides,
        /// though the cell's kind is right.
        /// </summary>
        private static string? PlacementDisplay(NodeGeometry? geometry) => geometry == null ? null
            : string.Join(", ", geometry.Shapes.Select(s => {
                PointDef? at = s.Placement?.Origin;
                return at == null ? "?" : string.Format(
                    CultureInfo.InvariantCulture, "({0:0.######}, {1:0.######}, {2:0.######})", at.X, at.Y, at.Z);
            }));

        private static bool NullableDoubleEquals(double? a, double? b) {
            if (!a.HasValue && !b.HasValue) return true;
            if (a.HasValue != b.HasValue) return false;
            return Math.Abs(a!.Value - b!.Value) <= DoubleTolerance;
        }

        /// <summary>
        /// The mode, plus the per-side ElementId → element lookup that structure mode resolves
        /// references through. Built once per <see cref="Compare(FamilyReference, FamilyReference, DiffMode)"/>
        /// call rather than per cell, because an id-valued parameter on every element of a large
        /// family would otherwise rescan the element list once per comparison.
        /// </summary>
        private sealed class DiffContext {
            private readonly Dictionary<string, ElementSnapshot> _referenceById;
            private readonly Dictionary<string, ElementSnapshot> _currentById;
            private readonly Dictionary<string, ElementSnapshot> _referenceByUniqueId;
            private readonly Dictionary<string, ElementSnapshot> _currentByUniqueId;

            private DiffContext(
                DiffMode mode,
                Dictionary<string, ElementSnapshot> referenceById,
                Dictionary<string, ElementSnapshot> currentById,
                Dictionary<string, ElementSnapshot> referenceByUniqueId,
                Dictionary<string, ElementSnapshot> currentByUniqueId,
                Dictionary<string, GeometryBlob>? referenceShapes,
                Dictionary<string, GeometryBlob>? currentShapes) {
                Mode = mode;
                ReferenceShapes = referenceShapes;
                CurrentShapes = currentShapes;
                _referenceById = referenceById;
                _currentById = currentById;
                _referenceByUniqueId = referenceByUniqueId;
                _currentByUniqueId = currentByUniqueId;
            }

            public DiffMode Mode { get; }

            /// <summary>The reference's shape table. Null when it read no geometry.</summary>
            public Dictionary<string, GeometryBlob>? ReferenceShapes { get; }

            /// <summary>The same for the current side.</summary>
            public Dictionary<string, GeometryBlob>? CurrentShapes { get; }

            public static DiffContext Build(
                FamilyReference reference, FamilyReference current, DiffMode mode) {
                // Literal mode never resolves an id, so building the indexes would be pure waste on
                // the overwhelmingly common path.
                if (mode == DiffMode.Literal)
                    return new DiffContext(
                        mode, Empty(), Empty(), Empty(), Empty(), reference.Geometry, current.Geometry);

                return new DiffContext(
                    mode,
                    Index(reference.Elements, e => e.ElementId), Index(current.Elements, e => e.ElementId),
                    Index(reference.Elements, e => e.UniqueId), Index(current.Elements, e => e.UniqueId),
                    reference.Geometry, current.Geometry);
            }

            public ElementSnapshot? ResolveReference(string id) => Lookup(_referenceById, id);

            public ElementSnapshot? ResolveCurrent(string id) => Lookup(_currentById, id);

            public ElementSnapshot? ResolveReferenceMember(string uniqueId) => Lookup(_referenceByUniqueId, uniqueId);

            public ElementSnapshot? ResolveCurrentMember(string uniqueId) => Lookup(_currentByUniqueId, uniqueId);

            private static ElementSnapshot? Lookup(Dictionary<string, ElementSnapshot> index, string id) =>
                index.TryGetValue(id, out ElementSnapshot found) ? found : null;

            private static Dictionary<string, ElementSnapshot> Empty() =>
                new Dictionary<string, ElementSnapshot>(StringComparer.Ordinal);

            /// <summary>
            /// Index the captured elements by their recorded ElementId or UniqueId. First writer wins on a
            /// duplicate: an id is unique within a Revit document, so a collision means a
            /// hand-edited or merged file, and silently preferring one entry keeps the diff running
            /// where throwing would make the whole comparison unavailable.
            /// </summary>
            private static Dictionary<string, ElementSnapshot> Index(
                List<ElementSnapshot>? elements, Func<ElementSnapshot, string?> key) {
                var index = Empty();
                foreach (ElementSnapshot element in elements ?? new List<ElementSnapshot>()) {
                    string? id = element == null ? null : key(element);
                    if (string.IsNullOrEmpty(id)) continue;
                    if (!index.ContainsKey(id!)) index[id!] = element!;
                }
                return index;
            }
        }
    }
}
