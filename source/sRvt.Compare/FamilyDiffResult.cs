// Ported from FamilyDiff\FamilyDiff\DiffEngine\FamilyDiffResult.cs (phase 2).
//
// FORMATTING IS THE ORIGINAL'S, DELIBERATELY. This file keeps FamilyDiff's K&R braces and
// layout rather than sRvt's Allman style, so that `diff` against the original stays
// readable for as long as both copies exist. FamilyDiff keeps its copy until phase 3; being
// able to diff the two files is the cheapest audit that this port is faithful. Reformat once
// the original is deleted, not before.
//
// ONE DELIBERATE DEVIATION: the RelationBaselineMissing property is gone. In FamilyDiff it
// carried "the reference sidecar predates schema v4, so there is no dimension baseline to diff
// against" and suppressed relation reporting. sRvt's readers promote every famref to
// canonical v1, which erases the version signal that flag was inferred from, and the decision
// for this library is that the engine reports what the data says: if the dimensions differ,
// that is a difference. A capture-coverage gap therefore reads as an add/remove flood rather
// than being silently swallowed. See docs\PLAN.md, phase 2.
//
// NULLABILITY: every string and reference-typed member here is nullable, and that is not laziness.
// These types are a projection of the schema v1 model, whose members are nullable for documented
// reasons (a capture that never recorded a field writes null, and null means "not recorded"). A
// diff of two such models cannot manufacture non-null where its inputs had none. The collection
// properties are the exception - they are pre-initialized and never null.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace sRvt.Compare {
    /// <summary>How a parameter row changed between reference and current.</summary>
    public enum RowChangeKind {
        Unchanged,
        Added,
        Removed,
        /// <summary>Same parameter, changed metadata: data type, group, or instance/type flag.</summary>
        DefinitionChanged
    }

    /// <summary>Per-(parameter × type) cell change status.</summary>
    public enum CellChangeKind {
        Unchanged,
        Changed,
        Added,
        Removed,
        /// <summary>
        /// One side or both left the value out and said so, so whether it changed is not known. Not
        /// <see cref="Unchanged"/>, so it counts for <see cref="FamilyDiffResult.HasChanges"/>.
        /// </summary>
        NotCompared
    }

    /// <summary>
    /// Result of comparing two <see cref="FamilyReference"/> snapshots: rows keyed by parameter,
    /// cells keyed by type name, plus added/removed type lists. Directly consumable by a UI
    /// viewmodel and renderable as plain text (<see cref="ToDisplayText"/>).
    /// </summary>
    public class FamilyDiffResult {
        /// <summary>Whether anything changed, or could not be compared (<see cref="CellChangeKind.NotCompared"/>).</summary>
        public bool HasChanges { get; set; }
        public List<ParameterDiffRow> Rows { get; set; } = new List<ParameterDiffRow>();
        public List<string> AddedTypes { get; set; } = new List<string>();
        public List<string> RemovedTypes { get; set; } = new List<string>();
        /// <summary>
        /// Per-element diffs (materials, images, nested families, connectors). Each entry carries
        /// its own nested <see cref="FamilyDiffResult"/> report whose cells use the pseudo-column
        /// keys "Value" and "Association", so the same grid viewmodel renders it.
        /// </summary>
        public List<ElementDiffEntry> ElementDiffs { get; set; } = new List<ElementDiffEntry>();

        /// <summary>
        /// Per-relation diffs (dimension/alignment constraints). Each entry carries its own nested
        /// <see cref="FamilyDiffResult"/> report whose cells use the pseudo-column key "Value", so
        /// the same grid viewmodel renders it.
        /// </summary>
        public List<RelationDiffEntry> RelationDiffs { get; set; } = new List<RelationDiffEntry>();

        /// <summary>
        /// Plain-text rendering: a summary line followed by one line per changed row (and per
        /// changed cell), plus any added/removed types. Returns a short "No differences." message
        /// when nothing changed.
        /// </summary>
        public string ToDisplayText() {
            if (!HasChanges)
                return "No differences.";

            var sb = new StringBuilder();

            int added = Rows.Count(r => r.Kind == RowChangeKind.Added);
            int removed = Rows.Count(r => r.Kind == RowChangeKind.Removed);
            int defChanged = Rows.Count(r => r.Kind == RowChangeKind.DefinitionChanged);
            // Count every value-level cell change (Changed, and Added/Removed values on surviving
            // rows); cells on Added/Removed rows are implied by the row and not counted again.
            int changedCells = Rows
                .Where(r => r.Kind == RowChangeKind.Unchanged || r.Kind == RowChangeKind.DefinitionChanged)
                .Sum(r => r.Cells.Values.Count(c => c.Kind != CellChangeKind.Unchanged));

            sb.Append("Family differences: ")
              .Append(added).Append(" added, ")
              .Append(removed).Append(" removed, ")
              .Append(defChanged).Append(" definition-changed, ")
              .Append(changedCells).Append(" changed value(s)");
            if (AddedTypes.Count > 0 || RemovedTypes.Count > 0) {
                sb.Append("; types +").Append(AddedTypes.Count).Append("/-").Append(RemovedTypes.Count);
            }
            int changedElements = ElementDiffs.Count(e => e != null && (e.Kind != RowChangeKind.Unchanged || ChangedCells(e) > 0));
            if (changedElements > 0)
                sb.Append("; ").Append(changedElements).Append(" changed element(s)");
            int changedRelations = RelationDiffs.Count(r => r != null && r.HasChanges);
            if (changedRelations > 0)
                sb.Append("; ").Append(changedRelations).Append(" changed relation(s)");
            int notCompared = ElementDiffs.Count(e => e != null && NotCompared(e).Any());
            if (notCompared > 0)
                sb.Append("; ").Append(notCompared).Append(" element(s) not fully compared");
            sb.AppendLine(".");

            if (AddedTypes.Count > 0)
                sb.Append("Added types: ").AppendLine(string.Join(", ", AddedTypes));
            if (RemovedTypes.Count > 0)
                sb.Append("Removed types: ").AppendLine(string.Join(", ", RemovedTypes));

            foreach (ElementDiffEntry element in ElementDiffs.Where(e => e != null && e.HasChanges)) {
                sb.Append("~ ").Append(element.Category).Append(": ").Append(element.Name)
                  .Append(" [").Append(element.Kind).Append("] ")
                  .Append(ChangedCells(element)).Append(" changed cell(s)");
                foreach (string? name in NotCompared(element))
                    sb.Append("; not compared: ").Append(name);
                sb.AppendLine();
            }

            foreach (RelationDiffEntry relation in RelationDiffs.Where(r => r != null && r.HasChanges)) {
                int changedCellCount = relation.Report?.Rows
                    .Sum(r => r.Cells.Values.Count(c => c.Kind != CellChangeKind.Unchanged)) ?? 0;
                sb.Append("~ ").Append(relation.Category).Append(": ").Append(relation.Name)
                  .Append(" [").Append(relation.Kind).Append("] ")
                  .Append(changedCellCount).AppendLine(" changed cell(s)");
            }

            foreach (ParameterDiffRow row in Rows) {
                bool rowIsChanged = row.Kind != RowChangeKind.Unchanged;
                var changedCellsForRow = row.Cells
                    .Where(kv => kv.Value.Kind != CellChangeKind.Unchanged)
                    .ToList();
                if (!rowIsChanged && changedCellsForRow.Count == 0)
                    continue; // an entirely unchanged row contributes no lines

                sb.Append("- ").Append(row.ParameterName).Append(" [");
                if (row.Kind == RowChangeKind.DefinitionChanged &&
                    row.ReferenceDefinition != null && row.CurrentDefinition != null) {
                    List<DefinitionFieldChange> defChanges =
                        FamilyDiffEngine.GetDefinitionChanges(row.ReferenceDefinition, row.CurrentDefinition);
                    sb.Append(row.Kind).Append(": ");
                    sb.Append(string.Join(", ", defChanges.Select(c =>
                        c.FieldName + " " + Fmt(c.ReferenceValue) + "->" + Fmt(c.CurrentValue))));
                } else {
                    sb.Append(row.Kind);
                }
                sb.Append(']');

                if (changedCellsForRow.Count > 0) {
                    sb.Append(": ");
                    sb.Append(string.Join(", ", changedCellsForRow.Select(kv =>
                        kv.Key + "=" + Fmt(kv.Value.ReferenceValue) + "->" + Fmt(kv.Value.CurrentValue) +
                        " (" + kv.Value.Kind + ")")));
                }
                sb.AppendLine();
            }

            return sb.ToString();
        }

        private static int ChangedCells(ElementDiffEntry element) =>
            element.Report?.Rows.Sum(r => r.Cells.Values.Count(c =>
                c.Kind != CellChangeKind.Unchanged && c.Kind != CellChangeKind.NotCompared)) ?? 0;

        /// <summary>The names of the rows that could not be compared.</summary>
        private static IEnumerable<string?> NotCompared(ElementDiffEntry element) =>
            element.Report?.Rows.Where(r => r.Cells.Values.Any(c => c.Kind == CellChangeKind.NotCompared))
                .Select(r => r.ParameterName) ?? Enumerable.Empty<string?>();

        private static string Fmt(string? value) => value ?? "<none>";
    }

    /// <summary>One parameter's row across all types.</summary>
    public class ParameterDiffRow {
        public string? ParameterName { get; set; }
        public RowChangeKind Kind { get; set; }
        /// <summary>Cells keyed by family type name.</summary>
        public Dictionary<string, CellDiff> Cells { get; set; } = new Dictionary<string, CellDiff>();
        /// <summary>The parameter's definition on the reference side, or null when it only exists on the current side.</summary>
        public ParameterDef? ReferenceDefinition { get; set; }
        /// <summary>The parameter's definition on the current side, or null when it only exists on the reference side.</summary>
        public ParameterDef? CurrentDefinition { get; set; }
    }

    /// <summary>One (parameter × type) cell: the reference value, the current value, and the change kind.</summary>
    public class CellDiff {
        public string? ReferenceValue { get; set; }
        public string? CurrentValue { get; set; }
        public CellChangeKind Kind { get; set; }
    }

    /// <summary>
    /// One changed field within a parameter's definition/identity metadata: the field name plus its
    /// reference and current raw values, as produced by
    /// <see cref="FamilyDiffEngine.GetDefinitionChanges"/>.
    /// </summary>
    public class DefinitionFieldChange {
        public string? FieldName { get; set; }
        public string? ReferenceValue { get; set; }
        public string? CurrentValue { get; set; }
    }

    /// <summary>
    /// Diff of one covered element (material, image, nested family instance, connector) between the
    /// reference and current snapshots. <see cref="Kind"/> is Added/Removed for one-sided elements
    /// and Unchanged for matched ones — a matched element's changes live in <see cref="Report"/>,
    /// whose rows are the element's parameters with cells keyed "Value" (and "Association" where a
    /// parameter association exists on either side). Geometry adds the rows "Geometry Shape" and
    /// "Geometry Placement".
    /// </summary>
    public class ElementDiffEntry {
        public string? Category { get; set; }
        public string? Name { get; set; }
        public string? UniqueId { get; set; }
        /// <summary>Added | Removed | Unchanged (matched — see <see cref="Report"/> for cell changes).</summary>
        public RowChangeKind Kind { get; set; }
        /// <summary>
        /// What happened to the geometry of a matched element, by the rules for a project capture's
        /// nodes (<see cref="GeometryChanges"/>). Null unless both sides have geometry for it: the rows
        /// of <see cref="Report"/> tell gained and lost from not recorded.
        /// </summary>
        public GeometryChange? Geometry { get; set; }
        public FamilyDiffResult Report { get; set; } = new FamilyDiffResult();
        /// <summary>True when this element differs at all: one-sided, or any report cell that changed or could not be compared.</summary>
        public bool HasChanges => Kind != RowChangeKind.Unchanged || (Report != null && Report.HasChanges);
    }

    /// <summary>
    /// Diff of one dimension/alignment relation between the reference and current snapshots.
    /// <see cref="Kind"/> is Added/Removed for one-sided relations and Unchanged for matched ones —
    /// a matched relation's changes live in <see cref="Report"/>, whose rows are the relation's
    /// fields (Label, Locked, Value, Style, Equal Constraint, Endpoint n) with cells keyed by the
    /// "Value" pseudo-column.
    /// </summary>
    public class RelationDiffEntry {
        /// <summary>The snapshot Kind string: "Dimension" | "Alignment".</summary>
        public string? Category { get; set; }
        /// <summary>Display name: Label when non-empty, else endpoint element names joined " &lt;-&gt; ", else UniqueId.</summary>
        public string? Name { get; set; }
        public string? UniqueId { get; set; }
        /// <summary>Added | Removed | Unchanged (matched — see <see cref="Report"/> for cell changes).</summary>
        public RowChangeKind Kind { get; set; }
        public FamilyDiffResult Report { get; set; } = new FamilyDiffResult();
        /// <summary>The reference-side snapshot, or null when this relation only exists on the current side.</summary>
        public DimensionSnapshot? ReferenceSnapshot { get; set; }
        /// <summary>The current-side snapshot, or null when this relation only exists on the reference side.</summary>
        public DimensionSnapshot? CurrentSnapshot { get; set; }
        /// <summary>True when this relation differs at all: one-sided, or any changed report cell.</summary>
        public bool HasChanges => Kind != RowChangeKind.Unchanged || (Report != null && Report.HasChanges);
    }
}
