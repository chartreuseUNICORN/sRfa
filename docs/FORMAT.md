# The project-capture format: versions and compatibility

This is the compatibility policy for a **project capture**: a JSON document whose top-level `kind`
is `"project"`. Its shape is in [PROJECT-CAPTURE-PLAN.md](PROJECT-CAPTURE-PLAN.md), "Schema". Family
files have no `kind`, carry their own `schemaVersion`, and are not covered here.

**The current version is 1** (`SchemaVersions.DocumentCaptureCurrent`).
`DocumentCaptureFile.Write` writes only the current version: it throws `InvalidOperationException`,
naming both versions, for a capture at any other. Write captures through it. `CanonicalJson`
serializes whatever it is given and does not check. *Test:*
`Writing_a_capture_that_is_not_current_is_refused_and_writes_nothing`.

Every test named below is in `tests/sRvt.Model.Tests/DocumentCaptureVersioningTests.cs`.

## When the number changes

It goes up by one when a file written under the new rules could be **misread** under the old ones:

- a field is removed, renamed, moved or given another type;
- a field, or a `kind` string, changes meaning;
- **absence** changes meaning, for example from "not recorded" to "none", even if no field changes.

It does not change when a capture simply contains more: a new element class, member, parameter or
warning is data. A new optional field does not need a new number either, as long as ignoring it is
safe and its absence means "not recorded". Geometry came into version 1 this way. *Test:*
`The_frozen_v1_geometry_fixture_reads_validates_and_is_written_back_unchanged`.

A change to the number comes with an upgrade step in `DocumentCaptureUpgrader.Default` and a frozen
fixture, `TestData/ProjectCapture/Versions/v<N>.capture.json`, that is never edited afterwards.
*Test:* `Every_version_up_to_current_has_a_frozen_fixture_that_reads_and_validates`.

## What each version of file does when read

| The file's `schemaVersion` | `DocumentCaptureFile.Read` | `DocumentCaptureFile.Parse` |
|---|---|---|
| current | reads it | reads it |
| older | upgrades it, then reads it | the same |
| newer | `NotSupportedException` naming both versions | reads what it can and leaves the version for the validator; the same exception if the shape does not fit |
| missing, repeated, `null`, not an integer, or below 1 | `JsonException` | the same |

**Every earlier version stays readable.** There is no end date. Upgrading happens in memory, one
version at a time; the file on disk is not changed. *Tests:*
`Every_version_up_to_current_has_a_frozen_fixture_that_reads_and_validates`,
`The_small_v1_fixture_still_reads`, `The_frozen_v1_fixture_keeps_its_data`,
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
writing it again drops it. *Test:* `Unknown_fields_are_ignored_on_read_and_lost_on_write`.

**Unknown data is preserved.** Keys of maps (`nodes`, `members`, `entries`, `geometry`) and the
`kind` string of a value are data. A member or value kind the library has never seen is kept and
written back, and `validate` does not report it. *Test:*
`Unknown_members_and_value_kinds_are_preserved`.

## Unknown is not none

An old file can lack something because the model had none of it, or because the format had nowhere to
put it. An upgrade must not turn the second into the first. A step for a version that adds such a
thing adds an entry to `warnings` that names it as unknown, as the family readers in
`source/sRvt.Model/Legacy` already do. The chain does not enforce this; each step's own test must.
*Test:* `An_upgrade_records_what_the_old_version_could_not_hold_as_unknown`.

## `display` is informational

A parameter's `display` is the text Revit showed. It depends on the project's units and the UI
language, so it may be absent, and nothing should parse it or treat it as the value; `value` is the
value. `validate` never looks at it. `DocumentCaptureComparer` does compare it, because that checks
that two captures are the same document, not that they mean the same thing. *Test:*
`Display_is_informational_and_never_validated`.

## Planned for version 2 (not present)

None of this exists yet: no code reads or writes it, and the names may change. It is listed so that
these changes land together as one new version (issue 18):

- a `types` table, once per file;
- an enum value's type and number beside its member name;
- construction inputs: what is needed to create an element again;
- a coverage section: what was read, and what was not;
- a logical key for a node, beside its `UniqueId`;
- spec keys without their version. Captures made before geometry was added key unit formats by the whole
  spec id (`autodesk.spec.aec.electrical:power-2.0.1`), and later ones leave the version off
  (`autodesk.spec.aec.electrical:power`). Both are version 1, so until the step from 1 to 2 makes them
  alike, look a spec up under both forms.
