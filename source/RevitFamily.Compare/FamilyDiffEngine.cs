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
// Plane, Geometry) out of the element diff. RevitFamily's legacy readers promote every famref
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

namespace RevitFamily.Compare {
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
        public static FamilyDiffResult Compare(FamilyReference reference, FamilyReference current) {
            if (reference == null) throw new ArgumentNullException(nameof(reference));
            if (current == null) throw new ArgumentNullException(nameof(current));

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
                            : ValueEquals(refVal, curVal);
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
            result.ElementDiffs = CompareElements(reference.Elements, current.Elements);

            // --- relation-level diffs (dimension/alignment constraints) ---
            result.RelationDiffs = CompareRelations(reference.Dimensions, current.Dimensions);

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
            List<ElementSnapshot>? refElements, List<ElementSnapshot>? curElements) {
            var refs = (refElements ?? new List<ElementSnapshot>()).Where(e => e != null).ToList();
            var curs = (curElements ?? new List<ElementSnapshot>()).Where(e => e != null).ToList();

            var matchedCur = new HashSet<ElementSnapshot>();
            var pairs = new List<KeyValuePair<ElementSnapshot?, ElementSnapshot?>>();
            var unmatchedRefs = new List<ElementSnapshot>();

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
                    string.Equals(c.Category, re.Category, StringComparison.Ordinal) &&
                    string.Equals(c.Name, re.Name, StringComparison.Ordinal));
                if (ce != null) matchedCur.Add(ce);
                pairs.Add(new KeyValuePair<ElementSnapshot?, ElementSnapshot?>(re, ce));
            }
            foreach (ElementSnapshot ce in curs.Where(c => !matchedCur.Contains(c)))
                pairs.Add(new KeyValuePair<ElementSnapshot?, ElementSnapshot?>(null, ce));

            return pairs.Select(p => BuildElementEntry(p.Key, p.Value)).ToList();
        }

        /// <summary>Build one element's diff entry; either side (but not both) may be null.</summary>
        private static ElementDiffEntry BuildElementEntry(ElementSnapshot? re, ElementSnapshot? ce) {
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
                        kind = ValueEquals(refVal, curVal) ? CellChangeKind.Unchanged : CellChangeKind.Changed;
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
            List<DimensionSnapshot>? refDims, List<DimensionSnapshot>? curDims) {
            var curs = (curDims ?? new List<DimensionSnapshot>()).Where(d => d != null).ToList();
            var refs = (refDims ?? new List<DimensionSnapshot>()).Where(d => d != null).ToList();

            var matchedCur = new HashSet<DimensionSnapshot>();
            var pairs = new List<KeyValuePair<DimensionSnapshot?, DimensionSnapshot?>>();
            var unmatchedRefs = new List<DimensionSnapshot>();

            // Pass 1: UniqueId identity (survives stable-reference drift).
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

            // Pass 2: signature = Kind + sorted endpoint-identity multiset, among the leftovers.
            foreach (DimensionSnapshot re in unmatchedRefs) {
                string reSig = RelationSignature(re);
                DimensionSnapshot ce = curs.FirstOrDefault(c => !matchedCur.Contains(c) &&
                    string.Equals(RelationSignature(c), reSig, StringComparison.Ordinal));
                if (ce != null) matchedCur.Add(ce);
                pairs.Add(new KeyValuePair<DimensionSnapshot?, DimensionSnapshot?>(re, ce));
            }
            foreach (DimensionSnapshot ce in curs.Where(c => !matchedCur.Contains(c)))
                pairs.Add(new KeyValuePair<DimensionSnapshot?, DimensionSnapshot?>(null, ce));

            return pairs.Select(p => BuildRelationEntry(p.Key, p.Value)).ToList();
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
        private static string RelationSignature(DimensionSnapshot d) {
            IEnumerable<string> ids = (d.Endpoints ?? new List<RelationEndpoint>())
                .Select(EndpointIdentity)
                .OrderBy(s => s, StringComparer.Ordinal);
            return (d.Kind ?? "") + KindSeparator + string.Join(EndpointSeparator, ids);
        }

        /// <summary>Endpoint identity: stable reference when present, else element-uid + reference-type.</summary>
        private static string EndpointIdentity(RelationEndpoint? ep) {
            if (ep == null) return "";
            if (!string.IsNullOrEmpty(ep.StableReference)) return ep.StableReference!;
            return (ep.ElementUniqueId ?? "") + "|" + (ep.ReferenceType ?? "");
        }

        /// <summary>Build one relation's diff entry; either side (but not both) may be null.</summary>
        private static RelationDiffEntry BuildRelationEntry(DimensionSnapshot? re, DimensionSnapshot? ce) {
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
            AddEndpointRows(report, rowKind, re, ce);

            report.HasChanges =
                report.Rows.Any(r => r.Kind != RowChangeKind.Unchanged) ||
                report.Rows.Any(r => r.Cells.Values.Any(c => c.Kind != CellChangeKind.Unchanged));
            entry.Report = report;
            return entry;
        }

        private static void AddEndpointRows(
            FamilyDiffResult report, RowChangeKind rowKind, DimensionSnapshot? re, DimensionSnapshot? ce) {
            List<RelationEndpoint> reEps = (re?.Endpoints ?? new List<RelationEndpoint>())
                .Where(e => e != null).ToList();
            List<RelationEndpoint> ceEps = (ce?.Endpoints ?? new List<RelationEndpoint>())
                .Where(e => e != null).ToList();

            var matchedCe = new HashSet<RelationEndpoint>();
            var pairOf = new Dictionary<RelationEndpoint, RelationEndpoint?>();
            var leftoverRe = new List<RelationEndpoint>();

            // Pass 1: identity match, greedy in reference order.
            foreach (RelationEndpoint rep in reEps) {
                string id = EndpointIdentity(rep);
                RelationEndpoint match = ceEps.FirstOrDefault(c => !matchedCe.Contains(c) &&
                    string.Equals(EndpointIdentity(c), id, StringComparison.Ordinal));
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
                report.Rows.Add(EndpointRow(n++, rowKind, rep, cep));
            }
            foreach (RelationEndpoint cep in ceEps.Where(c => !matchedCe.Contains(c)))
                report.Rows.Add(EndpointRow(n++, rowKind, null, cep));
        }

        private static ParameterDiffRow EndpointRow(
            int n, RowChangeKind rowKind, RelationEndpoint? re, RelationEndpoint? ce) {
            string? reDisp = EndpointDisplay(re);
            string? ceDisp = EndpointDisplay(ce);
            CellChangeKind kind;
            if (re != null && ce != null) {
                bool same = string.Equals(EndpointIdentity(re), EndpointIdentity(ce), StringComparison.Ordinal)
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

            AddIfDifferent(changes, "DataTypeId", reference.DataTypeId, current.DataTypeId);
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

        private static bool ValueEquals(ParameterValue a, ParameterValue b) {
            return NullableDoubleEquals(a.AsDouble, b.AsDouble)
                && a.AsInteger == b.AsInteger
                && string.Equals(a.AsString, b.AsString, StringComparison.Ordinal)
                && string.Equals(a.AsElementId, b.AsElementId, StringComparison.Ordinal);
        }

        private static bool NullableDoubleEquals(double? a, double? b) {
            if (!a.HasValue && !b.HasValue) return true;
            if (a.HasValue != b.HasValue) return false;
            return Math.Abs(a!.Value - b!.Value) <= DoubleTolerance;
        }
    }
}
