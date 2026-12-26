# The project-capture format: versions and compatibility

This is the compatibility policy for a **project capture**: a JSON document whose top-level `kind`
is `"project"`. Family files have no `kind`, carry their own `schemaVersion`, and are not covered here.

- [The JSON Schema](schema/project-capture.v2.schema.json) says what each property is, its unit and what its
  absence means; [version 1's](schema/project-capture.v1.schema.json) is kept for older files. *Tests:*
  `tests/sRvt.Model.Tests/CaptureSchemaTests.cs`.
- [SCHEMA-V2-DESIGN.md](SCHEMA-V2-DESIGN.md) has the rules of version 2's encoding in full, with the reasons.
- [READING.md](READING.md) shows how to read a capture without sRvt.
- This document has the rules, and what the sections mean together.

**The current version is 2** (`SchemaVersions.DocumentCaptureCurrent`).
`DocumentCaptureFile.Write` writes only the current version: it throws `InvalidOperationException`,
naming both versions, for a capture at any other. Write captures through it. `CanonicalJson`
serializes whatever it is given and does not check. *Test:*
`Writing_a_capture_that_is_not_current_is_refused_and_writes_nothing`.

Every test named below is in `tests/sRvt.Model.Tests/DocumentCaptureVersioningTests.cs`.

## Versions

| Version | What changed |
|---|---|
| 1 | Every value is an object with a `kind`, and every parameter an object. |
| 2 | The same content. `declarations` gives the shape of each member of each class and the definition of each parameter once, and a value that fits its declaration is written bare: `"Width": 1.5`, not `{"kind": "double", "asDouble": 1.5}`. A parameter that fits its definition is `[id, value]` or `[id, value, display]`. A JSON `null` is the null value. Nodes are in a table per class (see [Tables](#tables-one-per-class)). |

A version 1 reader would misread a version 2 file, so the number changed. The model in memory is the same for
both: reading version 2 decodes it to version 1's shape first, and the upgrade step from 1 to 2 only stamps the
number. Declarations are derived from the content each time a file is written; nothing configures them. *Tests:*
`A_v1_fixture_and_its_v2_twin_load_to_the_same_model`, `Writing_a_v1_fixture_gives_its_v2_twin_and_a_v2_file_itself`,
`tests/sRvt.Model.Tests/Serialization/DeclaredValuesTests.cs`.

**Everything reads both versions, and writes version 2 only.** `srvt upgrade <capture> -o <out>` rewrites an
older file. It refuses a file that does not validate and never writes over its input. Fields this library does
not know stay. *Tests:* `tests/sRvt.Model.Tests/UpgradeCliTests.cs`.

## Tables, one per class

In version 2 the nodes are in `tables`: `tables[class][key]` is a node without its `class`, which is the name of
its table. A node without a class is in `nodes`, which is there only when such a node is. A row is read as the
node with `class` set to its table's name, so the model is the same as from version 1, where every node is in
`nodes`. Tables, and the rows of each, are in key order. `tables` is always written, also as `{}`.

- **A key is in one place only.** A key in two tables, or in a table and in `nodes`, makes the file invalid, and so
  does a row with a `class` member or a table that is not an object. Every reader refuses such a file, and `srvt
  validate` names the place.
- **A node with a class in `nodes` is the long form.** Readers accept it, as version 1 wrote it, and a writer puts
  it in its table. Text that `CanonicalJson` writes from the model is in this form.
- **A version 1 file with `tables`** is read as version 1 reads it, which ignores a member it does not know; `srvt
  upgrade` refuses it.

*Tests:* `tests/sRvt.Model.Tests/Serialization/NodeTablesTests.cs`.

## Two layouts, one content

A capture is UTF-8 without a byte-order mark, with sorted keys and LF line ends, and ends in one line feed. Writers
never write a byte-order mark. Readers read past one, as they always have, and all of them alike: the whole text,
an entry at a time, `srvt fetch` and `srvt index` take a file with a mark as the same file without it, and give the
same problems for it (*test:* `A_byte_order_mark_is_read_past_by_every_reader_and_never_written`). Keys,
order, numbers and escapes are the same in both layouts:

| Layout | What it is | For |
|---|---|---|
| lines (the default) | the top level and `declarations` and `coverage` one member per line; each row of each table of `tables`, and each entry of `nodes`, `geometry`, `types`, `declarations.parameters`, `declarations.types`, `coverage.classes`, `coverage.notCaptured` and `warnings` one per line; all else compact | everything: `grep`, `diff` and `git diff` work per node, and any JSON parser reads it |
| indented | two spaces for each level | text editors |

The name decides only the container: `<name>.project.json.gz` is gzip around exactly the bytes of
`<name>.project.json`, and `<name>.project.zip` is a [package](#packages) of the same text in the lines layout. Every
reader takes either layout, any container, and a version 1 file, and goes by the first bytes and not the name. Every LF in a file
is structural, because a string cannot hold a raw one, so a line of a table is one node: strip a trailing `,` and
parse `{` + line + `}`. The line before the first row, `"<class>":{`, names the table. "The same bytes" means the same JSON in the same layout, never the bytes of a `.gz` or `.zip`:
.NET versions compress differently.

`DocumentCaptureFile.Save`, `SaveText`, `SaveFile`, `Write` and `SpooledCapture.Save` write the lines layout;
`Save(capture, path, layout)` and `Write(capture, stream, layout)` take either.

`srvt convert <capture> -o <out> [--layout lines|indented]` goes from one to the other, and back gives the same
bytes. Only the white space and the way values are written change: fields this library does not know, the
order, numbers and escapes stay. It refuses a file that does not validate, and every reader refuses text that
is not valid UTF-8. *Tests:* `tests/sRvt.Model.Tests/ConvertCliTests.cs`.

**Memory and time.** A capture is checked and rewritten a part at a time; only `--geometry` loads the whole text.
With a Release build, for a capture of every element that is 299 MB as version 1 indented (6.8 MB zipped), and
57 MB as version 2 lines (4.2 MB zipped):

| | Time | Peak working set |
|---|---|---|
| `srvt upgrade`, version 1 zipped to version 2 lines | 16 s | 111 MB |
| `srvt validate`, version 2 lines | 11 s | 106 MB |
| `srvt validate`, version 1 zipped | 10 s | 109 MB |
| `srvt convert`, lines to indented (115 MB) and back to zipped | 20 s, 21 s | 107 MB, 135 MB |
| `srvt convert --geometry summary`, version 1 zipped | 17 s | 2.2 GB |
| `SpooledCapture.Save`, as Revit writes it, with the nodes spooled to disk | 5 s | 1 to 3 MB more than the capture held before |
| `srvt fetch`, version 2 lines, one element with no depth limit (382 nodes) | 3.5 s | 141 MB |
| `srvt fetch --direction both --depth 1` of a level, without an index, with one, and from version 1 zipped | 4.4 s, 1.4 s, 9.8 s | 84 MB, 80 MB, 104 MB |

Writing version 2 needs a writable temporary folder with room for the capture as version 1 without white space, also
when the destination is a stream. The nodes and shapes are kept there as plain JSON, in files that nobody else can open
and that are deleted when the write ends, or by the system if the process ends first.

## Packages

A package is a ZIP that holds a version 2 capture in parts, so that a reader unpacks only what it needs. It is what
Revit saves by default. The capture is the same: **putting the parts together gives exactly the text of the lines
layout**, and `schemaVersion` does not change. Only version 2 is packaged; writing makes it from any capture.

| Entry | What it holds |
|---|---|
| `manifest.json` | `format` (`srvt-package`), `formatVersion` (1), `parts`, and `partsSha256`, the SHA-256 of the text of `parts` as it stands in the file, brackets included |
| `capture.json` | The capture without its nodes and shapes: `tables`, `geometry` and, if there is one, `nodes` are `{}`. The document, `declarations`, `coverage`, `scope`, `types` and `warnings` are here. It is a valid capture on its own |
| `objects.json` | The index: `tables[class][key]`, and `nodes[key]` for a node without a class, is `[hash, offset, length]` |
| `tables/<class>.json` | The rows of one class, as `tables[class]` has them |
| `nodes.json` | The nodes without a class; only when there are any |
| `geometry/0001.json`, ... | The shapes, in key order. A part is closed after the shape that takes it past 4 MiB |

Every entry is a JSON object, with one row, shape or part on each line.

**`parts`** has every other entry: `path`, `kind` (`capture`, `objects`, `table`, `nodes` or `geometry`), `length` and
`sha256` of its bytes once unpacked, `count` of its rows, `class` of a table, and `first`, the first key of a geometry
part. Go by the manifest and not by names: a class name with characters that a file system may refuse, or that differs
from another only in case, has an entry with another name. A reader passes over a `kind` it does not know; a part that it must not pass over comes with a new
`formatVersion`.

**The index.** `offset` and `length` are the bytes of the node's value in its unpacked part; its key and a colon are
right before. **`hash`** is of what the node says: the first 32 hexadecimal digits of the SHA-256 of `srvt-node-1`, a
line feed, and the node as version 1 writes it, with its `class`, as compact JSON with sorted keys. It does not depend
on `declarations`, so **a node with the same content has the same hash in any two captures**, though its row may be
written differently in each. Comparing two indexes therefore gives the nodes that were added, removed or changed
without opening a table. A hash covers `display` too, and a reference by its key: a node whose type changed inside
has the same hash. A changed shape has another key, so the node that places it has another hash.

**Reading.** `CaptureFileSource` opens the header and the index, and unpacks a part when something in it is first asked
for. `CaptureFileSource.ContentHash` gives the hash without unpacking, and works it out for a file that is not a
package. `CapturePackage` gives the parts themselves. Everything that reads a whole capture gets the text put together.

**Damage.** The hash of `parts` is checked when a package is opened, and the length and SHA-256 of a part when it is unpacked, so a reader that opened some parts has not
checked the others. A part that is missing, damaged or not described right is an `IOException`, as for a broken
`.gz`; so is a ZIP without a manifest. A newer `formatVersion` is a `NotSupportedException`. `srvt validate` checks every
part, and that the index has the place and the hash of every node.

**Writing.** Any of the writers makes a package for a path ending in `.zip`. `DocumentCaptureFile.CopyFile` changes the
container only, without writing each value again. The same capture gives the same bytes with the same .NET version:
entries carry no time. *Tests:* `tests/sRvt.Model.Tests/Serialization/CapturePackageTests.cs`.

## Limits

Captures can come from anyone, so every reader stops at a piece of text larger than any capture holds, before it
holds that piece, and refuses the file with a `JsonException` that names the limit and the byte where it was passed
(`srvt` exits 3). The checks run on the bytes as they arrive, in `CanonicalJson.ReadText`, in the entry-at-a-time
readers of validation, upgrade and convert, in `srvt fetch` and in `srvt index`, so a file one of them refuses,
all of them refuse, in the same words. The constants are in `CaptureLimits` (sRvt.Model):

| Limit | Value | Largest in a real capture of every element (299 MB as version 1 indented) |
|---|---|---|
| a JSON string, in bytes of its UTF-8 text once its escapes are read (as written, at most six times that) | 16 MiB (`MaxStringBytes`) | 5.3 KB |
| a number, in bytes as written | 64 (`MaxNumberBytes`) | 24, the longest double this library writes (`-2.2250738585072014E-308`) |
| a run of white space between two tokens | 4,096 bytes (`MaxWhitespaceBytes`) | 129 in the indented layout at the deepest nesting |
| the value of an entry of `nodes` or `geometry`, of a row of a table, of any other top-level member, and a map of entries that is not an object; in the lines layout the line is the key and this value | 128 MiB (`MaxEntryBytes`); exactly that is read | 6.2 MB indented, 1.9 MB compact |
| `declarations` | 16 MiB (`MaxDeclarationsBytes`) | 384 KB indented, 279 KB in lines |
| one shape in `declarations`, in characters | 4,096 (`MaxShapeLength`) | 85 |
| shapes in `declarations`, member shapes and parameters together | 262,144 (`MaxDeclaredShapes`) | 4,660 |
| nesting of objects and arrays | 64 (`MaxDepth`, the default of System.Text.Json); 63 in an entry of `nodes`, in both versions, because version 2 writes such a node one level deeper, in a table, and an upgrade must not make a file that no reader takes | under 20 |
| members of the top-level object | 4,096 (`MaxTopLevelMembers`) | about a dozen |

Each is 20 or more times the largest seen. So every byte of a file belongs to a piece with a limit: a string, a
number, a literal (`true`, `false`, `null`) or a run of white space, inside a unit with a limit. Beside the limits,
every reader refuses, in the same words and at the byte where it is:

- text that is not valid UTF-8, and a file in UTF-16 or UTF-32, with a mark or without one (a zero byte in the first
  four), as text that is not a capture: a capture is UTF-8;
- half of a surrogate pair written as an escape (`"\ud800"`), which is valid JSON and not valid Unicode. Writers never
  write one: they write U+FFFD in its place;
- `NaN`, `Infinity` and `-Infinity` as bare words, which are not JSON (see "Numbers that are not finite");
- a name given twice in one object, at any level, and a key given in two places of the maps of entries (`nodes` and
  every table of `tables` are one set of keys, `geometry` another), so that no reader takes one of the two and
  another the other. To see a name twice, a reader keeps a 128-bit fingerprint of each name of each open object and of
  each key of the maps: 20 bytes for each key, in arrays that grow by doubling, and a table of 4 to 16 bytes for each.
  Measured on a million keys held, 29 to 39 bytes for each, and for a moment up to about 80 as the arrays double:
  memory in proportion to the number of keys, which every reader of the whole capture holds anyway, in more memory
  than that. The fingerprints start from a random value for each process, so a file cannot be made to collide them
  on purpose; a collision would refuse a valid file, never take a bad one;
- a top-level name that is a known one in another case (`Tables`, `NODES`). Names are read as they are written, but
  a reader that matches names without regard to case would take it for the known member; the validators report it
  as a problem, and every other reader refuses the file;
- text that ends before its value does, or goes on after it.

Writers check their own output with the same checks as they write it, so this library never writes a text that it
would refuse to read: a string over the limit, an entry over the limit, a value nested too deep, a model that holds
itself or a double that is not finite stops the write with a `JsonException` that says why, at the byte where it is
when there is one, and the file is not replaced.

**Which fault is reported.** A file can have more than one fault; the reader reports one, exits 3, and writes
nothing. A fault of the text, any of those above, wins over a fault in what the text says, such as a number where an
object belongs, even when the second comes first in the file, as far as the reader has checked: the text is checked
before it is parsed, so that no parser sees a byte the checks have not taken. A reader that holds the whole text checks
all of it first; the readers that go an entry at a time check up to 4 MiB ahead of the parser, so a fault of what the
text says that is further ahead of a fault of the text than that is reported in its place. Between two faults of the
text the first in the file wins, since the checks go through it in order. Reporting the first fault of any kind
would mean parsing text that is not checked, or holding the refusal back until each reader's parser comes to it, which
differs from reader to reader. *Test:* `A_fault_of_the_text_wins_over_an_earlier_fault_of_what_it_says_in_every_reader`.

What the limits do not bound is the whole file. A reader that holds the whole text (`DocumentCaptureFile.Read` and
`Parse`, `srvt show` and `coverage`, `convert --geometry`) needs memory in proportion to the file; the readers that
go an entry at a time hold one entry, at most `MaxEntryBytes` of text, and a line reader's buffer grows by doubling
to at most that. The parser itself (System.Text.Json) cannot bound one token before it buffers it, which is why the
bytes are counted before they reach it. The checks run on another thread up to 4 MiB ahead of the parser, which
never sees a byte they have not taken; that is the memory they add. A gzip file is checked as it is decompressed, so a small file that
decompresses to a huge one costs time, not memory, and one of several gzip members joined together is refused.
*Tests:* `tests/sRvt.Model.Tests/Serialization/HostileCaptureTests.cs`, `CaptureBoundsTests.cs` (each limit and
rule, at every place, by every reader), `CaptureFuzzTests.cs` (the fixtures cut at every byte and edited by a fixed
sequence: every reader reads the file or refuses it with an exception it documents), and in sRvt.Index.Tests
`An_entry_too_large_for_memory_is_refused_before_it_is_held`, `Every_command_refuses_a_hostile_capture_cleanly_and_writes_nothing`
and `Damaged_captures_are_indexed_or_refused_as_documented`.

## Numbers that are not finite

JSON has no number for NaN or an infinity. A capture writes one as a string: `"NaN"`, `"Infinity"` or `"-Infinity"`.
In geometry (points, transforms, summaries) the string stands where the number would. In a value of `members` or a
parameter, it is a value of kind `double` whose `asString` is that string and which has no `asDouble`, as
`ValueNode.FromDouble` makes it. A `ValueNode` whose `AsDouble` was set to NaN or an infinity by hand is not written:
the writer stops with a `JsonException` that names this section, since no number can stand for it. A bare `NaN` in a
file is refused by every reader at its place. *Tests:* `A_number_that_is_not_finite_is_written_in_its_documented_form_or_not_at_all`,
`Every_double_of_the_model_has_a_place_in_the_test_of_numbers_that_are_not_finite`.

## A number too small to be one

A capture records a double that is not 0 and smaller in magnitude than `2.2250738585072014E-308` (a subnormal) as `0`,
and says nothing about it in the file. Revit returns such numbers for some values it never set, another one at each
read, so a `0` can also mean "not set". This applies where a value is read from Revit. A file that holds a subnormal is
read, written and compared as it is. *Tests:* `UnsetDoubleTests.cs`,
`A_subnormal_number_in_a_file_keeps_its_bits_when_read_and_written`.

## What validate checks

`srvt validate` and `DocumentCaptureValidator` check what can be checked from the file alone: the envelope, that
every ref and shape hash resolves, that each shape hashes to its key, that a value fits its declared shape (a bare
`2.5` or `2.0` where `int` is declared, `1e400` where `double` is, a fraction for an enum, an array for an object, are
problems at their place), duplicate keys, and of a shape's `summary` what its B-rep decides: `solidCount` is the
number of solids, `faceCount` the number of their faces, and `faceSurfaceTypes` adds up to `faceCount` and gives, for
each type of surface, no more faces than the solids have of that type (a summary that swaps two types with the same
total is a problem). The rest of a
summary is Revit's: `edgeCount` counts edges otherwise than a solid's edge list does, and `volume`, `surfaceArea`,
the box and the centroid are Revit's measures, so none of them is checked. Nor are the counts of a shape that holds
SAT, whose solids may be in it. The validator that goes an entry at a time and the one that reads the whole text give
the same problems for every file, or refuse it in the same words. *Tests:* `Both_validators_and_the_readers_agree_on_a_structural_fault`,
`A_summary_count_that_does_not_fit_the_recorded_solids_is_a_problem`, `What_only_Revit_can_measure_is_not_checked`,
`A_bare_value_that_does_not_fit_is_a_problem_at_its_place`, `Faces_counted_under_the_wrong_surface_type_are_a_problem`.

Beside problems, `validate` gives warnings, which do not fail it (`srvt validate` prints them to stderr as
`warning: ...` and still exits 0): today one, for a file of which more than half the nodes are stubs outside
`scope.selection` and that has no `scope.fetched`, as a slice whose record was deleted would be.

## When the number changes

It goes up by one when a file written under the new rules could be **misread** under the old ones:

- a field is removed, renamed, moved or given another type;
- a field, or a `kind` string, changes meaning;
- **absence** changes meaning, for example from "not recorded" to "none", even if no field changes.

It does not change when a capture simply contains more: a new element class, member, parameter or
warning is data. A new optional field does not need a new number either, as long as ignoring it is
safe and its absence means "not recorded". Geometry came into version 1 this way, and after it the
type name of an enum value, `types`, `coverage`, `scope`, shapes that are only a summary and the `spec`
of a parameter. *Tests:*
`The_frozen_v1_geometry_fixture_reads_validates_and_is_written_back_as_v2`,
`The_frozen_v1_types_and_coverage_fixture_reads_validates_and_is_written_back_as_v2`,
`A_file_without_types_and_coverage_has_null_for_both_and_does_not_gain_them`,
`The_frozen_v1_scope_fixture_reads_validates_and_is_written_back_as_v2`,
`A_file_without_a_scope_has_null_for_it_and_does_not_gain_one`,
`The_frozen_v1_spec_fixture_reads_validates_and_is_written_back_as_v2`,
`A_file_without_specs_has_null_for_them_and_is_the_same_content_as_one_with_them`.

A change to the number comes with an upgrade step in `DocumentCaptureUpgrader.Default` and a frozen
fixture, `TestData/ProjectCapture/Versions/v<N>.capture.json`, that is never edited afterwards.
*Test:* `Every_version_up_to_current_has_a_frozen_fixture_that_reads_and_validates`.

## What each version of file does when read

| The file's `schemaVersion` | `DocumentCaptureFile.Read` | `DocumentCaptureFile.Parse` |
|---|---|---|
| current (2) | decodes it, then reads it | the same |
| older (1) | upgrades it, then reads it | the same |
| newer | `NotSupportedException` naming both versions | reads what it can and leaves the version for the validator; the same exception if the shape does not fit |
| missing, repeated, `null`, not an integer, or below 1 | `JsonException` | the same |

**Every earlier version stays readable.** There is no end date. Upgrading happens in memory, one
version at a time; the file on disk is not changed. *Tests:*
`Every_version_up_to_current_has_a_frozen_fixture_that_reads_and_validates`,
`The_small_fixture_reads`, `The_frozen_v1_fixture_keeps_its_data`,
`An_older_capture_is_upgraded_on_read`,
`Steps_run_in_order_from_the_declared_version_and_stop_at_the_target`,
`A_missing_step_is_an_error_and_no_step_runs`, `A_current_capture_is_not_touched`,
`An_upgrade_leaves_one_version_however_the_file_spelled_it`.

A step that fails is reported as a `JsonException` naming its versions, with the cause inside.
*Tests:* `A_failing_step_is_reported_with_its_versions_and_cause`,
`Running_out_of_memory_in_a_step_is_not_blamed_on_the_file`,
`A_repeated_key_met_during_an_upgrade_is_a_bad_file`.

**A newer version is refused.** The library cannot know what it would be leaving out. `Parse` is the
exception because `srvt validate` reports the version as one problem among the file's others. Code
that uses a capture should call `Read`, or check `SchemaVersion` after `Parse`. *Tests:*
`Reading_a_newer_capture_fails_naming_both_versions`,
`Parsing_a_newer_capture_leaves_the_version_for_the_validator`,
`A_newer_capture_the_model_cannot_hold_fails_naming_both_versions`,
`A_version_too_large_for_an_int_is_newer`.

**A missing version is never assumed.** Every writer has stamped one, so a file without it is
damaged or is something else. *Tests:* `A_missing_version_is_rejected_not_assumed`,
`A_version_that_is_not_a_positive_integer_is_rejected`.

**A repeated version is refused**, whether the copies match exactly or differ only by case, because
the file then has no one version. *Test:* `A_repeated_version_is_rejected`.

**These rules are for `kind` `"project"` only.** A document of another kind is not upgraded or
refused for its version, so `srvt validate` can report the kind. *Test:*
`Version_rules_do_not_apply_to_another_kind`.

## What a reader ignores and what it preserves

**Unknown fields are ignored, and they are not preserved.** A field this library does not know, on
the envelope, a node or a value, is skipped without an error or a warning. Reading a capture and
writing it again drops it. `srvt convert` and `srvt upgrade` work on the JSON and keep it. In version 2 such a
field on a value makes the value tagged, so it is kept there too. *Test:* `Unknown_fields_are_ignored_on_read_and_lost_on_write`.

**Unknown data is preserved.** Keys of maps (`tables` and their rows, `nodes`, `members`, `entries`, `geometry`) and the
`kind` string of a value are data. A member or value kind the library has never seen is kept and
written back, and `validate` does not report it. *Test:*
`Unknown_members_and_value_kinds_are_preserved`.

## Unknown is not none

An old file can lack something because the model had none of it, or because the format had nowhere to
put it. An upgrade must not turn the second into the first. A step for a version that adds such a
thing adds an entry to `warnings` that names it as unknown, as the family readers in
`source/sRvt.Model/Legacy` already do. The chain does not enforce this; each step's own test must.
*Test:* `An_upgrade_records_what_the_old_version_could_not_hold_as_unknown`.

## `display` and localized names are informational

A parameter's `display` is the text Revit showed. It depends on the project's units and the UI
language, so it may be absent, and nothing should parse it or treat it as the value; `value` is the
value. `validate` never looks at it. `DocumentCaptureComparer` does compare it, because that checks
that two captures are the same document, not that they mean the same thing. *Test:*
`Display_is_informational_and_never_validated`.

Some names depend on the UI language too: those of built-in categories, of the solid line and fill
patterns, and of other content that Revit makes itself.

**Nothing may use `display` or a localized name to match objects or to decide whether they are equal.**
Identify built-in things by their built-in id. `DocumentCaptureComparer.Content` compares what two
captures say, without `display`. *Test:*
`Changing_every_display_changes_neither_the_content_nor_any_key` in `ContentComparisonTests.cs`.

A node's `name` does not say whether it is localized. Logical keys leave the name out where a recorded
value shows that the thing is built in:

| Built-in content | Identified by |
|---|---|
| Category or subcategory | its `BuiltInCategory` name, which is the node key |
| Graphics style of a built-in category | that category and the style type |
| Parameter | its `BuiltInParameter` name, in the `ref` |
| Line pattern, solid included | `BuiltInLinePattern.Solid` or `BuiltInLinePattern.Id<number>`, in the `ref` |
| Solid fill pattern | `FillPattern.IsSolidFill`, with the pattern's `Target`; without either value it is not identified |
| Project information, base points, units | the class, and the category where there is one |
| Text and level types | the class and the type's own name, without the translated family name |

*Tests:* `LocalizedNameTests.cs`. They translate a fixture; nobody has yet captured one model in two languages.

**These still depend on a name**, and do not match between two languages if Revit or a template named them:

- What a template or library brought along: materials and their assets, line and fill patterns, phases, project
  locations, filters, levels, view templates, types, and subcategories with no `BuiltInCategory`, with
  their graphics styles. Nothing recorded tells them from a user's own.
- Loadable families and their types. A template or library names them in its own language.
- Types of other system families, such as walls. `ElementType.FamilyName` is translated, and one class can
  have several families.
- A category whose negative id has no `BuiltInCategory` name in that Revit release. None has been seen.

Two patterns with `IsSolidFill` and the same `Target` share a key. If either document has two, matching
asks the caller to choose. If each has one, they match whatever they are called.

`FamilyDiffEngine` is an exception in its structure mode. Unless both ids can be resolved, each in its own
capture, it compares their `display`, because that is the only evidence left. It can then report a change
between two languages.

## Unit and spec ids have a version

An id is stored as Revit gives it, with its version: `autodesk.unit.unit:feet-1.0.1`. The version can
differ between releases and is not part of which unit or spec it is, so compare ids with `TypeIds.Same`,
and keys of a map with `TypeIds.Pair`. Two ids in one document that differ only in version stay two
entries. In a collection without an order, `DocumentCaptureComparer.Content` and the read-back in
Compose ignore the versions, so they do not notice when one version of an id is replaced by another. *Tests:* `TypeIdsTests.cs`.

## `spec`: which quantity a parameter's number is

Optional, on a parameter whose `storageType` is `Double`. It is the id of the spec that Revit gives as the data type of
the definition, if that spec has units: `autodesk.spec.aec:length-2.0.0`. The number stays in internal units; `spec` says
for which quantity.

- **Absent means "not recorded",** never "no unit". Captures made before it was added lack it, and for some
  parameters Revit names no spec.
- **Comparing:** `DocumentCaptureComparer.Content` ignores a `spec` that only one side has, so an older and a newer
  capture of one model have the same content. Two specs that differ in more than the version are a difference, with
  equal numbers too. `Instance` compares bytes and so does differ. Compose and its read-back ignore `spec`.
- **Form:** a namespace with a dot in it, a colon, a name, and perhaps a hyphen and a version that starts with a digit.
  Any namespace and version will do, so that ids of later releases pass. `TypeIds.IsWellFormed` has the rule.
- **`validate`** and the schema reject another form; `validate` also reports one that is not on a `Double`.
- **Redaction** keeps a well-formed one, which names the quantity and not the value, and removes any other text.

A double in `members` has none, because the API does not tell its unit, and some are not in internal units
(`VoltageType.ActualValue` is in volts). Nothing in the file is a guess at it. *Tests:* `ParameterSpecTests.cs`,
`A_spec_counts_when_both_captures_recorded_it_without_its_version`,
`A_spec_that_is_no_id_or_not_of_a_double_fails`, `A_redacted_number_keeps_its_spec_and_the_capture_validates`,
`A_spec_that_is_no_id_is_removed`, `The_schema_and_the_validator_accept_the_same_specs`,
`A_spec_is_carried_and_does_not_count_when_an_object_is_read_back`.

## `BoundingBox`: the box of an element

The member `BoundingBox` of an element is `Element.BoundingBox[View]`, an object of class `BoundingBoxXYZ` with `Min`,
`Max`, `Transform` and `Enabled`.

- **Unit and axes:** feet, along the axes of the model's own coordinates. The Revit documentation says that it is always
  aligned to them and needs no rotation; what `Transform` holds has not been checked in Revit.
- **Which view:** for an element that a view owns (`ViewSpecific` is true), the view in `OwnerViewId`, or the box in
  the model if Revit has none for that view. For any other, no view: it is the box in the model, not cut by a view.
- **`null` means that Revit has no box** for the element.
- **Absent means "not recorded".** Captures made before December 2026 do not have it. Neither does a node
  without members of its own: a stub, or an element that is there only for its geometry.
- **It is not `geometry.box`.** That one is around the geometry the capture read, is rounded, and is there only if the
  capture reads geometry. `BoundingBox` is what Revit answers for the element, not rounded, whatever `scope.geometry`
  says. It can be larger, because Revit counts things that are not drawn, such as flip controls.
- **Redaction** replaces that of a base point and of the internal origin under `location`, because it repeats their position.

## `#items`: what an object lists beside its members

A few objects of Revit are an element or a table and a collection at the same time, such as a `FluidType` with its
temperatures or a `RebarContainer` with its bars. The node of one has its members, like any other node, and one more
called `#items` with what it lists. No member of the API can have that name.

- A `list` for most. It is unordered (`ordered` is false) if Revit gives the items in no fixed order.
- A `map` if the items are pairs of a key and a value and each key has a text, as in `DuctSizeSettings` (by the name of
  the `DuctShape`) and `ConduitSizeSettings` (by the name of the standard).
- **Only a node has it.** A collection inside a node is a `list` or a `map` itself, as before.
- **Absent means "not recorded".** Captures made before December 2026 have neither the members nor the items of such an
  object: its node is empty, and a warning names it.

*Tests:* `A_node_that_enumerates_keeps_its_members_and_has_its_items_beside_them` and the tests beside it.

## The document and its worksets

Three kinds of node are not elements. They have no `category` and no parameters, and `coverage.classes` does not count
them. `Document:Units` has the units. The other two were added in December 2026, and older captures do not have them.

**`Document`** is the document itself, class `Autodesk.Revit.DB.Document`. Its name and its `Title` are the same as
`source`. It has what no element says: `ActiveProjectLocation`, `DisplayUnitSystem`, `IsWorkshared`, `IsFamilyDocument`,
`Phases` in their order, `CreationGUID` (Revit 2024 and later) and these two:

- **`ParameterBindings`**: a map of the project and shared parameters that are bound to categories. The key is the
  UniqueId of the `ParameterElement`, which is a node too. If Revit gives none, it is `Definition:` and the name, and a
  repeated key gets `#2` as in any map. The value is an object of class `InstanceBinding` or `TypeBinding`, with
  `Categories` (references, unordered) and `Definition`: its `Id` (a reference to the parameter), `Name` and
  `VariesAcrossGroups`, which says whether the value may differ between the instances of a group. The map is always
  complete: the limit for collections does not apply.
- **`GetWarnings`**: the warnings that Revit shows under Review Warnings. It is there only if `scope.revitWarnings` is
  true. An unordered list, always complete, of `FailureMessage` objects: `GetDescriptionText`, `GetSeverity`,
  `GetFailureDefinitionId` (a GUID, the same in every language), `GetFailingElements` and `GetAdditionalElements`
  (references, unordered). The text is in the language of Revit. An empty list means that there are none.

What is left out of the node, such as where the file is, is in `coverage.notCaptured` with a reason.

**`Workset:<UniqueId>`** is one workset that users made, class `Autodesk.Revit.DB.Workset`, with `Id`, `Name`, `Kind`,
`UniqueId`, `IsDefaultWorkset` and `IsVisibleByDefault`. A document that is not workshared has none.

- **To find the workset of an element,** compare the element's member `WorksetId` with the member `Id` of these nodes. Both
  are objects with an `IntegerValue`. An id that no node has is a workset that Revit made, for a view, a family or a
  project standard.
- **`Id` can change** when a user synchronizes, and `UniqueId` does not. To compare two captures, use the key.
- Who owns a workset, and whether it is open or editable, is not recorded: it changes without the design changing.

*Tests:* `What_belongs_to_the_document_is_not_an_element`, `The_warnings_of_Revit_are_read_only_when_asked_for`,
`Ready_made_maps_and_lists_have_an_order_of_their_own_and_every_repeat`. What Revit itself returns has no headless test.

## `types`: what the names in the file are

Optional. It lets a reader use class and enum names without Revit. One entry for each type, by full name:

```json
"types": {
  "Autodesk.Revit.DB.Element": {},
  "Autodesk.Revit.DB.ElementType": { "base": "Autodesk.Revit.DB.Element" },
  "Autodesk.Revit.DB.WallType": { "base": "Autodesk.Revit.DB.ElementType" },
  "Autodesk.Revit.DB.WallKind": { "values": { "Basic": 0 } }
}
```

- **Classes:** the class of every node, the `typeName` of every object, the type of every curve and
  surface, and all their base types. `System.Object` is never written: a type without a `base` is a root
  or an enum.
- **Enums:** the `typeName` of every enum value, with a number for each name **that this file uses**. It
  is not the whole enum. Combined flags have their number under the same text as the value: `"A, B": 3`.
- **`BuiltInCategory` and `BuiltInParameter`:** the names used as a node's category, in a reference or as
  a parameter key. The key of a repeated parameter, `KEY#2`, is here as `KEY`.

The numbers are those of the Revit version that made the capture. Compare categories and parameters of two versions by number: Revit
renames some ([REVIT-VERSIONS.md](REVIT-VERSIONS.md#captures-of-another-release)). A number is stored here once, not on
each value, and so the categories and parameter keys, which are plain text, have one too.

**A name that is missing was not recorded.** The capture leaves out a name that it cannot look up and adds
one warning with the number of those. What is there must be complete, and `validate` checks it: a `base`
must be in the table, and if the type of an enum value is in the table, so must be the name of that value.

An enum value written before `types` was added has no `typeName`. That is valid. The name is not part of a
geometry hash, so shapes keep their keys.

## `coverage`: how much of the document the file holds

Optional. `classes` has the numbers for each class of element, types included:

| Field | Counts |
|---|---|
| `present` | elements in the document |
| `captured` | elements read in full |
| `geometryOnly` | elements that are there only for their geometry |
| `stub` | elements that are there only because something refers to them |

The rest of `present` is outside the scope of the capture. That number is not stored
(`ClassCoverage.OutOfScope()` gives it), and the other three together are never more than `present`.
Categories, units, the document and its worksets are nodes but not elements, so they are not counted.

`notCaptured` lists what the capture does not hold, each with an `area` and a `reason`. It is not complete (see
"Known losses" below). Some entries are copied from the scope manifest, and others name what this capture met. Elements that the manifest excludes have an entry. So have members
that it denies, because reading them is unsafe or does not repeat, or because they tell about the API object and
not the model (`IsReadOnly`, `IsModifiable`); that entry's `members` names those the
capture met, and no object in the file has them.

A capture of every element excludes print settings (`PrintSetting`, the area "print settings"): reading one asks
the printer and takes seconds, and it is how one office prints, not design data. They have no node, and are
counted in `present` and not in `captured`. An element that refers to one gets a `stub` node for it, as for any
element outside the scope, and its `ref` resolves.

The entry "objects that are not of the model" names the members that gave an object whose type is not in the
`Autodesk` namespace, itself or in a collection. Such an object is `denied` with the reason `unsupported`, and the
rest of the collection is recorded. It can be an object that describes code, a bitmap or a stream, but also a
`Uri`, a `Tuple`, a `ValueTuple`, a `DictionaryEntry`, or an object of an add-in's class that derives from a Revit
one. Not denied are what has a kind of its own (`bool`, text, numbers, enums, `Guid`, dates, `TimeSpan`, and
`Type` as its name), lists and dictionaries, and `KeyValuePair`. What is in those follows the same rule.

The entry "members that need an argument" names in `members` what the capture met and did not read because the API
gives it only for an argument, such as `Autodesk.Revit.DB.Element.GetMaterialArea`: indexed properties, and methods
whose name says that they read (`Get`, `Is`, `Has`, `Can`, `As`, `Count`, `Lookup`, `Find`). Each has the name of the
class that declares it, and was not recorded on at least one object. Not in the list are a member that another entry
names, and one whose data is in the file in another form, such as `Element.GetParameters`: `capturedElsewhere` in the
scope manifest has those. A capture without this entry was made before December 2026, or met no such member.

One more entry lists in `members` the API methods that were left out because they are not stored state, such
as `Autodesk.Revit.DB.Element.CanBeLocked`. A method is recorded only if its class has a setter for it
(`GetX` and `SetX`), if the capture has its own way to read it, or if `keptMethods` in the scope manifest
lists it. A method in `members` was left out of at least one object. `members` is optional.

**Members that do not apply.** Revit throws for some members of some objects, such as `Curve.Period` of a line. Where
the API has a check for that, the scope manifest names it: `when` of an entry of `keptMethods`, or an entry of
`appliesWhen`, which can be about any member. `IsCyclic` is one, for `Curve.Period`. `!` turns a check around (`!UseDefault` for
the settings of `FormatOptions`), and `|` means that one of several is enough. If the check says no, the object does not have
the member, and `notCaptured` does not name it. So its absence means "does not apply" if the check, or the member itself on
another object of the class, is in the file, and "not recorded" in a capture made before December 2026. If the check itself
throws, the member is an `error` in its place. A member without such a check in the API is an `error` where it does not apply,
as before. *Test:* `A_property_or_a_stored_method_is_absent_where_its_check_says_that_it_does_not_apply`.

Four members that no element records, `Document`, `Parameters`, `ParametersMap` and `VersionGuid`, were a `denied`
value on each element until December 2026. They are now in `notCaptured`, once.

This did not need a new version: a member that is absent has always meant "not recorded". Captures made
before the rule have more members and stay valid.

**Known losses.** A capture of every element (`scope.allElements`) is still not the complete state of the model. The
losses that also apply to the default scope are in its `notCaptured` too:

- **Getters with parameters.** The walker cannot choose an argument, so such a method is read only where the
  capture has its own way to. The others are in `notCaptured`, by name, if an object in the file has them. Not there are
  methods whose name does not say that they read, and those of objects that were read only as part of a shape. The ones
  known to hold design data:
  - which elements of the model are hidden in a view one by one (`Element.IsHidden`). No list of a view has them;
  - the elements that a view shows, the overrides of single elements and the texts of table cells, unless the scope
    asks for them (`scope`, below).
  What is read since December 2026 is under "Settings that Revit gives for one thing at a time".
- **The entries of a color fill scheme,** with their colors. `ColorFillScheme.GetEntries` recalculates them when
  it is called, so it is denied.
- **What Revit calculates for a system,** such as flow, flow direction and the system type of a connector, is
  denied too. Parameters with such values are still read.

A file without `coverage` does not say that it holds everything. `srvt coverage <file>` prints the section,
or says that it is not recorded.

## Settings that Revit gives for one thing at a time

Some getters take an argument: a category, a view, a plane. The capture asks for each and records a `map` under the name of the
getter (since December 2026). A key is what a reference to the argument is written as: a UniqueId, `BuiltInCategory.OST_Walls`,
`Workset:<UniqueId>`, or `Id:<number>` for an id that names nothing. For a link it is the UniqueId of the link, although a
reference to one is a text. A key that is an enum has its name.

- **A key that is not in the map has the default.** The default is in the table.
- **A member that is absent was not recorded,** or does not apply to the object, such as overrides in a schedule.
- **Settings have only what differs.** An `OverrideGraphicSettings` in a map has the members that differ from a new
  one of the API, and so has a `RevitLinkGraphicsSettings`. A member that is not there has the value of a new one.
- **An exception is an `error` in its entry.** The rest of the map is recorded.
- **The map is always complete:** the limit for collections does not apply.

| On | Member | Key | Value | Not in the map |
|---|---|---|---|---|
| a view | `GetCategoryHidden` | category | `true` | shown, or this type of view cannot hide it |
| | `GetCategoryOverrides` | category | the settings that differ | no overrides, or not possible in this type of view |
| | `GetFilterOverrides` | filter | the settings that differ | no overrides |
| | `GetFilterVisibility` | filter | `false` | visible |
| | `GetIsFilterEnabled` | filter | `false` | enabled |
| | `GetLinkOverrides` (2024 and later) | type or instance of a link | the settings that differ | no overrides |
| | `GetWorksetVisibility` | workset | `Visible` or `Hidden` | `UseGlobalSetting` |
| | `GetColorFillSchemeId` | category | the scheme | no scheme |
| | `GetElementOverrides` (only with `scope.elementOverrides`) | element | the settings that differ | no overrides, or the element is not in the view |
| a level, a grid or a reference plane | `GetDatumExtentTypeInView` | view, then `End0` or `End1` | `ViewSpecific` | the end follows the extents in the model, or the datum cannot be seen in the view |
| | `GetCurvesInView` | view | the curves in the view | both ends follow the model |
| | `IsBubbleVisibleInView` | view, then end | `true` | no bubble |
| | `GetLeader` | view, then end | the leader | no leader |
| the view range of a plan | `GetLevelId` | plane | the level, or the text `Current`, `LevelAbove`, `LevelBelow` or `Unlimited` | |
| | `GetOffset` | plane | feet | |
| a phase filter | `GetPhaseStatusPresentation` | status | the presentation | Revit takes no such status |
| a routing preference manager | `GetRule` | group | the rules, in the order in which Revit tries them, each with its criteria (`GetCriterion`) | no rules |
| a split crop | `GetSplitRegionMinimum`, `GetSplitRegionMaximum`, `GetSplitRegionOffset` | index of the part | as in the API | |

- **The order of the filters** is `GetOrderedFilters`. A map has no order.
- **Levels and grids have their views, not the other way round.** Only views that show elements are asked, without
  templates, and only those for which `CanBeVisibleInView` says yes. That is about direction: the datum can still be outside the crop.
- **`GetCropRegionShapeManager`** of a view has the four offsets of the annotation crop, in feet on paper (times `Scale` of the view for
  feet in the model), and `GetCropShape` when the crop is split or not a rectangle. Any other crop is `CropBox`.

**`GetBoundarySegments`** of a room, a space or an area is a list of loops, each a list of segments in order. A segment has
`ElementId` (what bounds it, a reference; for a linked element, the text for the instance of the link), `LinkElementId` (the
element in the linked model as a text, or null; see "Links" below) and `GetCurve`. The boundary is always at the finish of the walls
(`SpatialElementBoundaryLocation.Finish`), whatever the document computes areas by. One that is not placed or not enclosed has no loops.

**`GetEntity`** of an element is what add-ins stored on it (extensible storage): a map from the GUID of a schema to an
`Entity`. Only an element with stored data has the member; `GetEntitySchemaGuids` lists the schemas. An entity has:

- `Schema` with `GUID`, `SchemaName`, `VendorId` and `ReadAccessGranted`. It is null if Revit does not know the schema.
- `Get`, a map from the name of a field to its value. A list is a `list`, a map a `map`, and an entity inside is an `Entity`.
  Numbers with a unit are in the units of the API, like all others here. **It is absent if the schema does not let sRvt read it.**

**Only when asked for** (`scope`):

- **`#elementsInView`** of a view: references, unordered, to the elements it shows. An element outside the crop can be among them. A
  view that cannot show elements, such as a schedule or a template, does not have the member. An element that no root of the scope read is
  a stub.
- **`#hiddenElements`** of a view: the elements that belong to the view, such as its notes, and are hidden in it. **An element of the
  model that is hidden is not there**, because no list of Revit has it.
- **`GetCellText`** of a schedule or a panel schedule: a map from the section (`Header`, `Body` and so on) to its rows, each a list of texts. Merged
  cells have their text in the first cell, and the others that they cover are null. A section without cells is not in the map. Revit fills some
  sections only while the schedule is open. Such a section is `denied` with the reason `out-of-date`, because the capture does not refresh it.

Example: a view that hides one category, and a grid with its own end in one view.

```json
"GetCategoryHidden": { "BuiltInCategory.OST_Furniture": true }
"GetDatumExtentTypeInView": { "<UniqueId of the view>": { "End0": "ViewSpecific" } }
```

*Tests:* `tests/sRvt.Reflection.Tests/ReadyMadeTests.cs`, and `What_a_switch_asks_for_is_read_only_then`. They need no Revit. No
test covers the calls to the API themselves.

## `scope`: what the capture was asked to read

Optional. `scopeManifestHash` identifies the scope, and this section says what it was:

| Field | Meaning |
|---|---|
| `allElements` | whether every element was to be read in full, or only the areas of the manifest |
| `geometry` | `none`, `summary` or `full` |
| `rebuildTested` | `false`: no shape was rebuilt to test it. Absent: every shape was tested. Never `true`; only with geometry `full` |
| `revitWarnings` | `true`: the warnings of Revit were asked for, and are the member `GetWarnings` of the node `Document`. Absent: they were not, which does not say that there are none |
| `viewElements` | `true`: the elements each view shows were asked for: `#elementsInView` of a view. Absent: they were not |
| `elementOverrides` | `true`: the overrides of single elements were asked for: `GetElementOverrides` and `#hiddenElements` of a view. Absent: they were not, which does not say that there are none |
| `scheduleCells` | `true`: the texts of cells were asked for: `GetCellText` of a schedule. Absent: they were not |
| `selection` | which elements were read. Absent: the capture was not narrowed |
| `drillDepth` | how many levels of elements were added because they define those that were read. Absent: none |
| `members` | `false`: the members of elements were not read, except `GetTypeId`. Absent: they were. Never `true` |
| `parameters` | `false`: the parameters of elements were not read. Absent: they were. Never `true` |

`selection` has up to four lists: `classes` (derived classes included), `categories`, `views` (what each
view shows, and the view itself) and `uniqueIds`. An element is selected if it matches one entry of **every** list
that is there. Categories, units, the document, its worksets and whatever a selected element refers to are in the file as before, the
last as stubs. So a missing element may only mean that it was not selected, and two captures of one model
with different selections differ without a change to the model. The numbers in `coverage` still count the
whole document. The dialog of Capture Document reads the categories only when "Object styles" is chosen, so a
capture of chosen classes or of a query has a stub for each category it names.

**Links.** In every capture, a reference from an element to a link is a text and not a `ref`: `(354127)Site.rvt : 2 :
location <Not Shared> <RevitLinkInstance>`, that is the element id, the name and the API class. This is so for linked
Revit models, CAD files, point clouds and topography. The parts of a link still refer to each other. `LinkedElementId`
of a `Reference` or a `LinkElementId`, `LinkElementId` of a boundary segment, and the view, phase and phase filter in the
overrides of a link name an element in the linked model in the same form, or are `(354127) <link not loaded>`. An id that belongs to no link stays an `ElementId` object with its value: an energy analysis surface that comes from no element has 0. Captures made before December 2026 have a `ref` to the link, and looked `LinkedElementId` up in the wrong
document. *Tests:* `tests/sRvt.Reflection.Tests/LinkReferenceTests.cs`.

**`drillDepth`.** With 1, the elements that the selected ones name are read in full too: the type, level, host,
materials and system. With 2, also what those name, and so on. The rule goes upwards only (`ReferenceDrill`):

- A reference that is itself an item of a list is not followed, since it mostly names what belongs to the element,
  such as the ducts of a system. The few lists that say what an element is made from, placed on or shows are.
- Neighbours of a connector, the base equipment of a system, what bounds a room, a space or an area, and the room or space an instance stands in are not followed.
- A link is never followed, also not as the host of an element.

Whatever was not followed is a stub. An added element is in no list of `selection`; it is full, not a stub.
*Tests:* `tests/sRvt.Reflection.Tests/ReferenceDrillTests.cs`.

The four optional reads are never `false`. `scopeManifestHash` changes only for one that is on, so the hash of a scope
without them is what it was. *Test:* `A_switch_counts_in_the_hash_and_the_scope_only_when_it_is_on`.

**`rebuildTested`.** The test of each shape (rebuild every solid from its record in Revit, compare it with the
original, and add triangles where it fails) is a capture option, off by default since December 2026, because
it reads every solid a second time. A brep's `fallback` holds its triangles; there is no other per-shape result.

- **Absent: tested.** Every brep was rebuilt from its record. One without `fallback` rebuilt to the original;
  one with `fallback` did not, so use the triangles. All captures made before the field are like this,
  including those whose `scope` is absent.
- **`false`: not tested.** No brep was rebuilt. **The exact record of a brep without `fallback` is untested and
  may not rebuild.** `fallback` is there only where the read itself showed the exact record incomplete: a face
  with no exact form, an edge whose record does not recreate its curve (it carries its points), or a face whose
  surface is of a type Revit's `BRepBuilder` does not take. A reader that needs a solid must be ready for the
  rebuild of the faces to fail, and has no triangles to fall back on for such a brep.

The field is additive (see the rules above): a reader of version 1 that does not know it reads the file
as before. Version 2 has it in the same place, `scope` being written as in version 1, and the same rules: every
reader reads it, both validators check it, `srvt upgrade` keeps it, `srvt fetch` copies it into the slice, whose
shapes are the source's, and a reduction below `full` drops it (see "Geometry left out after the capture").
*Tests:* `A_capture_whose_shapes_were_not_tested_validates_and_says_so`,
`The_scope_says_the_shapes_were_not_tested_only_when_full_shapes_were_not`, and for version 2
`Version_2_writes_untested_shapes_in_scope_and_every_reader_reads_them` and the tests beside it in
`tests/sRvt.Model.Tests/CaptureScopeTests.cs`.

**A file without `scope` does not record it.** It may have been narrowed or not. All captures made before
the section was added read the areas of their manifest, not narrowed, with geometry `full` or `none`.

With geometry `summary`, an entry of `geometry` has its `summary` and no solids, meshes or primitives. Its key is
the hash of the whole shape, so it equals the key in a full capture, and placements and boxes are
complete. `faceMaterials` is as in a full capture when one entry stands for all faces or no face has a material.
When the faces differ it is an empty list, because the faces it would list are not in the file: the materials
are lost, and the first readers of version 1 accept the file. A comparison cannot say that such materials are the same:
`GeometryChanges.Classify` gives `MaterialsNotCompared` in place of `Unchanged`, and `DocumentCaptureComparer.Content` calls a
full node and its summary different. `Content` calls two summaries equal, because they hold the same. A reader cannot compute the key again or rebuild the shape. Two shapes with different keys count as
different, also where a full capture would show that only the rounding differs. `validate` reports
shapes that do not fit `scope.geometry`. *Tests:* `tests/sRvt.Model.Tests/CaptureScopeTests.cs`.

`DocumentCaptureComparer.Content` ignores `scope` and `scopeManifestHash`: they say what was asked, not what the
document holds. If two scopes gave different nodes, `coverage` or `warnings`, the captures still differ. `Instance` compares
everything. *Test:* `Everything_counts_as_content_but_the_display_and_what_was_asked_for`.

### Geometry left out after the capture

`srvt convert --geometry summary` or `none` (`GeometryReduction.Reduce`) makes a smaller copy. It can only take away.
The copy says so, so that nobody takes "left out" for "none":

- `scope.geometry` has the new level, and the first entry of `warnings` gives the old and the new one.
  `scope.rebuildTested` goes, since it is only with `full`.
- With `summary`, the file holds what is described above for that level, and may have more stubs: a material that only
  the list of a shape's faces named keeps its stub, though nothing refers to it any more. A summary that Revit
  made does not have those.
- With `none`, `geometry` is empty and no node has shapes, a placement or a box. A value of kind `geometry` becomes
  `denied` with the reason `geometry-left-out`.
- Nodes that are there only for their geometry stay, without it, and `coverage` still counts them as `geometryOnly`.
- `types` loses the names that only shapes used.
- `scopeManifestHash` stays. It identifies the capture that was made, not the copy.
- Fields this library does not know stay. Those of an entry of `geometry`, and with `none` those of placements, go with
  what they belong to, and a warning names them. What is nested deeper in a shape goes without being named.
- A file without `scope` gets one, with `allElements` false, and a warning that this is assumed.

*Tests:* `tests/sRvt.Model.Tests/GeometryReductionTests.cs`.

### A fetched slice

`srvt fetch <capture> <key>... -o <out>` (`CaptureFetch.Fetch` in sRvt.Model) writes nodes and what they depend on
as a capture of its own, which validates like any other:

```bash
srvt fetch model.project.json 60f91daf-3dd7-4283-a86d-24137b73f3da-0001fd0b -o wall.project.json --depth 1
srvt fetch model.project.json BuiltInCategory.OST_Walls -o walls.project.json --direction usedby --depth 1
```

It walks breadth first from the starts, to `--depth` steps (default all), following refs in `members`, parameter
values, the shapes' face materials and the refs inside the node's shapes (`uses`, the default), refs to them
(`usedby`, which reads the index beside the capture when that fits it, and the capture otherwise), or both. A
built-in name is followed only where the capture has a node of that key. Within one step nodes are taken in key
order, until `--limit` full nodes (default 1,000 on the command line, none in the library). A class named by
`--stop` is not taken. The result is the same bytes for the same input and options.

**A slice says that it is one.** In the result:

- `scope.selection.uniqueIds` lists the full nodes and nothing else; `scope.allElements` is false or copied. Every
  other node is a stub: `class`, `category`, `name` and `stub: true`, for each ref of a full node that was not taken.
  A dependent that the limit cut in `usedby` is left out, since nothing in the slice refers to it.
- `scope.fetched` records the fetch: `direction`, `depth` and `limit` when there was one, `cutAtDepth` when the limit
  cut the walk, `sourceSha256`, and `fromSlice: true` when the input was itself a slice. `direction` is required;
  `validate` reports a `direction` other than `uses`, `usedby` or `both`, a `depth` below 0, a `limit` or
  `cutAtDepth` below 1, a `sourceSha256` that is not 64 lowercase hexadecimal digits, `fromSlice` that is not true,
  and a record without `scope.selection.uniqueIds`.
- The last entry of `warnings` begins `fetched:` and names the starts, the direction, the depth, the limit, the
  classes stopped at and the SHA-256 of the input file, and ends `from a fetched slice of sha256 ...` when the input
  was a slice. When the limit cut the walk, one more begins `fetch:` and says at which depth and how many were left.
- A slice of a slice states its own fetch only: the `fetched:` and `fetch:` warnings of its input are not copied,
  and `srvt fetch` prints only its own cut.
- `geometry` holds the shapes the full nodes use, and `types` the names the slice uses. `scope.geometry` is copied
  (without a `scope` in the source, it is `summary` when a shape is only a summary, else `full`), and so is
  `scope.rebuildTested`, since the shapes are the source's, tested or not as it says.
- `coverage`, `scopeManifestHash`, `source` and the time are those of the whole capture, so `coverage` counts the
  document, not the slice.
- A node that is already a stub in the source stays one: it is never in `scope.selection.uniqueIds`, and `srvt fetch`
  counts it among the stubs.

`CaptureFetch.IsFetchedSlice(capture)` says whether a capture is a slice, from `scope.fetched` or, in a file written
before it, the `fetched:` warning. Deleting the warning leaves the slice a slice. `srvt show`, `coverage`, `validate`,
`index` and `query` say so when it is one: the counts they show are of the slice, or for `coverage` of the capture it
came from. A file of which more than half the nodes are stubs outside its selection and that has no `scope.fetched`
gets a `validate` warning. *Tests:* `tests/sRvt.Model.Tests/SliceCliTests.cs`,
`A_slice_whose_warning_is_deleted_is_still_a_slice_and_one_without_its_record_is_warned_of`,
`A_slice_of_a_cut_slice_states_only_its_own_cut_and_that_its_source_was_a_slice`.

**This is not a security boundary.** A file edited by hand can always lie: it can delete `scope.fetched` and add
full nodes, or claim to be a slice that is not. The record and the warning keep an honest slice from being taken for
a whole capture; nothing in a file proves where it came from.

An unknown key fails with exit 3 and writes nothing. *Tests:* `tests/sRvt.Model.Tests/Serialization/CaptureFetchTests.cs`,
`tests/sRvt.Model.Tests/FetchCliTests.cs`.

## Not in the format

- **The unit or spec of a double in `members`.** The API does not tell it; [READING.md](READING.md#units) has what helps.
- **A logical key for a node.** It is not stored, because it is computed from the class, the category and
  the name.
- **Construction inputs**, what is needed to create an element again. They will be added as optional data
  when Compose needs them.

**Spec keys have two forms.** Captures made before geometry was added key unit formats by the whole spec id
(`autodesk.spec.aec.electrical:power-2.0.1`), and later ones leave the version off
(`autodesk.spec.aec.electrical:power`). Both are valid in either version, so look a spec up with `TypeIds.Pair`, which finds either.
