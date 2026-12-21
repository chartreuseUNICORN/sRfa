# Project-capture schema version 2: declare once, write values bare

Status: implemented, steps 1 to 5 of the [implementation plan](#implementation-plan), with the open questions decided
as each recommends, and with the nodes in a table per class as [SCHEMA-V2-RELATIONAL.md](SCHEMA-V2-RELATIONAL.md)
recommends: where this document says `nodes`, read `tables[class]`. Step 6 (the live check in Revit) and step 7
(stub identifying members) are still to do.
[As implemented](#as-implemented) lists where the code differs from this document, and why.

A version 1 capture repeats the type of every value next to the value. A double reads
`{"asDouble": 9.5, "kind": "double"}`, an enum repeats its full type name, and every parameter repeats its
kind, key, storage type and spec on every element. Version 2 does what Revit's parameter system does:
each thing is **declared once**, and the values that match their declaration are written **bare**. It also
gives the file a **line layout**, one node, shape, type or parameter definition per line, so that it stays
readable in a text editor and diffs well without the size of the indented layout.

The rules below were measured with a throwaway prototype on two real captures and on every frozen
fixture. Every one of them round-trips without loss ([Measurements](#measurements)).

Contents:

1. [At a glance](#at-a-glance)
2. [A complete example](#a-complete-example)
3. [Declarations](#declarations)
4. [Values: bare and tagged](#values-bare-and-tagged)
5. [Parameters](#parameters)
6. [Escapes](#escapes)
7. [How declarations are derived](#how-declarations-are-derived)
8. [The line layout](#the-line-layout)
9. [Reading a version 2 file](#reading-a-version-2-file)
10. [Validation](#validation)
11. [Upgrade and compatibility](#upgrade-and-compatibility)
12. [Geometry](#geometry)
13. [Stable logical keys](#stable-logical-keys)
14. [Where a design principle did not hold](#where-a-design-principle-did-not-hold)
15. [Measurements](#measurements)
16. [Implementation plan](#implementation-plan)
17. [Open questions](#open-questions)

## At a glance

| | Version 1 | Version 2 |
|---|---|---|
| A value | always tagged: `{"kind": ..., ...}` | bare when it matches the declaration of its place; tagged otherwise |
| The null value | `{"kind": "null"}` | JSON `null` |
| Member types | not in the file | `declarations.types`: type → member → shape |
| A parameter | `{"kind", "key", "storageType", "spec"?, "value", "display"?}` on every element | `declarations.parameters` once, then `[id, value]` or `[id, value, display]` per element |
| Layout of `.project.json` | indented | lines: one table entry per line |
| Layout of `.project.json.gz` | compact | lines (gzip of the same bytes) |
| Everything else | | unchanged: envelope, node fields, `types`, `coverage`, `scope`, geometry POCOs, keys, hashes |

The in-memory model (`DocumentCapture`, `Node`, `ValueNode`, `ParameterEntry`) does not change. Version 2
is an encoding of the same model. A version 1 file and its version 2 upgrade load as equal models.

## A complete example

The values are invented. The file below is exactly what the prototype writes for its version 1 twin. It
decodes back to that twin byte for byte, and today's `srvt validate` accepts the twin. The geometry key is the
real hash of its shape, so the hash check passes too.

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
"nodes":{
"m1":{"category":"OST_Materials","class":"Autodesk.Revit.DB.Material","name":"Concrete","stub":true},
"t1":{"category":"OST_Walls","class":"Autodesk.Revit.DB.WallType","name":"Generic 200","stub":true},
"w1":{"category":"OST_Walls","class":"Autodesk.Revit.DB.Wall","members":{"CurtainGrid":{"kind":"error","typeName":"Autodesk.Revit.Exceptions.InvalidOperationException"},"Flipped":false,"GetMaterialIds":["m1",{"kind":"denied","reason":"unsupported"}],"GetTypeId":"t1","Location":{"kind":"object","members":{"Curve":"f80d7804604e1c36183c2a5041e1ea32bd3cafcdb80f196e17c0d42d311ce31d"},"typeName":"Autodesk.Revit.DB.LocationCurve"},"Lookup":{"entries":{"kind":{"asString":"a","kind":"string"},"other":{"asString":"b","kind":"string"}},"kind":"map"},"Orientation":{"X":1,"Y":0,"Z":0},"SketchId":null,"StructuralUsage":"NonBearing"},"name":"Wall A","parameters":[["WALL_USER_HEIGHT_PARAM",9.5,"9' - 6\""],["ALL_MODEL_MARK","A1"],["ALL_MODEL_MARK#2","A1"],["project:Fire Rating",null]]},
"w2":{"category":"OST_Walls","class":"Autodesk.Revit.DB.Wall","members":{"CurtainGrid":null,"Flipped":true,"GetMaterialIds":[],"GetTypeId":"t1","Location":{"kind":"object","members":{"Rotation":{"asString":"NaN","kind":"double"}},"typeName":"Autodesk.Revit.DB.LocationPoint"},"Lookup":{},"Orientation":{"X":0,"Y":-1,"Z":0},"SketchId":"BuiltInCategory.OST_Sketches","StructuralUsage":{"asString":"Bearing","kind":"enum"}},"name":"Wall B","parameters":[["ALL_MODEL_MARK","B1"],["WALL_USER_HEIGHT_PARAM",12,"12' - 0\""],["project:Fire Rating","1 HR"]]}
},
"revitVersion":"2024",
"schemaVersion":2,
"scopeManifestHash":"0123abcd",
"source":"example.rvt",
"types":{
"Autodesk.Revit.DB.Element":{},
"Autodesk.Revit.DB.Wall":{"base":"Autodesk.Revit.DB.Element"}
},
"warnings":[
"An invented example."
]
}
```

What it shows:

| Where | Form | Why |
|---|---|---|
| `w1.Flipped`, `GetTypeId`, `StructuralUsage`, `Orientation` | bare | match their declarations |
| `w1.SketchId`, `w2.CurtainGrid` | `null` | the null value |
| `w2.SketchId` `"BuiltInCategory.OST_Sketches"` | bare | a built-in ref is a `ref` like a node key |
| `w1.GetMaterialIds` | bare array, one item tagged | the list fits `set ref`; the `denied` item cannot be bare |
| `w2.GetMaterialIds`, `w2.Lookup` | bare `[]`, `{}` | empty containers fit any declared container |
| `w1.CurtainGrid` | tagged `error` | errors are always tagged |
| `Location` | tagged `object`, members bare | two types meet at this place, so it is undeclared; each object's own members still use its type's declarations |
| `w2.Location.Rotation` | tagged `double` | `NaN` is written as text, which a bare double cannot hold |
| `w2.StructuralUsage` | tagged `enum` without `typeName` | the legacy form of an enum, from files written before enums had a type name |
| `w1.Lookup` | tagged `map` | a bare map with a key `"kind"` would read as tagged: the escape |
| `w1` parameters | `[id, value, display]`, in capture order, `ALL_MODEL_MARK#2` with its own id | see [Parameters](#parameters) |
| stubs `m1`, `t1` | unchanged | stubs have no values |
| geometry primitive | members bare | geometry uses the same declarations |

Some of these situations are rare in real captures. The example puts all of them in one file.

## Declarations

`declarations` is a top-level object with two members, both objects. Sorted keys put it before `geometry` and
`nodes`, so a reader that streams the file meets it first.

```
declarations := { "parameters": { id: definition, ... },
                  "types":      { typeName: { memberName: shape, ... }, ... } }

definition   := { "kind": text, "key": text,
                  "storageType"?: text, "spec"?: text, "value"?: shape }

shape        := "double" | "int" | "bool" | "string" | "typeId" | "ref" | "geometry"
              | "enum " typeName
              | "object " typeName
              | "list " item          (an ordered list: ordered true)
              | "set " item           (an unordered list: ordered false)
              | "map " item
item         := shape | "any"
typeName     := one or more characters: the rest of the string
```

Notes on the grammar:

- A shape is read from the left. `enum ` and `object ` take **the rest of the string** as the type name, so a
  type name may contain spaces, commas and brackets, as .NET generic names do. `list `, `set ` and `map `
  take the rest of the string as the item shape.
- `any` occurs only as an item. A container whose item is `any` is bare, but every item is tagged (or `null`).
- `declarations.types` is keyed by the type names that values use: a node's `class`, an object's `typeName`, a
  geometry primitive's `type`. These include names that are not .NET types, such as the `KeyValuePair`
  pseudo-type of map entries without text keys. They need not appear in the top-level `types` table, which
  keeps its version 1 meaning.
- A place with no entry in `declarations.types` is **undeclared**. Every value there is tagged.
- A parameter `id` is the `key` for kinds `builtIn` and `shared`, and `kind + ":" + key` for any other kind.
  The definition repeats `kind` and `key` so that nobody has to parse the id. `id` must equal the id that
  its own `kind` and `key` give.
- `declarations` may be missing. A missing `declarations` reads as `{"parameters": {}, "types": {}}`, and then
  every value must be tagged. sRvt always writes it.

## Values: bare and tagged

Every value has a **place**, and the place may have a declared shape:

| Value | Its place's declaration |
|---|---|
| a member of a node | `declarations.types[node.class][member]` |
| a member of a geometry primitive (curve, surface, primitive) | `declarations.types[primitive.type][member]` |
| a member of an object value, bare or tagged | `declarations.types[typeName][member]` |
| an item or entry of a **bare** container | the container's item shape (`any` means none) |
| an item or entry of a **tagged** container | none |
| a parameter value, compact form | the definition's `value` |
| a parameter value, long form | none |

**JSON `null` is always the null value**, `{"kind": "null"}`, at any place, declared or not.

**A JSON object with a member `"kind"` is always tagged.** It is exactly the version 1 value object. The only
change is that its own children are encoded in turn by these rules. Members of a tagged object use the
declarations of its `typeName`. Items and entries of a tagged list or map have no declaration.

**Anything else is bare** and must have a declared shape at its place. The table gives the bare form of each
kind and the condition under which a value may be bare. A value that does not meet the condition is tagged.

| `kind` | Bare when the value is exactly | Bare form | Declared shape |
|---|---|---|---|
| `double` | `{kind, asDouble}` with a number | the number | `double` |
| `int` | `{kind, asInteger}` with a number | the number | `int` |
| `bool` | `{kind, asBool}` | `true` / `false` | `bool` |
| `string` | `{kind, asString}` | the string | `string` |
| `typeId` | `{kind, asString}` | the string | `typeId` |
| `ref` | `{kind, ref}` with a string: node key or `BuiltInCategory.` / `BuiltInParameter.` / `BuiltInLinePattern.` name | the string | `ref` |
| `geometry` | `{kind, ref}` with a string: shape hash | the string | `geometry` |
| `enum` | `{kind, typeName, asString}`, both strings non-empty, `typeName` equal to the declared one; combined flags `"A, B"` included | the `asString` | `enum T` |
| `object` | `{kind, typeName, members}`, `typeName` non-empty and equal to the declared one, and no member named `kind` | a JSON object: the members, each encoded at its place in `T` | `object T` |
| `list` | `{kind, items, ordered}`, with `ordered` matching the declared head | a JSON array: each item encoded against the item shape | `list S` (`ordered: true`) or `set S` (`ordered: false`) |
| `map` | `{kind, entries}`, with no entry named `kind` | a JSON object: each entry encoded against the item shape | `map S` |
| `null` | `{kind}` | `null` | any place |
| `error`, `denied`, `truncated` | never | | |
| any kind sRvt does not know | never | | |

"Exactly" means the object has those fields and no others. A value with an extra or a missing field is
tagged, which is how fields that this library does not know survive at the JSON level.

The table also covers the special cases:

- **A double that is not finite** (`asString` `"NaN"`, `"Infinity"`, `"-Infinity"`) has no `asDouble`, so it is tagged.
- **Legacy forms are always tagged.** An enum without `typeName` is not "exactly `{kind, typeName, asString}`".
- **The `KeyValuePair` pseudo-type** is an ordinary `object` type name. Its `Key` and `Value` are declared like
  any other members, and in practice `Value` is often mixed and so undeclared.
- **Stubs** have no members or parameters and are unchanged.
- **Built-in refs** are bare strings. `ref` and `geometry` both encode to a bare string, and the declaration
  says which one it is.
- **Numbers keep their token text.** A bare number is the same JSON token that `asDouble` or `asInteger` held
  (G17 for doubles, as written by `CanonicalJson`). The declaration decides whether it is `double` or `int`,
  so `12` at a `double` place reads as the double 12.

**Containers fit by their head.** A bare list needs only the declared head (`list` or `set`). Each item then
decides for itself, bare when it fits the item shape and tagged when not. A list of refs with one `denied`
item is therefore a bare array with one tagged item. An object must match its declared `typeName` exactly. An
object of another type at a declared place is tagged.

**Decoding** reverses this. `null` gives `{"kind": "null"}`. An object with `kind` is copied, and its children
are decoded. Anything else is rebuilt from the declared shape: the kind comes from the shape, and the bare
JSON goes into the field that the table names. `ordered` comes from `list`/`set`, and `typeName` comes from
`enum T`/`object T`. These are errors, and they make the file invalid:

- a bare value where no shape is declared (or the item is `any`);
- a bare value whose JSON type does not fit its shape: a number for `double`/`int`, a boolean for `bool`, a
  string for the text shapes, an array for `list`/`set`, an object for `object`/`map`.

## Parameters

A node's `parameters` is still an array in capture order. The order carries meaning: in the full capture,
2,566 of 9,376 nodes list their parameters out of key order. Each entry is either compact or long.

**Compact**: `[id, value]` or `[id, value, display]`. `id` names a definition. The decoded entry is
`{kind, key, storageType?, spec?}` copied from the definition, plus the value decoded against the
definition's `value` shape, plus `display` when it is given. A third element is always the `display` string.

**Long**: the version 1 parameter object, `{kind, key, storageType?, spec?, value, display?}`, with `value`
tagged (or `null`) because it has no declaration. It is used when an entry cannot be compact:

- its id has no definition;
- its `storageType` or `spec` differs from the definition's, absence included;
- it has a field other than these six, or no `value`;
- its `display` is not a string.

`KEY#2`, the suffix that marks a repeated key, is part of the key. `ALL_MODEL_MARK#2` therefore gets its own
definition and is compact like any other. The validator's rule that `(kind, key)` is unique on a node still
holds after decoding.

The definition's fields come from the content ([derivation](#how-declarations-are-derived)):

- `storageType` and `spec` are the **majority** over all entries of that id, counting absence as a value. A
  tie goes to absence, then to the ordinally smallest text. The minority entries are written long.
- `value` is the join of the value shapes, as for members. It is omitted when it is mixed or has no evidence.

In the full capture, `storageType` never varied within a key. `spec` varied in 3 definitions, which left 7
of 277,841 entries in the long form.

## Escapes

A bare object or map is a JSON object, and a JSON object with a member `"kind"` reads as tagged. So:

- an `object` value with a member named exactly `kind`, or
- a `map` value with an entry key exactly `kind`

is **written tagged**, even where it fits its declaration. Its children are then encoded as children of a
tagged value: an object's members still use its type's declarations, and a map's entries have none. That is
the whole escape rule. No key is renamed or quoted.

The comparison is exact and case-sensitive. Revit members named `Kind` (for example `WallType.Kind`) do not
collide. Neither real capture needed an escape.

Arrays need no escape. A bare list is an array, a compact parameter is an array, and nothing tagged is an array.

## How declarations are derived

Declarations are a pure function of the version 1 content. Nobody configures them, and sRvt has no list of
them in code. In line with the reflection-driven extraction rule, there are no per-type branches.

**Evidence.** Each value at a place gives evidence about the place:

- a value that may be bare (the "exactly" column above) gives its own shape. For a container, the item shape
  is the join of its items' evidence, and `~` when there is none (an empty container, or only null, error,
  denied or truncated items).
- `null`, `error`, `denied`, `truncated`, legacy, non-finite and unknown values give **no evidence**.

**Join.** The evidence at a place is joined:

| join | result |
|---|---|
| no evidence ⊔ x | x |
| x ⊔ x | x |
| `list A` ⊔ `list B` (likewise `set`, `map`) | `list (A ⊔ B)`, where `~` ⊔ X = X |
| anything else | **mixed** |

A place is **declared** when its join is a shape. A `~` item becomes `any`. A place is **undeclared** when the
join is mixed or there is no evidence. So the rule is: one shape means declared, mixed shapes mean
undeclared. The refinement is that containers which disagree only about their items are declared with item
`any` (or a joined item) rather than left undeclared.

**Walk.** Places are visited as values are encoded:

- every node's members, in the context of `node.class`;
- every geometry primitive's members (`solids[].edges[].curve`, `solids[].faces[].surface`, `primitives[]`), in
  the context of its `type`;
- below any value, wherever it is (inside lists, maps, parameter values and tagged values), every `object`
  with a non-empty `typeName` has its members visited in the context of that `typeName`.

Parameter definitions come from every parameter entry with text `kind` and `key`. An id that two different
`(kind, key)` pairs produce gets no definition, and its entries are written long.

**Determinism.** The join is commutative, associative and idempotent, so the declarations do not depend on the
order of nodes, shapes, members or values. The majority rule counts values and breaks ties by a total order.
The output is written with sorted keys. Given the declarations, encoding each value is a function of the value
and its place. The version 2 bytes are therefore a function of the version 1 content only. The prototype
checks this by encoding each capture twice, once with its nodes and shapes shuffled, and comparing the bytes.
They were identical for every input.

**Streaming.** The derivation is a first pass over the content. The writer works from `SpooledCapture`: geometry
and the envelope are in memory, and the nodes are in a `NodeSpool` (on disk for large captures) that
`Read(sorted: true)` streams one node at a time. The capture already reads the spool twice: once for policy
warnings and type uses (`ProjectCapture.AddPolicyWarnings`), and once when writing. A declarations pass is a
third read. It keeps only the declarations, about 0.3 MB for the full capture, not the nodes.

**Writer and reader agree without coordination.** Any declarations that make every bare value decode are
valid. Derivation is only how sRvt chooses them. A file written by another tool with other, consistent
declarations reads to the same model ([Validation](#validation)).

## The line layout

Version 2 has one default layout for both `.project.json` and `.project.json.gz`:

- UTF-8 without a byte-order mark. LF line ends, no CR. The file ends in exactly one LF.
- Sorted keys (ordinal) everywhere, and the same number and string escaping as `CanonicalJson` (G17
  doubles, relaxed escaping). A raw LF can never occur inside a JSON string, so **every LF in the file is
  structural**.
- The top-level object is written one member per line:
  `{` LF, then `"name":value` for each member, members separated by `,` LF, then LF `}` LF.
- **Line tables** write one entry per line. Each line is `"key":value` for an object table or `value` for an
  array table, entries are separated by `,` LF, and the table is enclosed by `{` LF … LF `}` (or `[` LF … LF `]`).
  The line tables are:
  - `declarations.parameters` and `declarations.types`
  - `geometry` (one shape per line) and `nodes` (one node per line)
  - `types`, `coverage.classes`, `coverage.notCaptured`, `warnings`
- An object on the path to a line table (`declarations`, `coverage`) is written one member per line in the
  same way. Its other members are compact on their own lines.
- Every other value is compact, with no white space at all.
- An empty line table or object is written inline as `{}` or `[]`. A member that is absent is not written.
- An unknown top-level member, kept by `convert`, is compact on its own line.

The file is plain JSON, and any parser reads it. Line tools work without a parser. A node is one line, so
`grep`, `diff` and `git diff` show changes per node. To read one entry, strip a trailing `,` and parse
`{` + line + `}`. A `.gz` is the gzip of exactly these bytes.

`srvt convert --layout indented` gives the same content indented by two spaces, as version 1's
`.project.json` was. Indented to lines and back gives the same bytes, because only white space changes.

Line lengths in the full capture: 14,015 lines, median 2,291 characters, 99th percentile 18,692, longest
687,796 (one large shape). In the default-scope capture: 6,458 lines, median 751.

## Reading a version 2 file

This is the procedure READING.md will give, for a reader without sRvt.

1. **Parse the file as JSON** (gunzip first if it starts with `1F 8B`). Check that `kind` is `"project"` and
   `schemaVersion` is `2`. A version 1 file is read by the same procedure: it has no declarations and every
   value in it is tagged.
2. **Load the declarations.** `declarations.types[T][m]` is the shape of member `m` of type `T`.
   `declarations.parameters[id]` is a parameter definition. A missing `declarations` means both are empty.
3. **Read a value at a place.** `null` is the null value. A JSON object with a `kind` member is a tagged value:
   read it as in version 1, and read its members against `declarations.types[its typeName]`. Anything else is
   bare. Look up the shape of its place (the node's `class`, the primitive's `type`, the object's `typeName`, or
   the enclosing bare container's item shape) and rebuild the value with the table in
   [Values](#values-bare-and-tagged). For example, at `"enum T"` the string `"Basic"` is the enum value `Basic`
   of `T`.
4. **Read the parameters** of a node in order. An array `[id, value, display?]` takes `kind`, `key`,
   `storageType`, `spec` and the value's shape from `declarations.parameters[id]`. An object is the long form,
   and its `value` is read as an undeclared value (always tagged or `null`).

## Validation

`srvt validate` and `DocumentCaptureValidator` add these checks for version 2. Every check reports a problem
with its JSON path, as today.

- `declarations`, when present, is an object whose members are `parameters` and `types`, both objects.
- Every shape parses by the grammar, every type name in it is non-empty, and `any` occurs only as an item.
- Every definition has non-empty text `kind` and `key`, its id is the id of `(kind, key)`, `storageType` and
  `spec` are strings when present, and `value` is a shape when present.
- Every bare value has a declared shape, and its JSON type fits that shape.
- Every compact parameter has 2 or 3 elements, a first element that names a definition, and a string as its
  third element.
- After decoding, every version 1 check runs on the decoded model unchanged: keys, refs, the unique
  `(kind, key)` per node, stubs, geometry hashes, `types` and `coverage`.
- **A JSON `null` where version 1 required a value object** was silently accepted by the version 1 validator
  (`CheckValue(null)` returns). In version 2 it is the null value, so the problem goes away. For version 1
  files the validator should now report it ([Open questions](#open-questions), 5).

The validator does **not** require the declarations to be the derived ones. Consistent declarations are a
correct file. Canonical bytes are a property of sRvt's writer, and tests prove them, not validation
([Open questions](#open-questions), 8).

The JSON Schema `docs/schema/project-capture.v2.schema.json` describes the structure: the declarations
grammar as string patterns, a value as `null`, a tagged object, or any bare JSON, and a parameter as an
array or the long object. JSON Schema cannot express "fits the declaration of its place", so that check
belongs to the validator. READING.md says so.

## Upgrade and compatibility

**Read version 1 and 2, write version 2 only.**

| The file's `schemaVersion` | `DocumentCaptureFile.Read` / `Parse` |
|---|---|
| 2 | decode to the expanded tree, then deserialize |
| 1 | upgrade step 1→2 (stamp only), then deserialize |
| newer | as today: `Read` refuses, `Parse` leaves it to the validator |

The codec works on JSON trees (`JsonObject`), exactly like `DocumentCaptureUpgrader`, and keeps number tokens
as written. The model's JSON binding stays the **expanded** form, version 1's shape. Reading version 2 means
decoding to the expanded tree and then deserializing as today. Writing means serializing as today, then
encoding.

**The decoder is the identity on a version 1 file.** Every value in it is tagged, and no parameter is an
array, so decoding changes nothing. A reader therefore has one path for both versions, and a streaming reader
need not know the version before it meets the nodes. (`kind` and `schemaVersion` sort after `nodes`.)

**The upgrade step 1→2 in `DocumentCaptureUpgrader.Default` only stamps the version.** Version 2's meaning
is version 1's. The encoding is a writer concern, and the reader handles it before the upgrader runs. The
step exists because the FORMAT.md policy requires one per number.

**The version number changes** because a version 1 reader would misread a version 2 file: a bare value has no
`kind`, `null` changes meaning, and a parameter becomes an array. That is the "a field changes meaning" rule.

**`srvt upgrade <capture> -o <out>`**: reads version 1 or 2, refuses a file that does not validate, and writes
canonical version 2 in the line layout (gzip by the `.gz` name). It never overwrites its input, like
`convert`. It works on the JSON tree, so fields this library does not know are kept, as `convert` keeps them.
`srvt convert` also always writes version 2. It gains `--layout lines|indented` (default `lines`) and keeps
`--geometry`. A separate verb makes the one-time job obvious in the usage text and in READING.md. Its code is
`convert` without the layout and geometry options.

**Fixtures.** `TestData/ProjectCapture/Versions/v2.capture.json` is written once by the version 2 writer from
the content of `v1.capture.json`, then frozen, together with a `v2-geometry.capture.json` from
`v1-geometry.capture.json`. A test asserts that each frozen v1 fixture and its v2 twin load to models with
equal canonical JSON. No version 1 fixture is edited.

**What does not change:** every node key, geometry hash, member name, `types`, `coverage`, `scope`, warning
and stub. Redaction, `diff`, Compose, the index and everything else that works on the model see the same model.

## Geometry

Geometry uses the same encoding. Only `PrimitiveDef.Members` (curves, surfaces and primitives) hold
`ValueNode`s. Their place is `declarations.types[primitive.type][member]`. Points, transforms, edges, faces and
meshes are typed POCOs and are written as in version 1. `XYZ` objects inside curve members become bare
`{"X":…,"Y":…,"Z":…}`. That is why edges shrink from 25.6 MB to 9.0 MB in the full capture.

**Hashes do not depend on the layout.** `GeometryHasher` and `GeometryText` hash the model objects (value
kinds, and `PointDef` numbers rounded to 1e-9), not the file text. Decoding gives the same model, so the hashes
are the same, and the shape keys in the file do not change. In the prototype, every decoded file is byte-equal
to its version 1 original. The decoded example above passes `srvt validate`'s hash check.

## Stable logical keys

Issue 22 asks that elements be matched across captures by a logical key. `sRvt.Model/Identity` (`KeyRules`,
`CaptureKeyIndex`, `LogicalKey`) already builds that key from:

- the node fields `class`, `category` and `name`;
- for some classes, qualifiers read from **members**:
  - `FamilyName` for types;
  - `FamilyCategory` or `Category` for `Family`;
  - `GetFillPattern`'s `Target` and `IsSolidFill` for `FillPatternElement`;
  - `GraphicsStyleCategory` and `GraphicsStyleType` for `GraphicsStyle`;
  - `WhichParameter` for `PropertySetElement`.

Walked nodes have those members. **Stubs do not.** The validator says "a stub carries class, category and name
only". The key index already reports this ("a stub of class X carries no family name or other identifying
member"). Measured:

- The default-scope capture has 1,037 `GraphicsStyle` stubs, 20 `FamilySymbol` stubs and a few other type stubs,
  none of which can be keyed.
- The full capture has 339 `Category` stubs, which the category itself keys, and 2 `TextNoteType` stubs, which
  cannot be keyed.

**The smallest addition** is to let a stub carry **its identifying members**, exactly the members that
`KeyRules` reads for its class, and nothing else. There is no new field and no change to the format's shape,
since `members` already exists on every node. The rule works the same in version 1 and 2, and the members get
bare encoding through the ordinary declarations. The validator rule becomes "a stub carries class, category,
name and at most its identifying members". A `KeyRules.IdentifyingMembers(class)` list in `sRvt.Model` serves
the capture and the validator alike. A `GraphicsStyleCategory` ref on a stub must resolve, and category stubs
are already added for every category reached.

The alternative, a `familyName` node field, covers types but not `GraphicsStyle` or `FillPatternElement`.

This is a change to the capture's content, not to the encoding, so it ships as its own step after version 2
and needs a run in Revit. Matching and Compose are out of scope here.

## Where a design principle did not hold

| Principle | What held | What did not |
|---|---|---|
| 1. Same model, lossless | Every valid version 1 file round-trips token for token | A JSON `null` member (C# `null` in a members dictionary) is schema-invalid in version 1 but accepted by its validator. Version 2 has no encoding for it, because `null` now means the null value. The upgrade refuses such a file. Neither real capture nor any fixture has one. |
| 2. Declarations in the file, in the types table | They are in the file | Not in `types`. In version 1, a name missing from `types` means "not recorded", `{}` means a root class, and `TypeUses` decides which names belong there. Member shapes there would change all three, and pseudo-types such as `KeyValuePair` would need entries. So member shapes go in `declarations.types` and parameters in `declarations.parameters`. |
| 3. Bare when matching; null is null; tagged otherwise; escape for `kind` | Yes | Refined: containers fit by head and items decide one by one. The escape covers bare maps as well as objects. |
| 4. Derived, one shape → declared, mixed → undeclared | Yes, deterministic, and the spool allows the first pass | Refined: containers that differ only in items are declared with a joined item or `any`. |
| 5. Geometry the same; hashes layout-independent | Yes | |
| 6. Line layout, sorted keys, LF | Yes | Sorted keys put `kind` and `schemaVersion` after `nodes`. That is harmless because decoding is the same for both versions ([Upgrade](#upgrade-and-compatibility)). |
| 7. Read 1 and 2, write 2, upgrade verb, frozen fixture | Yes | The 1→2 upgrader step is only a stamp. The decoding sits in front of the upgrader, not in it ([Open questions](#open-questions), 4). |
| 8. Smallest addition for logical keys | Stubs may carry their identifying members | |

## Measurements

Two real captures of one sample model, measured by the prototype. "Compact" is version 1 with no white
space, which is what a version 1 `.gz` holds. Gzip level 6.

**Full capture** (every element: 10,495 nodes, of which 341 are stubs):

| Layout | Raw MB | Gzip MB |
|---|---:|---:|
| v1 indented (`.project.json` today) | 304.24 | 14.45 |
| v1 compact (`.gz` today) | 129.27 | 6.81 |
| **v2 lines** | **57.08** | **4.45** |
| v2 compact | 57.06 | 4.45 |
| v2 indented | 114.85 | 6.83 |

**Default-scope capture**:

| Layout | Raw MB | Gzip MB |
|---|---:|---:|
| v1 indented | 123.46 | 4.50 |
| v1 compact | 41.85 | 2.72 |
| **v2 lines** | **18.16** | **2.26** |
| v2 indented | 45.19 | 2.90 |

So the line layout costs almost nothing over compact (0.03%). Against today's files, a `.project.json` is
81% smaller in the full capture (85% in the default scope), and a `.gz` is 35% smaller (17%).

**Where the bytes went** (full capture, compact bytes, v1 → v2): node members 50.70 → 26.46 MB, node
parameters 40.32 → 13.51 MB, geometry edges 25.64 → 8.99 MB, geometry faces 8.60 → 3.88 MB. The declarations
cost 0.12 MB (types) and 0.16 MB (parameters).

**How much stays tagged** (full capture):

- 1,424,996 values bare and 168,575 `null`.
- 277,834 compact parameter entries and 7 long ones.
- 5,780 member places. 3,509 are declared, 5 are mixed (holding 2,833 values) and 2,266 have no evidence.
  Places with no evidence hold only null, error or denied values, so they cost nothing extra.
- 260 types have declarations. There are 1,151 parameter definitions: 1,022 `builtIn`, 128 `project`, 1 `shared`.
- Tagged values, by exclusive bytes: `error` 73,200 values / 5.93 MB, `denied` 37,467 / 1.41 MB, `object`
  5,355 / 0.95 MB, `double` 7, `list` 8, escapes 0. In total 8.29 MB, or 15% of the file.
- The mixed places are polymorphic objects: `FamilyInstance.MEPModel`, `LocationCurve.Curve` (`Line` or
  `HermiteSpline`), `FamilySymbol.GetStructuralSection`, `KeyValuePair.Value` (object or list) and
  `FilterStringRule.GetEvaluator`.

**Default-scope capture**: 722 places. 505 are declared, 1 is mixed (`FilterStringRule.GetEvaluator`, 10
values) and 216 have no evidence. 60 types have declarations, and there are 150 parameter definitions. Tagged:

- 2,620 objects (0.54 MB), mostly the entries of `Autodesk.Revit.DB.Visual.Asset.Get`, a `map any` of
  polymorphic asset property types, and `ElementParameterFilter.GetRules` items;
- 1,586 denied (0.06 MB);
- 4 errors.

**Losslessness, and how it was checked.** For each input, the prototype:

1. parsed the version 1 file, keeping every number as its token text;
2. encoded it to version 2 and wrote the line layout;
3. parsed that text again and decoded it;
4. compared the result's compact canonical JSON with the original's, byte for byte, and also by SHA-256.

All 8 inputs were equal: both real captures, `small.capture.json` and the five frozen `Versions/v1*` fixtures.
For each input it also checked that shuffled input gives identical bytes, and that the layout ends in `}` LF
with no CR and no blank line. The example in this document was checked the same way, and its version 1 twin
and the decoded copy both pass today's `srvt validate` (a Release build of `sRvt.Cli`).

The owner's yardstick is an IFC export of the same model. No IFC size was available here, so that comparison
is still to do.

## Implementation plan

Analog: `DocumentCaptureUpgrader` (JSON-tree work between file and model) for the codec, and
`SpooledCapture`/`CanonicalJsonStreamWriter` for the streaming writer. After every step `sRvt.Model.Tests`,
`sRvt.Index.Tests` and the CLI tests are green. Never build `sRvt.sln`.

1. **Codec, unused.** New `source/sRvt.Model/Serialization/DeclaredValues.cs`, or a better name:
   - shape grammar parse and print;
   - a `Declarations` builder fed node by node and shape by shape;
   - `Encode`/`Decode` of a node, a shape and a parameter on `JsonNode` trees, keeping number tokens.

   Tests in a new `tests/sRvt.Model.Tests/Serialization/DeclaredValuesTests.cs`:
   - every frozen fixture and the example of this document round-trips to equal canonical text;
   - shuffled input gives identical bytes;
   - the escape, the legacy enum, `NaN`, `null`, a refused JSON `null` member, a bare value with no
     declaration, and a bare value of the wrong JSON type.

   *Proof:* `dotnet test tests/sRvt.Model.Tests --filter DeclaredValues`.
2. **Version 2 becomes current; read both.**
   - `SchemaVersions.DocumentCaptureCurrent = 2`, and the step 1→2 (stamp) in `DocumentCaptureUpgrader.Default`.
   - `DocumentCaptureFile.Parse`/`Read`/`Load` decode before deserializing.
   - `CaptureFileValidation` (the streaming validator) reads `declarations` and decodes each node and shape. If
     the file does not have `declarations` before `nodes`, it gives up and validation falls back to the whole
     text, as it already does for anything unusual.
   - `sRvt.Index/CaptureReader` accepts 1 and 2 and decodes each node as it streams.
   - Version 2 checks in `DocumentCaptureValidator`, plus `docs/schema/project-capture.v2.schema.json`.

   Writers still write the expanded form, which is valid version 2 with no declarations, so nothing else
   breaks. Tests:
   - `DocumentCaptureVersioningTests`: v1 fixtures upgrade to 2, decoding is the identity on v1, and newer
     files are still refused;
   - `CaptureSchemaTests` (v2 schema);
   - `DocumentCaptureValidatorTests` (new checks);
   - `sRvt.Index.Tests` (reader);
   - golden texts that contain `"schemaVersion": 1` as *output* (not frozen fixtures) are updated.

   *Proof:* the three test projects are green.
3. **The writer.**
   - A line layout in `JsonLayout` (white space only, by the line-table paths).
   - A version 2 writer used by `DocumentCaptureFile.Write`/`Save`/`SaveFile`/`SaveText` and
     `SpooledCapture.Write`/`Save`: a declarations pass over `NodeSpool.Read(sorted: true)` and the geometry,
     then entries encoded as they stream.
   - `ProjectCaptureAttempt` writes its checked file as version 2, so the bytes validated are the bytes saved.
   - `GeometryReduction.Reduce` works on text: it decodes first, and the save re-encodes.

   Freeze `Versions/v2.capture.json` and `v2-geometry.capture.json`. Tests:
   - `DocumentCaptureRoundTripTests`, `DocumentCaptureRegressionTests` and `GeometryReductionTests`;
   - `RedactCliTests`, whose output is now v2;
   - the existing spooled-vs-whole byte-equality tests;
   - new: each v1 fixture and its v2 twin load to equal models, and save → load → save is byte-identical.

   *Proof:* `sRvt.Model.Tests` green.
4. **CLI.** `srvt upgrade`, `convert --layout lines|indented`, and the usage text in `source/sRvt.Cli/Program.cs`.
   Tests: `ConvertCliTests` (layout round trip lines ↔ indented gives the same bytes), a new `UpgradeCliTests`
   (v1 in → v2 out, refuses its input path, refuses an invalid file, keeps unknown fields), and `CliTests`
   (usage). *Proof:* `sRvt.Model.Tests` green.
5. **Docs.** FORMAT.md (version 2, layouts, the version table, the upgrade verb) and READING.md (the four-step
   procedure, with the example of this document). `ReadingExamplesTests` runs READING.md's examples, so it
   changes together with READING.md. *Proof:* `ReadingExamplesTests` green.
6. **Live check (manual, the owner):** capture the default scope and every element in Revit 2024, then
   `srvt validate` both files, compare sizes with this document, and compare with an IFC export. sRvt.Model
   changes need a Revit restart.
7. **Separate step after version 2: stub identifying members** ([Stable logical keys](#stable-logical-keys)).
   - `KeyRules.IdentifyingMembers`, used by the stubs of `ProjectCapture.AddStubs` and
     `CaptureContext` (where element stubs are made), and by the validator's stub rule.
   - `CaptureKeyIndex` stops reporting those stubs as unkeyable.
   - Needs a Revit run.

## As implemented

The C# writer gives the same bytes as the prototype for the repository's fixtures, the example above and both real
captures (57,075,858 and 18,155,992 bytes). Those numbers are of the `nodes` layout; with tables the C# writer gives
the same bytes as the relational prototype (56,646,776 and 17,950,153 bytes). Where the code differs from the text
above:

- **Nodes are in `tables`.** See [SCHEMA-V2-RELATIONAL.md](SCHEMA-V2-RELATIONAL.md#as-implemented). A file in this
  document's layout, every node in `nodes`, is still read; a writer puts the nodes in their tables.
- **The codec works on `JsonElement` and `Utf8JsonWriter`,** not on `JsonNode` trees. It reads a value and writes
  its encoding or decoding without building a second tree, so a node is the most it holds. Number tokens are copied
  as raw text, as planned.
- **Writers that start from text fall back to the whole tree** when the file is unusual: a key with a lone
  surrogate, `geometry` after `nodes`, or an unknown member whose name differs from a known one only by case.
  `convert` and `upgrade` are such writers. The output is the same; only the memory differs. The writers that start
  from the model (`DocumentCaptureFile.Write`, `SpooledCapture.Save`) do the same for a key with a lone surrogate.
- **The writers from the model do not check `kind`,** as `DocumentCaptureFile.Write` never did. Only the text
  writers require `kind` `"project"`, because they need it to know the file.
- **A version 1 file whose upgrade steps only stamp the number is not rewritten as text** before it is
  deserialized: the number is set on the model. With one step, 1→2, that is every version 1 file.
- **The validator reports the encoding problems first,** with their paths, then the version 1 checks of what
  could be decoded. Repeated keys inside `declarations` are reported, not thrown, when validating.
- **The index reader (`sRvt.Index`) needs `declarations` before `nodes`,** and says so, where the streaming
  validator falls back to the whole text: the index has no whole-text path. It reads both versions; an index made
  from a version 1 capture is made again, because the index format follows the current version. It uses a new
  public `sRvt.Serialization.CaptureDeclarations`, because only sRvt.Model may use System.Text.Json.
- **`SpooledCapture.Write(Stream, bool indented)` became `Write(Stream, CaptureLayout)`,** and
  `DocumentCaptureFile` gained `Save(capture, path, layout)` and `Write(capture, stream, layout)`. Every writer
  writes the lines layout unless told otherwise. `srvt redact` writes lines too.
- **Old fixtures through the model are not their v2 twins.** The model writes the empty lists of a shape
  (`"meshes":[]`) that the frozen version 1 files leave out; that was already so in version 1. Text writers give
  the twin exactly. The tests compare text paths with the twins and model paths with the encoding of the model.
- **READING.md** gives the four steps as three short functions (seven example blocks with the duct examples), and
  a test checks that they read each v2 twin to exactly the nodes of its version 1 fixture. It does not reproduce
  this document's example.
- **The add-in's check of a double capture** (`CaptureFileDifference.First`) finds the first difference by
  indentation, so it writes each lines-layout file indented to a temporary file first, a part at a time. Its paths
  are those of the version 2 text: `['Boundary'][1]['IsReadOnly']`, no longer `['Boundary']['items'][1]['members']
  ['IsReadOnly']['asBool']`.
- **`convert --geometry`** still loads the whole text (2.2 GB for the full capture), as before; everything else
  streams. Measurements are in [FORMAT.md](FORMAT.md#two-layouts-one-content).

## Open questions

1. **Errors are the largest tagged mass** (73,200 values, 5.93 MB, 10% of the full capture raw). Options:
   - keep them as they are;
   - a short tagged form, `{"error": "T"}`;
   - a table of distinct error values referenced by index.

   *Recommendation:* keep them for version 2. They gzip very well, they keep one tagged form, and a short form
   can come later with its own number if the IFC comparison says it matters.
2. **Polymorphic places stay tagged** (5 places, 0.95 MB). One option is a union shape such as
   `"object A|object B"` with a bare `$type`. *Recommendation:* no. It is small, and a second marker key would
   need a second escape.
3. **Sorted keys put `kind` and `schemaVersion` last.** A fixed order with those first would break the "sorted
   keys everywhere" rule that every layout and diff relies on. *Recommendation:* keep sorted keys. Decoding
   does not need the version first, and `declarations` already precedes `nodes`.
4. **Where the encoding sits.** Option A, recommended: a codec in front of the upgrader, with the model bound to
   the expanded form and the 1→2 step a stamp. Option B: the 1→2 upgrader step decodes, and the writer encodes.
   B ties a format encoding to a version step, and every future step would have to run on encoded trees.
   *Recommendation:* A.
5. **JSON `null` member in version 1** (C# null). *Recommendation:* the validator reports it in both versions
   from version 2 on ("a value is null; every value is an object with a kind"), the upgrade refuses it, and
   writers already never produce it (neither real capture has one).
6. **Declarations churn in diffs.** One new value of another type makes a place mixed, and every line that uses
   the place changes from bare to tagged. *Recommendation:* accept it. Compare captures with `srvt diff`, which
   works on the model, and say so in FORMAT.md. Sticky or configured declarations would break "derived from
   content".
7. **`XYZ` as `[x, y, z]`.** A positional form would save more, but it is a second rule, per type, and hides
   the member names. *Recommendation:* no. Gzip already removes most of the repeated `"X":`.
8. **Should the validator require canonical declarations?** *Recommendation:* no. Consistency is correctness,
   and canonical bytes are a tested writer property. A later `srvt validate --canonical` can add it if a
   second writer appears.
9. **Consumers that read version 1 values** (for example FamilyDiff, which builds its own engine). There is no
   version 1 writer. *Recommendation:* none until someone asks. If they do, `convert --tagged` can write version
   2 with empty declarations, which is valid and has version 1's value shapes.
10. **An escaped container loses its item context** (its entries are tagged too). *Recommendation:* keep the
    simple rule. No real capture needed an escape.

## Appendix: the prototype

A throwaway Python prototype, outside the repository, implements exactly these rules. It is not part of
sRvt and is not to be ported line by line: the C# codec is written from this document.
