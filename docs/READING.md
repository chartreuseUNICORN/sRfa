# Reading a project capture without sRvt

A capture is JSON in UTF-8, in one of three containers with the same content. `model.project.zip`, which Revit saves by
default, is a ZIP with a JSON file for each class: a reader opens only the ones it needs. `model.project.json` is all of
it as one text, and `model.project.json.gz` is gzip around that text. Any language with ZIP or gzip and JSON can read it. [The schema](schema/project-capture.v2.schema.json) describes every
property, and [FORMAT.md](FORMAT.md) has the rules. Check that `kind` is `project` and `schemaVersion` is 2 (or 1:
see [Version 1](#version-1)), and ignore properties you do not know.

sRvt writes one element, shape or table entry per line, so `grep` and `diff` work per entry. `srvt convert --layout
indented` writes the same content indented, for a text editor.

## The shape of the file

| Property | What is in it |
|---|---|
| `tables` | Elements, categories and other objects: one table per class, and in it each node by key. The key of an element is its Revit `UniqueId`. `tables["Autodesk.Revit.DB.Mechanical.Duct"]` holds every duct |
| `nodes` | Nodes by key, each with its `class` if it has one: a node without a class is always here, and a node may also be here in the long form that version 1 writes, with its class. sRvt writes classed nodes in their tables, but other writers need not, so read both. A version 1 file has every node here |
| `declarations` | The shape of each member of each class, and the definition of each parameter, given once for the file |
| `geometry` | Every shape once, by hash. In two real files, 28% of one with every element and 84% of one with settings and types only |
| `types` | Base classes, and the numbers behind enum names |
| `coverage`, `scope`, `warnings` | How much of the document is here, and what was left out |

A node has a `class` (the name of its table, which the row itself does not repeat), `category`, `name`, `members`
(what the API object says), `parameters` and, if it has a shape, `geometry`. A key is in one place only: one table,
or `nodes`. Every value is, once read, an object with a `kind`, and the value is beside it:

| `kind` | Read |
|---|---|
| `double`, `int`, `bool` | `asDouble`, `asInteger`, `asBool`. A double that is not finite is text in `asString` |
| `string`, `enum`, `typeId` | `asString` |
| `ref` | `ref`: the key of a node, in whichever table it is. If there is no such node, it is a built-in name such as `BuiltInCategory.OST_Walls` |
| `object`, `list`, `map` | `members`, `items`, `entries`, with more values in them |
| `geometry` | `ref`: a key of the top-level `geometry` |
| `null` | Read, and there was nothing |

The file does not repeat the kind where the declarations already say it. `"Width": 1.5` in a node whose class
declares `Width` as `double` is the value `{"kind": "double", "asDouble": 1.5}`, and a parameter is written
`["CURVE_ELEM_LENGTH", 10]`, its kind, storage type and spec taken from its definition. The four steps below turn
the file back into objects with a `kind`. JSON Schema cannot check that a value fits its declaration; `srvt
validate` does.

`members` are what the API object says and `parameters` are what Revit's Properties palette shows. Doubles need a
unit: see [Units](#units).

**Two kinds of node.** `scope.allElements` says whether the capture read every element.

- If it is true, elements have their members and parameters.
- If it is false ("project settings and types" in Revit), model elements such as ducts and walls are there **only for
  their geometry**. They have a class, category, name and shapes, one member, `GetTypeId`, and no parameters. Their type
  is usually only a stub: its class, category and name. `GetTypeId` is `null` where Revit has no type. Their
  length, level, system and so on are **not recorded**; capture every element to get them.
  `coverage.classes` counts these nodes by class, as `geometryOnly`.

## Examples

Python, standard library only. Each example continues the one before.

**1. Parse the file,** whichever of the three it is:

```python
import csv, gzip, json, zipfile

def read_package(path, classes=None, shapes=True):
    """The capture in a ZIP. classes: the names of the classes to open, or None for all."""
    with zipfile.ZipFile(path) as package:
        manifest = json.loads(package.read("manifest.json"))
        if manifest["format"] != "srvt-package" or manifest["formatVersion"] != 1:
            raise ValueError("not a package of version 1")
        capture = json.loads(package.read("capture.json"))
        for part in manifest["parts"]:
            kind = part["kind"]
            if kind == "table" and (classes is None or part["class"] in classes):
                capture["tables"][part["class"]] = json.loads(package.read(part["path"]))
            elif kind == "nodes" or kind == "geometry" and shapes:
                capture[kind].update(json.loads(package.read(part["path"])))
    return capture

def read(path):
    with open(path, "rb") as file:
        start = file.read(2)
    if start == b"PK":
        capture = read_package(path)
    else:
        with (gzip.open if start == b"\x1f\x8b" else open)(path, "rt", encoding="utf-8") as file:
            capture = json.load(file)
    if capture.get("kind") != "project" or capture.get("schemaVersion") not in (1, 2):
        raise ValueError("not a project capture of version 1 or 2")
    return capture

capture = read("model.project.zip")
```

**2. Load the declarations.** `types[T][m]` is the shape of member `m` of class or type `T`, such as `"double"`,
`"enum Autodesk.Revit.DB.WallKind"` or `"list ref"`. `parameters[id]` defines a parameter:

```python
declarations = capture.get("declarations", {})
types = declarations.get("types", {})
parameters = declarations.get("parameters", {})
```

**3. Read a value at its place.** `null` is the null value. An object with a `kind` is written in full, as in
version 1; only what is inside it is read in turn. Anything else is bare: the shape of its place says what it is.
The place of a member is the class of its node, the `typeName` of its object or the `type` of its shape primitive; the
place of an item is the item shape of its bare list or map:

```python
SCALARS = {"double": "asDouble", "int": "asInteger", "bool": "asBool", "string": "asString",
           "typeId": "asString", "ref": "ref", "geometry": "ref"}

def value(raw, shape=None):
    """The value as an object with a kind. shape is what the place declares, or None."""
    if raw is None:
        return {"kind": "null"}
    if isinstance(raw, dict) and "kind" in raw:
        tagged = dict(raw)
        if "members" in raw:
            tagged["members"] = members(raw["members"], raw.get("typeName"))
        if "items" in raw:
            tagged["items"] = [value(item) for item in raw["items"]]
        if "entries" in raw:
            tagged["entries"] = {key: value(entry) for key, entry in raw["entries"].items()}
        return tagged
    if shape in (None, "any"):
        raise ValueError(f"{raw!r} has no kind and no declared shape")
    head, _, rest = shape.partition(" ")
    if head in SCALARS:
        return {"kind": head, SCALARS[head]: raw}
    if head == "enum":
        return {"kind": "enum", "typeName": rest, "asString": raw}
    if head == "object":
        return {"kind": "object", "typeName": rest, "members": members(raw, rest)}
    if head in ("list", "set"):
        return {"kind": "list", "items": [value(item, rest) for item in raw], "ordered": head == "list"}
    if head == "map":
        return {"kind": "map", "entries": {key: value(entry, rest) for key, entry in raw.items()}}
    raise ValueError(f"unknown shape {shape!r}")

def members(raw, type_name):
    declared = types.get(type_name, {})
    return {name: value(member, declared.get(name)) for name, member in raw.items()}
```

**4. Read the parameters** in order. `[id, value]` or `[id, value, display]` takes the rest from its definition. An
object is written in full, and its `value` has no declared shape:

```python
def parameter_entry(raw):
    if isinstance(raw, list):
        definition = parameters[raw[0]]
        entry = {field: definition[field] for field in ("kind", "key", "storageType", "spec") if field in definition}
        entry["value"] = value(raw[1], definition.get("value"))
        if len(raw) > 2:
            entry["display"] = raw[2]
        return entry
    entry = dict(raw)
    if "value" in entry:
        entry["value"] = value(entry["value"])
    return entry

def node(raw):
    read = dict(raw)
    if "members" in raw:
        read["members"] = members(raw["members"], raw.get("class"))
    if "parameters" in raw:
        read["parameters"] = [parameter_entry(entry) for entry in raw["parameters"]]
    return read

nodes = {key: node(raw) for key, raw in capture.get("nodes", {}).items()}
for name, table in capture.get("tables", {}).items():
    for key, raw in table.items():
        nodes[key] = node({"class": name, **raw})
```

`nodes` now has every node by key, with its class, as a version 1 file writes it.

List the ducts with their length, which only a capture of every element has. The ducts are the nodes of that class,
wherever they were in the file: most are in their table, and some can be in `nodes`. `spec` says which quantity a number is, and so what to multiply it by:

```python
FT = 0.3048

# Spec id without its version: factor from Revit's internal unit to SI, and the SI unit. More are under "Units".
SI = {
    "autodesk.spec.aec:length": (FT, "m"),
    "autodesk.spec.aec:area": (FT ** 2, "m2"),
    "autodesk.spec.aec:volume": (FT ** 3, "m3"),
    "autodesk.spec.aec:angle": (1, "rad"),
    "autodesk.spec.aec:slope": (1, "rise/run"),
    "autodesk.spec.aec:number": (1, ""),
    "autodesk.spec.aec.hvac:ductSize": (FT, "m"),
    "autodesk.spec.aec.hvac:airFlow": (FT ** 3, "m3/s"),
    "autodesk.spec.aec.hvac:velocity": (FT, "m/s"),
    "autodesk.spec.aec.hvac:pressure": (1 / FT, "Pa"),
    "autodesk.spec.aec.hvac:friction": (1 / FT ** 2, "Pa/m"),
    "autodesk.spec.aec.hvac:temperature": (1, "K"),
    "autodesk.spec.aec.piping:pipeSize": (FT, "m"),
    "autodesk.spec.aec.electrical:potential": (FT ** 2, "V"),
    "autodesk.spec.aec.electrical:apparentPower": (FT ** 2, "VA"),
}

def parameter(node, key):
    for entry in node.get("parameters", []):
        if entry["key"] == key:
            return entry

def si(entry):
    """The number of a parameter and its unit. Where the unit is not known, the number is as it is in the file."""
    if not entry or "asDouble" not in entry["value"]:
        return None, "not recorded"
    number, spec = entry["value"]["asDouble"], entry.get("spec")
    if spec is None:
        return number, "in internal units, spec not recorded"
    if spec.rsplit("-", 1)[0] not in SI:
        return number, "in internal units of " + spec
    factor, unit = SI[spec.rsplit("-", 1)[0]]
    return number * factor, unit

DUCT = "Autodesk.Revit.DB.Mechanical.Duct"
keys = sorted(key for key, node in nodes.items() if node.get("class") == DUCT)
ducts = {key: nodes[key] for key in keys if not nodes[key].get("stub")}

for key, duct in ducts.items():
    length, unit = si(parameter(duct, "CURVE_ELEM_LENGTH"))
    print(key, "length", unit if length is None else f"{length:.3f} {unit}")
```

Follow a reference, here from a duct to its type. The member `GetTypeId` is there in both kinds of node.
The type may be a stub, which has a name but no members or parameters:

```python
def follow(value):
    """The node a ref names, or None for a built-in name and for any other kind of value."""
    return nodes.get(value["ref"]) if value and value["kind"] == "ref" else None

for key, duct in ducts.items():
    duct_type = follow(duct["members"].get("GetTypeId"))
    print(key, duct_type.get("name") if duct_type else "no type in the file")
```

Write a CSV. The unit has a column of its own, because not every file says which it is:

```python
with open("ducts.csv", "w", newline="", encoding="utf-8") as file:
    table = csv.writer(file)
    table.writerow(["id", "type", "length", "unit"])
    for key, duct in ducts.items():
        duct_type = follow(duct["members"].get("GetTypeId"))
        length, unit = si(parameter(duct, "CURVE_ELEM_LENGTH"))
        table.writerow([key, duct_type.get("name") if duct_type else "", "" if length is None else length, unit])
```

## When something is missing

| What you see | Meaning |
|---|---|
| No such property, member or parameter | Not recorded. It does not mean "none" |
| A node with only the member `GetTypeId` and no parameters | It is there only for its geometry; nothing else was read |
| `denied` with a `reason` | Left out by a rule, which the reason names |
| `error` | Revit gave an exception, named in `typeName`, instead of a value. Mostly the member does not apply to this object, such as `Width` of a round duct. It does not mean that a value exists |
| `truncated` | There was more, and it was cut short |
| `denied` with the reason `redacted` | Removed on purpose. Whether there was a value is not known |
| A node with `stub: true` | Only its class, category and name, because another node refers to it |
| No such node | See `scope` and `coverage`: the capture may not have read every element |

## Units

**The rule.** A double is in Revit's internal units, whatever the project shows. They are built from the foot, kilogram,
second, ampere, kelvin and radian. Only the length is not SI, so a quantity with length to the power *n* is multiplied by
0.3048 to the power *n* to get SI. A pressure is kg/(ft·s²), so *n* is -1.

| Quantity | Internal unit | Multiply by, to get SI |
|---|---|---|
| Length, also text size and other sizes on paper | ft | 0.3048 m |
| Area | ft² | 0.09290304 m² |
| Volume | ft³ | 0.028316846592 m³ |
| Angle | rad | 1 rad (57.29578 for degrees) |
| Slope; percentage, such as a reflectance or humidity | rise/run; fraction | 1 (100 for percent) |
| Temperature | K | 1 K (subtract 273.15 for °C) |
| Velocity | ft/s | 0.3048 m/s |
| Air flow | ft³/s | 0.028316846592 m³/s |
| Air flow per area | ft/s | 0.3048 m³/(s·m²) |
| Pressure, stress, modulus of elasticity | kg/(ft·s²) | 3.280839895 Pa |
| Pressure drop per length | kg/(ft²·s²) | 10.763910417 Pa/m |
| Power, heat gain, apparent power | kg·ft²/s³ | 0.09290304 W or VA |
| Power per area | kg/s³ | 1 W/m² |
| Voltage (parameters) | kg·ft²/(s³·A) | 0.09290304 V |
| Mass density | kg/ft³ | 35.314666721 kg/m³ |
| Unit weight | kg/(ft²·s²) | 10.763910417 N/m³ |
| Heat transfer coefficient | kg/(s³·K) | 1 W/(m²·K) |
| Thermal resistance | s³·K/kg | 1 m²·K/W |
| Thermal mass per area | kg/(s²·K) | 1 J/(m²·K) |
| Thermal conductivity | kg·ft/(s³·K) | 0.3048 W/(m·K) |
| Specific heat | ft²/(s²·K) | 0.09290304 J/(kg·K) |
| Thermal expansion | 1/K | 1 1/K |
| Viscosity | kg/(ft·s) | 3.280839895 Pa·s |
| Permeability | s/ft | 3.280839895 kg/(Pa·s·m²) |
| Electrical resistivity | kg·ft³/(s³·A²) | 0.028316846592 ohm·m |

For example, a lighting load of 320.97 is 29.82 W. Every factor was checked against a real capture of every element, by
comparing each number with the text Revit showed for it. **Not verified,** because that file has only zeros or nothing
for them: illuminance, luminous flux and intensity, current, frequency, force, moment, mass, section properties and heat
of vaporization. The rule should hold where only the units above are involved.

**Which quantity a number is.** A parameter that stores a double has a `spec`, such as
`autodesk.spec.aec:length-2.0.0`. Leave off the version at the end, take the quantity from the rest, and use the table.

**A parameter without `spec`: not recorded.** It does not mean that the number has no unit. Files made before `spec` was
added have none, and for some parameters Revit names none. What helps then:

1. The name: a `builtIn` key is a name of `BuiltInParameter`.
2. `display`, if it is there, ends in a unit. That is the unit Revit showed, not the unit of the double, and it depends on
   the project and the language. Use it to recognize the quantity, not as the value.
3. The same parameter in a newer capture, or its node of class `SharedParameterElement` or `ParameterElement` in a capture
   of every element, where `GetDefinition` has `GetDataType`, the spec id.

**Doubles in `members` never have a spec,** because the Revit API does not tell it. Look up the property in the API
documentation. Most are in internal units, but not all:

- In the members of an object that also has `GetUnitTypeId`, that id names the unit, as for `Accuracy` in unit formats and
  for distances in appearance assets.
- A few are in the unit the API documents: `VoltageType.ActualValue` is in volts, while the same voltage as a parameter is
  internal, and `SiteLocation.TimeZone` is in hours.
- Counts, factors and ratios have no unit.

The node `Document:Units` gives the unit the project shows for each spec id.

## The document, its parameters and its worksets

These nodes are not elements ([FORMAT.md](FORMAT.md#the-document-and-its-worksets)):

- **Which categories a parameter belongs to:** `ParameterBindings` of the node `Document`, by the UniqueId of the
  parameter. The class of the value says whether it is a parameter of instances or of types.
- **The workset of an element:** take `IntegerValue` of its member `WorksetId`, and look for the node of class
  `Autodesk.Revit.DB.Workset` whose member `Id` has the same. None means a workset that Revit made itself.
- **The warnings of Revit:** `GetWarnings` of the node `Document`, if `scope.revitWarnings` is true.

An object that also lists things, such as a `FluidType` with its temperatures, has them in the member `#items`.

## Views, levels and rooms

Settings that Revit gives for one category or one view at a time are maps
([FORMAT.md](FORMAT.md#settings-that-revit-gives-for-one-thing-at-a-time)). **What is not in a map has the default.** A member that
is absent was not recorded or does not apply.

- **Is a category hidden in a view:** look for its key in `GetCategoryHidden` of the view.
- **How a filter changes a view:** `GetOrderedFilters` gives the order. Then look for each in `GetFilterOverrides`,
  `GetFilterVisibility` and `GetIsFilterEnabled`.
- **How a grid is drawn in a view:** look for the view in the maps of the grid, not of the view.
- **What bounds a room:** `GetBoundarySegments` of the room. `LinkElementId` is a text for an element of the linked model, which is not in this file.
- **What an add-in stored:** `GetEntity` of the element.
- **What a view shows, and the cells of a schedule:** `#elementsInView` and `GetCellText`, only if `scope` says that they were asked for.

If a view has a template, the template decides about some of its settings. Look at `ViewTemplateId` and at the node it names.

## Shapes

The quickest answer to "where is it" is the member `BoundingBox` of an element: `Min` and `Max` in feet along the axes of
the model, or `null` if Revit has none (FORMAT.md, "`BoundingBox`").

A node's `geometry` has a `box` in model coordinates and a list of `shapes`. Each names an entry of the top-level
`geometry` and has the `placement` that puts it in the model. The entry has a `summary` (volume, area, counts)
and the exact solids. `scope.geometry` says how much is there: `none`, `summary` or `full`.

With `full`, `scope.rebuildTested` says whether the exact solids were tested, in both versions. Absent, as in
every file made before it: each brep was rebuilt from its record at capture, and one that did not rebuild to the
original has triangles in `fallback`, to use in place of its faces. `false`: none was rebuilt, so a brep without
`fallback` is untested and may not rebuild; be ready for that, as there are no triangles to fall back on
(FORMAT.md, "`scope`").

An entry of `geometry` holds:

| Property | What is in it |
|---|---|
| `summary` | Volume, surface area, the box, the centroid and counts, in internal units. Without it the shape was not measured |
| `solids` | The exact B-reps. Each has `edges`, each with its `curve`, and `faces`, each with its `surface`, its `loops` of co-edges (an edge's `edgeId` and whether it is `reversed`) and sometimes a `mesh` |
| `meshes` | Geometry that Revit holds only as triangles: `vertices` and `triangles` |
| `primitives` | What bounds nothing: free curves, points and polylines |

A `curve`, a `surface` and each of `primitives` is a primitive: a `type`, the name of its Revit class such as
`Autodesk.Revit.DB.Line`, and `members`, which are read as those of a node, with `members(raw["members"],
raw["type"])`. Here, the volume of each shape of each duct:

```python
shapes = capture.get("geometry", {})
for key, duct in ducts.items():
    for placed in duct.get("geometry", {}).get("shapes", []):
        summary = shapes.get(placed["shape"], {}).get("summary")
        print(key, "shape volume", "not recorded" if summary is None else f"{summary['volume']:.3f} ft3")
```

**To skip shapes,** or classes, open only the other parts of a package:
`read_package("model.project.zip", classes=["Autodesk.Revit.DB.Mechanical.Duct"], shapes=False)`. The names of the
classes are in the manifest.

In a file that is not a package, do not look at the top-level `geometry`. A JSON library still loads it: a version 1 capture of
299 MB indented (7 MB zipped) took Python 3 to 5 seconds, with 0.9 GB of memory from the zipped file and 1.2 GB from the
indented one. To avoid that, read the file a line at a time: each line of a table is one node, and `json.loads("{" +
line.rstrip(",\n") + "}")` parses it; the line `"Autodesk.Revit.DB.Wall":{` before it names its table.
`declarations` comes before `geometry` and `tables`. Or make a smaller file first.
Without `srvt`, capture again in Revit with shapes "None".

```
srvt convert model.project.zip -o small.project.zip --geometry none
srvt convert model.project.zip -o readable.project.json --layout indented
```

The second command makes a file for a text editor. `srvt` is in this repository; see the [README](../README.md).

## A fetched slice

`srvt fetch` writes some nodes and what they depend on as a capture of its own, read like any other. The full nodes
are the keys in `scope.selection.uniqueIds`; every other node is a stub, which has a class, category and name only.
The last entry of `warnings` that begins `fetched:` says it is a slice and of what. `coverage` counts the document the
slice was fetched from, not the slice. [FORMAT.md](FORMAT.md#a-fetched-slice) has the rest.

## Version 1

A version 1 file has no `declarations` and no `tables`: every node is in `nodes`, with its `class`. It writes every
value as an object with a `kind` and every parameter as an object, and is indented when it is not zipped. The four
steps read it unchanged. `srvt upgrade old.project.json -o
new.project.json` writes it as version 2; nothing in it changes but the way it is written.

## What you cannot do from the file alone

- **Draw or measure exact shapes without a geometry kernel.** Solids are surfaces and trimmed edges, not triangles.
  Boxes, volumes and areas are in the file as numbers. Only a few shapes have triangles.
- **Get what the capture did not record.** `coverage.notCaptured` lists known losses, such as the elements that are hidden in a view,
  and names the members that were skipped because they need an argument.
- **Calculate what Revit calculates,** such as joins, schedules as Revit prints them or the flow in a system.
- **Turn it back into a Revit model.** That needs Revit.
- **Check it fully.** The schema checks the structure. `srvt validate` also checks that references and hashes are right,
  that values fit their declarations and that a shape's counts fit its solids; Revit's measures, such as volume, it
  cannot check ([FORMAT.md](FORMAT.md#what-validate-checks)).
