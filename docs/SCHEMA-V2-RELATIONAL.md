# Project-capture schema version 2: a relational layout, and fetch

Status: implemented: layout T1 as the version 2 layout, and fetch, with the open questions decided as each
recommends. [As implemented](#as-implemented) lists where the code differs. It extends [SCHEMA-V2-DESIGN.md](SCHEMA-V2-DESIGN.md)
("declare once, write values bare") and changes nothing in it except where it says so.

The owner asked for "a similar structure of the data record that revit uses. principles of relational
databases with the ability to fetch and compose the dependent elements/data chains instead of taking a clumsy
recording approach." This document measures what that would mean for the file, and specifies the fetch.

**Recommendation in one paragraph.** Group the nodes into **one table per class** (`tables[class][key] = row`,
a row being the node as version 2 writes it, without `class`), and make that the version 2 layout before
version 2 ships. It keeps every value and parameter rule of version 2, keeps one row per line and named members,
and makes the full capture's `.gz` 13% smaller. Do **not** add tables of shared parameter values or shared value
objects: they save at most another 8% of the `.gz`, make lines unreadable by eye, and make one removed element
change up to 21,762 lines. Add a **fetch** operation in sRvt.Model and a `srvt fetch` verb that returns a node
with its dependency chain as a small, valid capture. Fetch works on any layout; it was prototyped on both.

Contents:

1. [What "relational" means for this format](#what-relational-means-for-this-format)
2. [The options](#the-options)
3. [Measurements](#measurements)
4. [The recommended layout](#the-recommended-layout)
5. [Fetch](#fetch)
6. [Changes to the version 2 implementation plan](#changes-to-the-version-2-implementation-plan)
7. [Costs and risks](#costs-and-risks)
8. [Open questions](#open-questions)
9. [Appendix: how this was measured](#appendix-how-this-was-measured)

## What "relational" means for this format

A relational database keeps each kind of thing in a **table**. Each table has **columns**, declared once, and
**rows**, one per thing. Each row has a **key**. A row that needs another thing holds that thing's key, not a
copy of it (a **foreign key**). Each fact is stored once (**normal form**). A **query** follows keys to put
the pieces back together.

In a capture:

| Relational idea | In version 1 | In version 2 | In this proposal |
|---|---|---|---|
| Table per kind of thing | one `nodes` map for every class | the same | `tables`, one per class |
| Columns declared once | no | `declarations.types[class]`: member and shape | the same, used as the table's columns |
| Row key | the node's `UniqueId` | the same | the same |
| Foreign key | `ref` values hold the `UniqueId` | bare `ref` strings | the same |
| Shapes stored once | `geometry`, keyed by content hash | the same | the same |
| Parameter definitions once | no: kind, key, storage type and spec on every entry | `declarations.parameters` | the same |
| Parameter value | on every element | `[id, value, display]` on every element | the same |
| Query that follows keys | none in the file; `srvt query --refs-to` in the index | the same | **fetch** |

So version 2 is already largely relational. What it does not do:

- **One table per class.** All 10,495 nodes of the full capture sit in one map, ordered by key, so a wall sits
  between a view and a material.
- **Dictionary encoding of repeated values.** The full capture has 277,841 parameter entries, of which only 19,559
  are distinct as `(definition, value, display)`. 97,486 nested objects in members are only 43,313 distinct
  (for example `XYZ` 47,410 / 12,631, `WorksetId` 9,354 / 1, `Color` 1,761 / 76).
- **Fetch with dependencies.** There is no operation that returns an element together with what it depends on.

One point decides much of what follows. **Two walls that both have Mark "A1" hold two facts, not one.** The
fact is "wall w1 has Mark A1". Storing the string "A1" once and pointing at it from both walls is not
normalisation, it is compression by dictionary. A database would store the value in each row too. The Revit API
presents parameters in the same split: a `Definition` (name and data type) shared by every element, a
`StorageType` on the `Parameter`, and a value on each element. Type parameters live on the type element, which
is a node of its own. Version 2's `declarations.parameters` plus per-element `[id, value, display]` is that split.
The dictionary options below are therefore judged as compression, against what gzip already does.

An IFC file is a table of entities with `#id` references, and the IFC schema lets one property set be related to
many elements through `IfcRelDefinesByProperties`. Whether Revit's IFC exporter shares property sets between
elements is unverified. No IFC size of the sample model was available, so the owner's yardstick (a capture no
bigger than an IFC export) is still not measured.

## The options

All examples are invented and show only what changes against version 2.

### Question 1: tables per class

**T1, row objects.** `tables` maps a class to its rows. A row is the version 2 node without `class`:

```json
"tables":{
"Autodesk.Revit.DB.Wall":{
"w1":{"category":"OST_Walls","members":{"Flipped":false,"GetTypeId":"t1"},"name":"Wall A","parameters":[["ALL_MODEL_MARK","A1"]]},
"w2":{"category":"OST_Walls","members":{"Flipped":true,"GetTypeId":"t1"},"name":"Wall B","parameters":[["ALL_MODEL_MARK","B1"]]}
}
}
```

The columns are `declarations.types["Autodesk.Revit.DB.Wall"]`, as in version 2.

**T2, row arrays.** Each table lists its member columns once, and a row is an array: `category`, `name`,
`geometry`, `parameters`, then the members in column order. A row that does not have exactly these fields and
every column (a stub, or a node with a member missing) is written as a T1 object, the long form:

```json
"tables":{
"Autodesk.Revit.DB.Wall":{"columns":["Flipped","GetTypeId"],"rows":{
"w1":["OST_Walls","Wall A",null,[["ALL_MODEL_MARK","A1"]],false,"t1"],
"w2":["OST_Walls","Wall B",null,[["ALL_MODEL_MARK","B1"]],true,"t1"]
}}
}
```

In the full capture, 10,132 rows fit the array form, 341 are stubs and 22 have a different set of members.

### Question 2: parameter values stored once

**P0, per element** (version 2): `[id, value]` or `[id, value, display]` on each element.

**P1, one table of distinct parameter rows.** `parameterValues` is an array of distinct compact entries, sorted by
their canonical text. An element holds the index of each of its entries:

```json
"parameterValues":[
["ALL_MODEL_MARK","A1"],
["ALL_MODEL_MARK","B1"]
],
...
"w1":{...,"parameters":[0]}, "w2":{...,"parameters":[1]}, "w3":{...,"parameters":[0]}
```

**P2, one value list per definition.** `parameterValues[id]` lists the distinct `[value]` or
`[value, display]` of that definition. An element holds `[id, n]`:

```json
"parameterValues":{
"ALL_MODEL_MARK":[["A1"],["B1"]]
},
...
"w1":{...,"parameters":[["ALL_MODEL_MARK",0]]}
```

**P3, parameter sets.** Each distinct whole parameter list is stored once in `parameterSets`, and an element holds
the index of its list. The full capture has 5,950 distinct lists among 10,495 nodes.

### Question 3: shared value objects

The reader rule for all three: at a place declared `object T`, a JSON object is the value itself, and a number
(or a key string) is a reference into `values[T]`.

**S1, every object of a declared type goes to that type's table.** Whether an object is shared depends only on its
type, so adding an unrelated element never moves an object between inline and shared. An `XYZ` member becomes an
index:

```json
"values":{
"Autodesk.Revit.DB.XYZ":[
{"X":0,"Y":-1,"Z":0},
{"X":1,"Y":0,"Z":0}
]
},
...
"w1":{"members":{"Orientation":1}}
```

**S1h**, the same with keys that are the shortest unique prefix (at least 8 hex digits) of the SHA-256 of the
object's canonical text instead of indices, so that keys do not shift when a value is added or removed:
`"Orientation":"9f86d081"`.

**S2, anything that occurs twice.** An object is shared when its content occurs at least twice in the capture,
and inline otherwise. Adding or removing one element can move objects between the two forms.

Nested objects are shared bottom-up in all three. Tagged objects (those that do not fit their place) stay inline.

## Measurements

Two real captures of one sample model, by the prototype ([appendix](#appendix-how-this-was-measured)). Each
layout is written in the line layout of version 2 with its new tables one entry per line. Gzip level 6.
"Lines" counts LF characters. Every row was checked for a lossless round trip to the version 1 content.

**Full capture** (every element: 10,495 nodes, 341 stubs):

| Layout | Raw MB | Gzip MB | Gzip vs v2 | Lines |
|---|---:|---:|---:|---:|
| v1 compact (today's `.gz`) | 129.27 | 6.81 | +53% | |
| **v2** (SCHEMA-V2-DESIGN) | **57.08** | **4.45** | | 14,015 |
| T1 tables, row objects | 56.65 | 3.86 | −13% | 14,679 |
| T2 tables, row arrays | 51.35 | 3.80 | −15% | 14,841 |
| P1 one table of parameter rows | 46.41 | 3.92 | −12% | 33,572 |
| P2 value lists per definition | 52.79 | 4.22 | −5% | 15,168 |
| P3 parameter sets | 56.13 | 3.94 | −11% | 19,967 |
| S1 objects by type, index | 52.82 | 4.14 | −7% | 110,501 |
| S1h objects by type, hash key | 55.06 | 5.75 | +29% | 110,501 |
| S2 objects seen twice, index | 52.29 | 4.39 | −1% | 39,020 |
| T1+P1 | 45.99 | 3.60 | −19% | 34,236 |
| T1+P2 | 52.36 | 3.72 | −16% | 15,832 |
| T1+P3 | 55.71 | 3.67 | −18% | 20,631 |
| T1+S2 | 51.86 | 3.83 | −14% | 39,684 |
| T1+P1+S1 | 41.73 | 3.61 | −19% | 130,722 |
| T1+P2+S1 | 48.11 | 3.72 | −16% | 112,318 |
| T1+P2+S1h | 50.34 | 5.33 | +20% | 112,318 |
| T2+P1 | 40.69 | 3.53 | −21% | 34,398 |
| T2+P1+S1 | 36.44 | 3.54 | −20% | 130,884 |
| T2+P2+S1 | 42.81 | 3.66 | −18% | 112,480 |
| T2+P3+S1 | 46.16 | 3.65 | −18% | 117,279 |
| **Recommended** (T1 without the `rows` wrapper) | **56.65** | **3.86** | **−13%** | **14,347** |

**Default-scope capture** (4,914 nodes, 1,092 stubs; 13.6 of its 18.2 MB are geometry):

| Layout | Raw MB | Gzip MB | Gzip vs v2 |
|---|---:|---:|---:|
| v1 compact | 41.85 | 2.72 | +20% |
| **v2** | **18.16** | **2.26** | |
| T1 | 17.95 | 2.21 | −2% |
| T2 | 17.37 | 2.20 | −3% |
| P1 | 18.04 | 2.25 | 0% |
| P2 | 18.13 | 2.26 | 0% |
| P3 | 18.13 | 2.25 | 0% |
| S1 | 15.57 | 2.25 | 0% |
| S1h | 16.85 | 3.22 | +42% |
| S2 | 15.24 | 2.29 | +1% |
| T1+P1 | 17.83 | 2.21 | −2% |
| T1+P2+S1 | 15.34 | 2.22 | −2% |
| T2+P1+S1 | 14.67 | 2.21 | −2% |
| **Recommended** | **17.95** | **2.21** | **−2%** |

**Diff churn.** For the full capture, three walked elements were each removed in turn and the capture written
again. The table gives the lines that changed apart from the element's own line:

| Layout | Changed lines per removed element (min / median / max) |
|---|---|
| v2, T1 (by construction), T2 | 0 / 0 / 0 |
| P1 (indices into one sorted table) | 0 / 0 / 18,751 |
| P2 (indices per definition) | 0 / 0 / 2,562 |
| S1 (indices per type) | 0 / 12,662 / 21,762 |
| S1h (hash keys) | 0 / 4 / 10 |
| S2 (twice, indices) | 0 / 1,319 / 2,825 |

An element whose values are all shared with other elements changes nothing. One with a value of its own removes a
row from a sorted table, and every index after it shifts.

**What the numbers say:**

- **Grouping by class is the cheapest gain.** T1 changes no value, only the order and grouping of the nodes, and
  takes 13% off the full capture's `.gz`. Rows of one class are alike, so gzip's 32 KB window finds them next to
  each other. The raw file shrinks by only 0.8% (the `class` field).
- **Row arrays (T2) add 1.5% to that** (3.86 → 3.80 MB gzip). They save 9% raw, but a line no longer says which
  member a value belongs to.
- **Gzip already removes most repetition.** On top of T1, a parameter table saves a further 7% (3.86 → 3.60),
  and shared objects save nothing (T1+P1 3.60, T1+P1+S1 3.61). Hash keys, the only stable keys, make the file
  larger, because random hex does not compress.
- **The parameter bytes are mostly the ids**: of 13.35 MB of parameter entries, 1.59 MB are display strings and
  most of the rest is the definition id repeated on each entry, which gzip handles well. P1 wins raw because it
  drops the id from each entry.
- **The default-scope capture gains little from anything** (2% at best), because geometry dominates it and its
  values repeat less.

## The recommended layout

**Version 2, with `nodes` replaced by `tables`.** Everything in SCHEMA-V2-DESIGN.md holds unchanged:
declarations, bare and tagged values, parameters, escapes, derivation, geometry, the line layout rules, sorted
keys, determinism and the reader's handling of version 1. The additions:

1. **`tables`** is a top-level object. Its keys are class names, the node's `class`. Its values are objects that
   map a node key to a **row**.
2. **A row is the version 2 node without its `class` member.** Its class is the key of its table. Stubs are rows
   too (`{"category":…,"name":…,"stub":true}`), in the table of their class.
3. **A node without a text `class`** stays in the top-level `nodes` map, exactly as in version 2. This is the long
   form for what does not fit a table. Neither real capture has one. A writer writes `nodes` only when it has such
   a node.
4. **A key is in at most one place**: one table, or `nodes`. A key in two places, or a row with a `class` member,
   makes the file invalid.
5. **Columns** are `declarations.types[class]`, as in version 2: one lookup rule for node classes and value types
   alike.
6. **Line layout:** `tables` is written one member per line (one class per line that opens its table), and each
   class table is a line table, one row per line. Tables are sorted by class name and rows by key, ordinally.
   In the full capture this is 166 tables and 14,347 lines.

Sorted keys put `declarations` and `geometry` before `tables`, so a streaming reader still meets the
declarations first. `tables` sorts after `scopeManifestHash` and `source` and before `types` and `warnings`.

**Reading** gains one step before SCHEMA-V2-DESIGN's step 3. In Python:

```python
nodes = dict(doc.get("nodes", {}))
for cls, rows in doc.get("tables", {}).items():
    for key, row in rows.items():
        nodes[key] = {**row, "class": cls}
```

**A complete example.** The same invented content as SCHEMA-V2-DESIGN.md's example, written by the prototype in
the recommended layout. It decodes to that example's version 1 twin byte for byte, and the decoded file passes
`srvt validate`.

```json
{
"capturedUtc":"2026-01-02T03:04:05Z",
"coverage":{
"classes":{
"Autodesk.Revit.DB.Wall":{"captured":2,"geometryOnly":0,"present":2,"stub":0},
"Autodesk.Revit.DB.WallType":{"captured":0,"geometryOnly":0,"present":1,"stub":1}
},
"notCaptured":[
{"area":"family internals","reason":"A family is a document of its own."}
]
},
"declarations":{
"parameters":{
"ALL_MODEL_MARK":{"key":"ALL_MODEL_MARK","kind":"builtIn","storageType":"String","value":"string"},
"ALL_MODEL_MARK#2":{"key":"ALL_MODEL_MARK#2","kind":"builtIn","storageType":"String","value":"string"},
"WALL_USER_HEIGHT_PARAM":{"key":"WALL_USER_HEIGHT_PARAM","kind":"builtIn","spec":"autodesk.spec.aec:length-2.0.0","storageType":"Double","value":"double"},
"project:Fire Rating":{"key":"Fire Rating","kind":"project","storageType":"String","value":"string"}
},
"types":{
"Autodesk.Revit.DB.Line":{"Length":"double","Origin":"object Autodesk.Revit.DB.XYZ"},
"Autodesk.Revit.DB.LocationCurve":{"Curve":"geometry"},
"Autodesk.Revit.DB.Wall":{"Flipped":"bool","GetMaterialIds":"set ref","GetTypeId":"ref","Lookup":"map string","Orientation":"object Autodesk.Revit.DB.XYZ","SketchId":"ref","StructuralUsage":"enum Autodesk.Revit.DB.Structure.StructuralWallUsage"},
"Autodesk.Revit.DB.XYZ":{"X":"double","Y":"double","Z":"double"}
}
},
"geometry":{
"f80d7804604e1c36183c2a5041e1ea32bd3cafcdb80f196e17c0d42d311ce31d":{"primitives":[{"members":{"Length":10,"Origin":{"X":0,"Y":0,"Z":0}},"type":"Autodesk.Revit.DB.Line"}]}
},
"kind":"project",
"revitVersion":"2024",
"schemaVersion":2,
"scopeManifestHash":"0123abcd",
"source":"example.rvt",
"tables":{
"Autodesk.Revit.DB.Material":{
"m1":{"category":"OST_Materials","name":"Concrete","stub":true}
},
"Autodesk.Revit.DB.Wall":{
"w1":{"category":"OST_Walls","members":{"CurtainGrid":{"kind":"error","typeName":"Autodesk.Revit.Exceptions.InvalidOperationException"},"Flipped":false,"GetMaterialIds":["m1",{"kind":"denied","reason":"unsupported"}],"GetTypeId":"t1","Location":{"kind":"object","members":{"Curve":"f80d7804604e1c36183c2a5041e1ea32bd3cafcdb80f196e17c0d42d311ce31d"},"typeName":"Autodesk.Revit.DB.LocationCurve"},"Lookup":{"entries":{"kind":{"asString":"a","kind":"string"},"other":{"asString":"b","kind":"string"}},"kind":"map"},"Orientation":{"X":1,"Y":0,"Z":0},"SketchId":null,"StructuralUsage":"NonBearing"},"name":"Wall A","parameters":[["WALL_USER_HEIGHT_PARAM",9.5,"9' - 6\""],["ALL_MODEL_MARK","A1"],["ALL_MODEL_MARK#2","A1"],["project:Fire Rating",null]]},
"w2":{"category":"OST_Walls","members":{"CurtainGrid":null,"Flipped":true,"GetMaterialIds":[],"GetTypeId":"t1","Location":{"kind":"object","members":{"Rotation":{"asString":"NaN","kind":"double"}},"typeName":"Autodesk.Revit.DB.LocationPoint"},"Lookup":{},"Orientation":{"X":0,"Y":-1,"Z":0},"SketchId":"BuiltInCategory.OST_Sketches","StructuralUsage":{"asString":"Bearing","kind":"enum"}},"name":"Wall B","parameters":[["ALL_MODEL_MARK","B1"],["WALL_USER_HEIGHT_PARAM",12,"12' - 0\""],["project:Fire Rating","1 HR"]]}
},
"Autodesk.Revit.DB.WallType":{
"t1":{"category":"OST_Walls","name":"Generic 200","stub":true}
}
},
"types":{
"Autodesk.Revit.DB.Element":{},
"Autodesk.Revit.DB.Wall":{"base":"Autodesk.Revit.DB.Element"}
},
"warnings":[
"An invented example."
]
}
```

**Invariants of SCHEMA-V2-DESIGN, checked:**

| Invariant | Holds | How |
|---|---|---|
| In-memory model unchanged, lossless | yes | grouping is a function of `class` and is undone exactly; checked on both real captures, the six committed fixtures and the example |
| Declarations derived deterministically from content | yes | unchanged; the input shuffled gives identical bytes on every input |
| Tagged long form for what does not fit | yes | values as in version 2; a node without a class stays in `nodes` |
| One entry per line | yes | one row per line |
| Sorted keys | yes | classes and keys sorted ordinally |
| Streaming read and write | yes | read: rows stream one per line and carry their class from the table header; write: see [plan](#changes-to-the-version-2-implementation-plan), step 3 |
| Readable with Python's standard library in a handful of steps | yes | one more step, five lines above |

**Rejected, and why:**

- **T2 row arrays.** 1.5% of gzip for lines that need a column list to read, a `grep '"Flipped":true'` that no
  longer works, and a second row form for stubs and odd rows.
- **P1, P2, P3 parameter tables.** P1 is the strongest (7% of gzip on top of T1). Each element's parameters become
  a list of numbers that say nothing without a lookup in a 19,555-line table, and one removed element changed
  18,751 lines. Version 2's per-element entry is already the Revit split of definition and value.
- **S1, S1h, S2 shared value objects.** Nothing on top of T1+P1 with indices; hash keys make the file 29% larger;
  every `XYZ` becomes a number pointing into a table of 96,318 lines; S2 moves objects between inline and shared
  when an unrelated element changes, which is the flip the task asked to avoid.

## Fetch

Fetch returns a node together with its dependency chain as a small, valid, self-contained capture. It is a query
over keys, so it works on every layout above, and it is the part of the owner's request that the file layout
cannot give by itself.

### Where it lives

- **Library: `sRvt.Model`**, as a static `CaptureFetch` (name open) in `sRvt.Serialization`. Compose, which ships
  in the add-in, is the main consumer ("compose the dependent elements"), and nothing that ships in the add-in may
  reference `sRvt.Index` (it brings a native SQLite library, AGENTS.md).
- **Index as an accelerator only.** The direction "what depends on it" needs reverse references. `sRvt.Index`
  already has them (`CaptureIndex.RefsTo`, the `ref` table indexed by target). The CLI passes them in when an index
  of the same capture is at hand. Without one, fetch makes one pass over the nodes to build them.
- **CLI: `srvt fetch`** in `sRvt.Cli`, which may use both.

### Library shape

The signatures are a design, not checked against any code.

```csharp
public enum FetchDirection { Uses, UsedBy, Both }

public sealed class FetchOptions
{
    public int? Depth { get; set; }                  // null: no limit. 0: the starts only, their targets as stubs
    public FetchDirection Direction { get; set; } = FetchDirection.Uses;
    public int? Limit { get; set; }                  // most full nodes; null: no limit
    public ISet<string> StopAt { get; } = new HashSet<string>();   // classes taken as stubs, never expanded
}

/// <summary>Random access to the nodes and shapes of one capture.</summary>
public interface ICaptureSource
{
    DocumentCapture Envelope { get; }
    Node? Node(string key);
    GeometryBlob? Shape(string hash);
    IEnumerable<string> Keys();
}

public static class CaptureFetch
{
    /// <param name="refsTo">Reverse references, for UsedBy and Both. Null: one pass over Keys() builds them.</param>
    public static SpooledCapture Fetch(ICaptureSource source, IReadOnlyCollection<string> starts,
        FetchOptions options, Func<string, IEnumerable<string>>? refsTo = null);
}
```

Sources:

- a whole `DocumentCapture`, for tests and small files;
- `NodeSpool` (with a new `Node(key)`; the spool already keeps the offset and length of each node on disk);
- a **line-file source**: one pass over a version 2 file records the byte range of each node line and shape line,
  and then reads only the lines asked for. A `.gz` cannot seek, so it is decompressed once into an on-disk
  `NodeSpool`. In the prototype the scan of the 57 MB full capture took 0.1 s.

### Behaviour

**Starts.** One or more node keys. A key that is not a node is an error. `srvt fetch --keys -` reads keys from
standard input, so a query's result can be fetched (for example every element of one workset: a `WorksetId` is an
object value, not a reference, so a workset is a query, not a closure).

**What a node refers to.** Every `ref` value anywhere in its members and parameter values (inside objects, lists,
maps and tagged values), the `faceMaterials` of its placed shapes, and the `ref` values in the members of its
shapes' primitives (for example the graphics style of an edge). **What it uses as shapes:** its
`geometry.shapes[].shape` and every value of kind `geometry` (for example `LocationCurve.Curve`). The prototype
first missed the second kind, and `srvt validate` caught it.

**Traversal.** Breadth first from the starts. `Uses` follows references out, `UsedBy` follows them in, `Both`
does both from every node it takes. Within one depth, nodes are taken in key order, so the result is the same
whatever the file's order, also when `Limit` cuts.

**Cycles.** A node is taken once. A reference to a node already taken is kept as it is and not followed again. The
depth of a node is its shortest distance from a start. Cycles are common: in the full capture, every element
whose closure was computed without a depth limit reached at most 382 nodes, and many reached the same 382.

**Built-in references.** A `ref` such as `BuiltInCategory.OST_Walls` is followed like a node key **when the
capture has a node with that key**, as category nodes do: in the full capture three category nodes are each
referred to by more than 1,000 nodes. Otherwise it is copied as it is; the validator accepts it by its prefix.

**The cut.** Every reference from a full node to a node that was not taken (beyond the depth, past the limit, or
of a `StopAt` class) gets a **stub** of the target: `class`, `category` and `name`, and its identifying members
once version 2's step 7 adds them to stubs. A node that is a stub in the source stays a stub. No reference is
left dangling, so the result validates. Stubs are the only option: a cut without them would make an invalid file.

**Large fan-out.** `UsedBy` on a hub takes a large part of the model. In the full capture: a `Phase` has 4,784
dependents, a `MechanicalSystemType` 2,912, two `Level`s 1,452 and 1,201, a `DuctType` 1,035. `Limit` stops taking
full nodes at that number; what is left becomes stubs, and a warning in the result says that the limit cut it.
`StopAt` keeps hubs as stubs (`--stop Autodesk.Revit.DB.Phase`). The list is the caller's data, not a list in code.

**The result** is a capture of the same format:

| Part | Content |
|---|---|
| nodes | the full nodes taken, and the stubs at the cut |
| geometry | the shapes the full nodes use |
| declarations | derived from the result's own content, as the writer always does |
| `kind`, `schemaVersion`, `source`, `revitVersion`, `capturedUtc`, `scopeManifestHash` | copied |
| `scope` | copied, with `selection.uniqueIds` = the keys of the full nodes. FORMAT.md's meaning of a selection then holds exactly: selected elements are in full, what they refer to are stubs |
| `coverage` | copied: FORMAT.md says that under a selection it still counts the whole document |
| `types` | the entries the result uses, with their bases (what `TypeUses` gives) |
| `warnings` | the source's, and one that says what was fetched: the starts, direction, depth, limit and the source's sha256 |

### CLI

```
srvt fetch <capture> <key>... -o <out> [--depth N] [--direction uses|usedby|both] [--limit N]
           [--stop <class>]... [--keys <file>|-] [--index <index>]
```

It never overwrites its input, like `convert`. The output is written as any capture is (gzip by the `.gz` name).
`--limit` defaults to 1,000 in the CLI and to none in the library. `--index` (or an index beside the capture that
`CaptureIndex.OpenFor` accepts) gives the reverse references for `usedby` and `both`.

### Prototype results

The prototype (Python, on the version 2 line file and on the recommended layout, with identical results) read each
needed line by its byte range. Every result was written as version 1, round-tripped through the version 2 codec,
and passed `srvt validate` (a Release build of today's `sRvt.Cli`): 35 results of 35.

Full capture, one element of each kind (the first non-stub node of its class in key order). "Full" includes the
start. Bytes are the result in the version 2 line layout.

| Element | Direction | Depth | Full | Stubs | Shapes | Bytes |
|---|---|---:|---:|---:|---:|---:|
| `Duct` | uses | 1 | 9 | 33 | 2 | 321,107 |
| | uses | 2 | 42 | 50 | 14 | 715,935 |
| | uses | all | 382 | 0 | 118 | 5,735,756 |
| | usedby | 1 | 6 | 27 | 2 | 311,630 |
| `FamilyInstance` | uses | 1 | 10 | 30 | 4 | 394,627 |
| | uses | 2 | 40 | 118 | 14 | 917,402 |
| | uses | all | 382 | 0 | 118 | 5,735,756 |
| | usedby | 1 | 4 | 23 | 3 | 316,101 |
| `ViewPlan` | uses | 1 | 6 | 8 | 0 | 250,711 |
| | uses | 2 | 14 | 16 | 0 | 263,564 |
| | uses | all | 73 | 0 | 1 | 368,545 |
| | usedby | 1 | 2 | 7 | 0 | 243,794 |
| `Level` | uses | 1 | 5 | 19 | 0 | 257,802 |
| | uses | 2 | 24 | 16 | 1 | 306,210 |
| | uses | all | 75 | 0 | 2 | 377,994 |
| | usedby | 1 | 78 | 56 | 28 | 1,239,080 |
| | both | 1 | 81 | 58 | 28 | 1,246,241 |

Over 200 random walked nodes, the closure with no depth limit had a median of 87 full nodes, a 90th percentile of
364 and a maximum of 382, of 10,495. At depth 1 the median was 6 (max 22), at depth 2 17 (max 82), at depth 3 40
(max 199). In the default-scope capture, a duct and a family instance reached 2 nodes with no limit, and a level 8.

About 0.24 MB of every result in the full capture is envelope: `types` 0.11 MB (copied whole by the prototype;
the specification prunes it), `warnings` 0.07 MB, `coverage` 0.04 MB, and the declarations. Building the reverse
references by one pass over every node took 2.5 s in Python.

## Changes to the version 2 implementation plan

The steps are those of SCHEMA-V2-DESIGN.md's [Implementation plan](SCHEMA-V2-DESIGN.md#implementation-plan).
After every step `sRvt.Model.Tests`, `sRvt.Index.Tests` and the CLI tests are green.

| Step | Status if the recommendation is adopted |
|---|---|
| 1. Codec, unused | **reused as it is** (values, declarations, parameters), plus the grouping below |
| 2. Version 2 current; read both | **changes**: the readers accept `tables` |
| 3. The writer | **changes**: writes `tables`; needs a spool read by class |
| 4. CLI: `upgrade`, `convert --layout` | reused as it is |
| 5. Docs | changes: one reading step, the `tables` section |
| 6. Live check | reused; compare against the tables layout's numbers |
| 7. Stub identifying members | reused; fetch's stubs benefit |
| new: fetch library and verb | after step 4 |

In order:

1. **Codec, plus grouping.** Step 1 as written. Add `Group`/`Ungroup` on `JsonObject` trees (`nodes` ↔ `tables`)
   beside the codec, with tests: every fixture and the example round-trip; a key in two tables, a key in a table
   and in `nodes`, and a row with a `class` member are refused; a node without a class stays in `nodes`.
   *Proof:* `dotnet test tests/sRvt.Model.Tests --filter "DeclaredValues|NodeTables"`.
2. **Version 2 current; read both, with tables.** Step 2 as written, and: `DocumentCaptureFile.Parse`/`Read`
   ungroup before decoding; `CaptureFileValidation` streams the rows of each table and gives the node its class
   from the table key; `sRvt.Index/CaptureReader` treats `tables` as it treats `nodes` (today it handles `nodes`,
   `geometry` and `types` as the large sections); the validator reports the three errors above with their JSON
   paths. Writers still write expanded `nodes`, which stays valid. *Proof:* the three test projects are green, with
   a new reader test per reader on a file in the tables layout.
3. **The writer, in the tables layout.** Step 3 as written, and: the line layout's line tables become
   `tables.<class>` instead of `nodes`; `SpooledCapture.Write` needs the nodes ordered by class, then key. The spool
   already keeps each entry's class beside its offset, so a new `NodeSpool.Read(order: byClass)` sorts the entries
   and reads them by offset, without another pass over the file. The writer's other passes (policy warnings,
   declarations) are unchanged. Freeze `Versions/v2.capture.json` and `v2-geometry.capture.json` in this layout.
   *Proof:* `sRvt.Model.Tests` green, including the existing spooled-versus-whole byte equality.
4. **CLI.** Step 4 as written.
5. **Fetch library.** `ICaptureSource`, its three sources (whole capture, `NodeSpool` with `Node(key)`, line file),
   and `CaptureFetch` in `sRvt.Model`. Tests on fixtures and small invented captures: depth 0 gives the starts and
   stubs; a cycle ends; a built-in ref with and without a node; `UsedBy` and `Both`; `Limit` cuts in key order;
   `StopAt`; the result validates and round-trips; the same result from each source and from both layouts.
   *Proof:* `dotnet test tests/sRvt.Model.Tests --filter CaptureFetch`.
6. **`srvt fetch`.** The verb, `--keys -`, and `--index` through `CaptureIndex.RefsTo`. Tests: a new
   `FetchCliTests` (refuses its input path, output validates, usage text). *Proof:* `sRvt.Model.Tests` and
   `sRvt.Index.Tests` green.
7. **Docs.** Step 5 as written, plus the `tables` section in FORMAT.md, the merge step in READING.md (with
   `ReadingExamplesTests`), and fetch in READING.md and INDEX.md. *Proof:* `ReadingExamplesTests` green.
8. **Live check (manual, the owner).** Step 6 as written, plus one `srvt fetch` of an element in each capture.
9. **Stub identifying members.** Step 7 as written.

## Costs and risks

Of the recommendation:

- **The JSON path of a node changes** from `nodes[key]` to `tables[class][key]`. A reader with only a key must
  merge the tables first (five lines) or scan. `grep '"<key>":'` still finds the line, because each row starts
  with its key.
- **Two places a node can be** (`tables`, and `nodes` for a node without a class). The rule is small, but it is one
  more thing for every reader and the validator, and it is never exercised by real captures.
- **The raw file does not shrink** (0.8%). The gain is in the `.gz` only, and it is 2% for the default scope.
  Someone who measures the plain `.project.json` against IFC gains almost nothing from this.
- **The writer orders by class**, which needs a new spool read and random access into the spool file. That is a new
  code path in the part of sRvt that has to stay fast and streaming.
- **The other agent's version 2 work changes** in three steps (reader, streaming validator and index reader,
  writer). Adopting this later would be a version 3 with its own upgrade step.
- **Lines stay long.** The median line of the full capture is 2,291 characters in version 2; grouping does not
  change that.

Of the rejected normalisation, if someone revisits it:

- **Readability by eye is where normalisation costs most.** P1 turns each element's parameters into numbers; S1
  turns each `XYZ` into a number. A person reading one line can no longer see a value without a second lookup,
  and a line taken out of the file no longer means anything alone.
- **Indices make diffs churn.** Up to 18,751 (P1) and 21,762 (S1) lines changed when one element was removed.
  Hash keys avoid that and cost 29% more gzip.
- **Readers get harder.** Each table is another rule ("a number here means an index there") and another error case.

Of fetch:

- **Closures are large in a connected model.** With no depth limit an element reached up to 382 nodes and 5.7 MB;
  `UsedBy` on a phase would take nearly half the model. Depth, `Limit` and `StopAt` are needed in practice, and the
  CLI defaults to a limit.
- **Reverse references cost a pass** without an index (2.5 s for the full capture in Python).
- **Stubs carry little** until version 2's step 7: a fetched stub of a family type cannot be matched to another
  capture by its logical key.
- **The result's `coverage` counts the whole document**, not the result. That is FORMAT.md's rule for a selection,
  but a reader who does not know it may misread it.

## As implemented

The C# writer gives the prototype's bytes for every fixture, the example above and both real captures (56,646,776
and 17,950,153 bytes), and both read to the same model as their version 1 files. `srvt fetch` gives the prototype's
nodes, stubs and shapes for every row of the table in [Prototype results](#prototype-results) and of the default
scope, and every result validates. Where the code differs from the text above:

- **A classed node in `nodes` is accepted,** not refused: the long form that step 2 still wrote. Every reader
  takes it and every writer puts it in its table. Text that `CanonicalJson` writes from the model is in this form.
  Refused, by every reader and with a path by `srvt validate`: a key in two tables or in a table and `nodes`, a row
  with a `class`, and a table that is not an object. A version 1 file with `tables` is refused by `upgrade`.
- **The writer orders by class through a temporary file.** `SpooledCapture.Save` reads the spool by class, as
  planned; a writer from text (`convert`, `upgrade`) encodes the nodes to a temporary file in file order and then
  copies them in table order.
- **The streaming validator falls back to the whole text** for a file with a fault in its tables; the problems it
  then reports are the same.
- **Fetch counts a stub of the source as taken,** as the prototype does: it is copied as it is and counts toward
  the limit. **A dependent that the limit cut in `usedby` is left out,** not stubbed: nothing in the result refers
  to it, so a stub would be an orphan.
- **`scope.selection` of a result is replaced,** not merged: `{uniqueIds: the full nodes}`. A source without
  `scope` gives `allElements` false and the geometry level its shapes show.
- **`types` is pruned** to what the result uses, so results are about 0.1 MB smaller than the table's bytes: the
  full capture's duct at depth 1 is 214,819 bytes, not 321,107.
- **`FetchOptions.SourceSha256`** puts the input's hash in the `fetched:` warning; the library cannot hash a source
  it does not read whole. The CLI sets it.
- **The line-file source (`CaptureFileSource`) reads only a version 2 lines file;** any other (zipped, indented,
  version 1) is converted once to a temporary lines file beside the output, deleted afterwards. The scan of the full
  capture and a fetch take 1.4 s with the index and 4.4 s without it, from the command line.
- The format is in [FORMAT.md](FORMAT.md#tables-one-per-class) and [FORMAT.md](FORMAT.md#a-fetched-slice).

## Open questions

1. **Columns in the table or in `declarations.types`?** A table could carry its columns (`{"columns": {...},
   "rows": {...}}`) so that they sit above the rows, as the owner described. *Recommendation:* keep them in
   `declarations.types`. One lookup rule for every type, no copy, and value types such as `XYZ` need declarations
   there anyway.
2. **A `rows` wrapper per table** for later per-table fields? *Recommendation:* no. Two lines per class and an
   extra level for nothing yet; a later field can come with a version.
3. **A parameter value table (P1) as an optional writer layout?** It is the only rejected option with a real gzip
   gain (7% on top of tables). *Recommendation:* wait for the IFC comparison. If the capture is then still too
   large, add P1 with hash or per-definition keys in a version 3 rather than specify an unused reader rule now.
4. **Display strings** (1.59 MB of the full capture's parameter bytes) could be derived from value and project units.
   *Recommendation:* keep them. They are Revit's formatting at capture time, which is content, and they are small.
5. **Should fetch follow hub references by default?** *Recommendation:* yes, with the CLI's limit of 1,000; `StopAt`
   for anyone who wants less. A built-in list of hub classes would be a per-class special case.
6. **Fetch's `Limit`: count full nodes, or bytes?** *Recommendation:* full nodes. Bytes depend on shapes and would
   make the cut depend on the layout.
7. **Node byte offsets in `sRvt.Index`**, so that fetch reads nodes through the index? *Recommendation:* no. The line
   scan takes a tenth of a second, and the index would have to know the layout.
8. **Integer surrogate keys** instead of `UniqueId` in refs (5.25 MB of the full capture's raw bytes are ref strings)?
   *Recommendation:* no. The `UniqueId` is the identity across captures and the thing people grep for; gzip takes most
   of it.
9. **Positional rows (T2) as a `--layout compact`?** *Recommendation:* no; 1.5% of gzip is not worth a second row form.

## Appendix: how this was measured

A throwaway Python prototype, outside the repository, built on the version 2 prototype of SCHEMA-V2-DESIGN.md
(which it does not change). For each layout it:

1. parsed the version 1 capture, keeping every number as its token text;
2. encoded it to version 2, then applied the layout's transformation;
3. wrote the line layout with the layout's tables one entry per line;
4. parsed that text, undid the transformation, decoded version 2, and compared the result's canonical compact text
   with the original's by SHA-256.

Inputs: both real captures (the full capture from a `.gz` of version 1 compact, the default-scope capture from an
indented version 1 file), the six committed fixtures (`small.capture.json` and `Versions/v1*.capture.json`, read
from `HEAD`), and the invented example. All 20 layouts were lossless on the fixtures, the example and both real
captures, and the recommended layout was lossless,
gave identical bytes from shuffled input, and ended in one LF with no CR or blank line, on all nine inputs.

The churn measurement removed three walked elements from the full capture, chosen with a fixed seed (an `Element`,
a `SpaceTag` and a `MechanicalSystem`), wrote each layout again, and counted the lines that differ as a multiset,
less the element's own line.

The fetch prototype scanned the line file once for the byte range of every node and shape line, read and decoded
only the lines it needed, wrote each result as version 1, checked that it round-trips through the version 2 codec,
and ran `srvt validate` on it.

The private captures supplied only counts, sizes and Revit API class and member names to this document.
