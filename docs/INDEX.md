# Capture index

A project capture can be hundreds of megabytes of JSON. `sRvt.Index` makes a SQLite file from it, to browse
and query the capture without loading it. The capture stays the master: delete an index whenever you like and
build it again.

**An index holds the same private data as its capture**, and so does the temporary file of a build,
`~*.srvt-index.tmp`. Redact the capture first, then make the index. `srvt redact`, `srvt convert` and the save in
Revit delete an index beside their output, because that is of an older capture.
`sRvt.Index` brings a native SQLite library, so nothing that runs inside Revit may reference it.

## Use

```bash
srvt index model.project.json
srvt query model.project.json --class WallType --param WALL_ATTR_WIDTH_PARAM=0.5..1
srvt query model.project.json --refs-to 60f91daf-3dd7-4283-a86d-24137b73f3da-0001fd0b --json
```

```csharp
using var index = CaptureIndex.OpenOrBuild("model.project.json", out var built);
var query = new NodeQuery { Category = "OST_Walls", Values = { ValueTest.Parameter("WALL_ATTR_WIDTH_PARAM") } };
foreach (var node in index.Find(query, limit: 100).Items) { }
```

`srvt help` lists the options. Every list has a limit, says whether there is more (`HasMore`), and has a fixed
order: nodes by key, and what is in a node as canonical JSON has it. (Keys with characters above U+FFFF, such as
emoji, come last in the list of nodes; canonical JSON puts them before U+E000.) There is no SQL in the interface.

`srvt fetch --direction usedby` (or `both`) takes the references to a node from the index beside the capture, or the
one `--index` names, when it was made from the capture as it is; without one it reads every node once. The result
is the same. See [FORMAT.md](FORMAT.md#a-fetched-slice).

## When an index is refused

| `IndexProblem` | Meaning | `OpenOrBuild` and `srvt query` |
|---|---|---|
| `OtherCapture` | Made from another capture, or from this one before it changed | build it again |
| `OtherVersion` | Another index layout or capture format | build it again |
| `Damaged` | Cut short or corrupt | build it again |
| `NotAnIndex` | Some other file | stop; the file is never overwritten |

The check against the capture is a sha256 of its decompressed JSON. A readable file and a zipped one without
indentation differ in that, so each has its own index, with the same content. It reads the whole capture each time. `CaptureIndex.Open` takes an index alone and does not check.

A build writes its temporary file beside the index and renames it when it is complete. A build that was killed
leaves the file; the next build in that folder deletes it once it is ten minutes old. If another program has the
old index open, a build waits three seconds and then stops with an error, unless that one is already right.

Damage to single bits inside an index is not noticed, and can give wrong answers. If in doubt, close the programs that have it open, delete it and build again.

Not indexed, with an error: a UTF-16 file; a node larger than 128 MB; and a capture in which long names are above
so many values that the paths would take over ten times the size of the capture.

## What a missing value means

| What you see | Meaning |
|---|---|
| `Empty` | Read, and nothing in it: null, a text without characters, a collection without items |
| `Redacted` | Removed by `srvt redact`. Whether there was anything is not known |
| `NotCaptured` | Left out, cut short or failed at capture. `Reason` or `Type` says why |
| `IsStub` on a node | Only its identity was captured, because another node refers to it |
| No such value | Not recorded. The class may have no such member, or the capture may leave it out: see `Envelope.Coverage.NotCaptured`, or `srvt coverage`. `srvt query --member` says so for a member listed there |
| No such node | See `CaptureIndex.Envelope`: its scope, coverage and warnings say what was left out |

## What is in it

Every node; every member and parameter value, also inside objects and collections, by path; every reference
from node to node; the box around each node (of its shapes, or else its `BoundingBox` member); and the hashes of each node's shapes. Not in it, so read the capture for them: the shapes
themselves, references inside a shape (such as the graphics style of an edge), the `types` section, and the
numbers of enum values.

A path is `Definition.Fields[2].Name`. Keys of a map, and names that are not identifiers, are in quotes:
`GetEndPoint['0'].X`. References also come from `parameters['builtIn:ELEM_TYPE_PARAM']` and
`geometry.shapes[0].faceMaterials`; the latter has each material once.

Numbers are in Revit's internal units. `Unit` is set only where the object that holds a number names its unit
(`GetUnitTypeId`). `IndexedParameter.Spec` says which quantity the number of a parameter is, if the capture has it.
[READING.md](READING.md#units) has the unit of each.

## Changing the layout

The tables are in `source/sRvt.Index/IndexSchema.cs` and are not a public format: use the library. With any
change to them, or to what is put in them, raise `IndexSchema.Version`. There is no migration.
