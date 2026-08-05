// K&R braces are FamilyDiff's original formatting; do not reformat to sRfa's Allman style.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace sRfa.Compare {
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
        Removed
    }

    /// <summary>Result of comparing two <see cref="FamilyReference"/> snapshots: rows keyed by parameter, cells keyed by type name, plus added/removed type lists.</summary>
    public class FamilyDiffResult {
        public bool HasChanges { get; set; }
        public List<ParameterDiffRow> Rows { get; set; } = new List<ParameterDiffRow>();
        public List<string> AddedTypes { get; set; } = new List<string>();
        public List<string> RemovedTypes { get; set; } = new List<string>();
        /// <summary>Per-element diffs (materials, images, nested families, connectors).</summary>
        public List<ElementDiffEntry> ElementDiffs { get; set; } = new List<ElementDiffEntry>();

        /// <summary>Per-relation diffs (dimension/alignment constraints).</summary>
        public List<RelationDiffEntry> RelationDiffs { get; set; } = new List<RelationDiffEntry>();

        /// <summary>Plain-text rendering: a summary line, one line per changed row/cell, plus added/removed types. Returns "No differences." when nothing changed.</summary>
        public string ToDisplayText() {
            if (!HasChanges)
                return "No differences.";

            var sb = new StringBuilder();

            int added = Rows.Count(r => r.Kind == RowChangeKind.Added);
            int removed = Rows.Count(r => r.Kind == RowChangeKind.Removed);
            int defChanged = Rows.Count(r => r.Kind == RowChangeKind.DefinitionChanged);
            // Cells on Added/Removed rows are implied by the row and not counted again.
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
            int changedElements = ElementDiffs.Count(e => e != null && e.HasChanges);
            if (changedElements > 0)
                sb.Append("; ").Append(changedElements).Append(" changed element(s)");
            int changedRelations = RelationDiffs.Count(r => r != null && r.HasChanges);
            if (changedRelations > 0)
                sb.Append("; ").Append(changedRelations).Append(" changed relation(s)");
            sb.AppendLine(".");

            if (AddedTypes.Count > 0)
                sb.Append("Added types: ").AppendLine(string.Join(", ", AddedTypes));
            if (RemovedTypes.Count > 0)
                sb.Append("Removed types: ").AppendLine(string.Join(", ", RemovedTypes));

            foreach (ElementDiffEntry element in ElementDiffs.Where(e => e != null && e.HasChanges)) {
                int changedCellCount = element.Report?.Rows
                    .Sum(r => r.Cells.Values.Count(c => c.Kind != CellChangeKind.Unchanged)) ?? 0;
                sb.Append("~ ").Append(element.Category).Append(": ").Append(element.Name)
                  .Append(" [").Append(element.Kind).Append("] ")
                  .Append(changedCellCount).AppendLine(" changed cell(s)");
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

    /// <summary>One changed field within a parameter's definition/identity metadata, as produced by <see cref="FamilyDiffEngine.GetDefinitionChanges"/>.</summary>
    public class DefinitionFieldChange {
        public string? FieldName { get; set; }
        public string? ReferenceValue { get; set; }
        public string? CurrentValue { get; set; }
    }

    /// <summary>Diff of one covered element (material, image, nested family instance, connector) between the reference and current snapshots.</summary>
    public class ElementDiffEntry {
        public string? Category { get; set; }
        public string? Name { get; set; }
        public string? UniqueId { get; set; }
        /// <summary>Added | Removed | Unchanged (matched — see <see cref="Report"/> for cell changes).</summary>
        public RowChangeKind Kind { get; set; }
        public FamilyDiffResult Report { get; set; } = new FamilyDiffResult();
        /// <summary>True when this element differs at all: one-sided, or any changed report cell.</summary>
        public bool HasChanges => Kind != RowChangeKind.Unchanged || (Report != null && Report.HasChanges);
    }

    /// <summary>Diff of one dimension/alignment relation between the reference and current snapshots.</summary>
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
