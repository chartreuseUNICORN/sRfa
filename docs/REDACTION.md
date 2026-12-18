# Redacting a project capture

A project capture records the client, the author, the address and the survey coordinates of the
project it came from. `srvt redact` writes a copy without those known fields, without Revit:

```
srvt redact tower.project.json -o tower.redacted.json
srvt redact tower.project.json -o tower.redacted.json --only client,person
```

The library call is `CaptureRedactor.Redact(capture, policy, categories)` in `sRvt.Model`. It returns
a redacted copy and leaves its argument alone.

**This is not anonymization.** It removes known fields. Read "What is not covered" before you send a
redacted file to anyone.

## What is covered

The rules are data: `source/sRvt.Model/Redaction/RedactionPolicy.json`. Each category covers the
reflected member, the built-in parameter that repeats it, and that parameter's display string.

| Category | Fields |
|---|---|
| `client` | Project information: client name |
| `person` | Project information: author. `EDITED_BY`. Sheet approved, checked, designed and drawn by. Revision issued by and issued to |
| `organization` | Project information: organization name and description |
| `project` | Project information: name, building name, number, issue date, status. Sheet issue date. The IFC project, building and site GUIDs |
| `location` | Project information: address, postal code. Everything on `SiteLocation` that places it (latitude, longitude, place name, coordinate system, time zone, weather station, elevation). The same position on `SunAndShadowSettings` (latitude, longitude, time zone, location name). The name and transforms of each `ProjectLocation`. The positions, coordinate parameters and geometry of the base points |
| `path` | The capture's `source`. The file name of a linked Revit model, CAD file, image, point cloud or topography link: the name of the type and of its instances, and the parameters that repeat it. Absolute paths, as described below |

A member rule also applies when its type is met as an object nested inside another element.

### Absolute paths

A text is removed whole when it contains a drive path (`C:\...`), a network share (`\\server\share`),
a path from the root of a drive (`\Users\...`), `/home/...` or `/Users/...`, a path that starts with an
environment variable (`%APPDATA%\...`), or an address with a scheme other than `http`, `https` or `ftp`
(`RSN://`, `BIM 360://`, `file://`). Other Unix paths (`/mnt/...`, `~/...`, `./home/...`), a drive
without a slash (`D:Jobs`) and `%ProgramFiles(x86)%` are not recognized.

This is checked in string values, display strings, node names, `source`, warnings, and the `reason`,
`typeName`, type id and enum text of a value, in elements and in curves and surfaces. It is also checked
in the type names of `types`, and in the areas and reasons of `coverage`. It is **not** checked in other
dictionary keys, parameter keys, class names or category names, also where `types` repeats them.

### Geometry

Shapes, boxes and placements are kept, except those of the base points. They are in the model's own
coordinates. What ties those to a place on earth (the base points, the transforms of each
`ProjectLocation`, the site) is removed by `location`, and a base point's box would repeat the position
removed from its members. See "What is not covered" for models drawn at real coordinates.

When the geometry of a base point is removed, only the shapes that the remaining elements use stay in the
file, whether an element uses them directly or through another shape. A shape that no element uses goes,
even if another unused shape names it.

Curves and surfaces hold whatever members Revit gives them, so they go through the same rules as
elements. No text is expected there. If one is removed, the shape gets a new key, because the key is a
hash of what the shape holds, and everything that names the shape follows. Shapes that differed only in
the removed text become one.

### The type table and the coverage

`types` lists the names the file uses, so a name that only a removed value used would say what that value
was. After everything else is removed, the table keeps only what the copy still uses, and the base types of
that. The counts in `coverage` stay: they say how many elements of each class the document has, and nothing
about any one of them.

### The same value somewhere else

A client name is often typed into other parameters too, so some rules also remove their value where it
is repeated. This is the rule's `sweep`:

| `sweep` | Rules | In other values, display strings and node names | In `source` and the warnings |
|---|---|---|---|
| `value` | Client name; author; `EDITED_BY`; organization name and description; project name, building name, number and address | Removed where it is the **whole** text, ignoring case, line endings and surrounding space | Cut out wherever it occurs |
| `fileName` | `source`; the file names under `path` | With its extension: removed from any text that contains it. Without: only on the node that has it | Cut out wherever it occurs, with or without its extension |
| none | Everything else: the sheet and revision people, dates, status, postal code, site and place names, coordinates, GUIDs | Stays | Stays |

In the graph, a value that is only **part** of a longer text is left there. With a client called
"Steel", removing every text that contains it would destroy the materials. Values under three
characters are not looked for in the graph.

`source` and the warnings are prose that nothing is rebuilt from, so there the value goes even from the
middle of a word or an API name. Values under three characters go as whole words.

A file name is looked for without each of its extensions too: `Tower.ifc.rvt`, `Tower.ifc` and `Tower`.
After the first extension this stops before a name of one or two characters, because the dot in
`St.Marys.rvt` belongs to the name. An image called `1.png` is not looked for inside `brick_1.png`.

The placeholders in `sweepIgnore` ("TBD", Revit's "Project Name") are never looked for elsewhere.

The sweep can remove an unrelated value that happens to be equal: with a client called Autodesk, a
material whose manufacturer is "Autodesk" loses its manufacturer.

## How it shows

- A value becomes `{ "kind": "denied", "reason": "redacted" }`, and the parameter's `display` is
  removed. A reader can tell it from a blank.
- `source` and node names, which are plain strings, become `redacted`.
- The last entry in `warnings` names the categories: `redacted: client, location`. A second run with
  other categories adds to that entry.

Only that last entry is written by the redaction. It is plain text, so any file can contain one like it.
An earlier entry never stops anything from being redacted. A category it names that was not asked for is
repeated only if redacting that category now would change nothing; otherwise the entry becomes
`redacted`. That shows that the covered fields hold nothing now, not who removed the values. It also means
that a true entry is dropped when the file is redacted again under a policy that covers more.

A blank field is marked like a filled one. The removed values, their lengths and their hashes are not
recorded. Redacting a file again with the same categories gives identical bytes.

A rule with the action `drop` removes the member, parameter or geometry instead. The checked-in policy
uses it only for the geometry of the base points, which then looks as if none was captured.

## What is not covered

- **Free text.** Descriptions, comments, notes and keywords can hold anything, and a longer text that
  mentions the client is left as it is.
- **Names.** Materials, types, views, sheets, levels, filters, phases, worksets and categories keep
  their names. "Contoso lobby wall" stays.
- **Custom parameters.** The firm's own shared and project parameters are not known to the policy. A
  "Project Manager" parameter stays unless its value equals a swept one. A parameter's own name stays.
- **People, dates and places that are not swept.** The name of whoever drew a sheet is removed from
  that parameter, and stays in a comment that repeats it. See the table above.
- **Other spellings.** An address typed on one line instead of two, or an accent stored as a separate
  character, is a different text.
- **Other files.** Keynote and assembly code tables, RPC and photometric files, coordination models and
  material textures lose their absolute paths, but a bare file name stays.
- **Sun angles.** An altitude and azimuth with a date and time still narrow down where the project is.
- **The reason a value is missing.** `reason` and `typeName` are checked for absolute paths only.
- **Dictionary keys,** including asset property names.
- **Relative paths,** such as `Contoso\Textures\oak.png`.
- **What kind of model it is.** The counts by class in `coverage` describe the whole document, also the
  elements that are not in the capture.
- **Geometry and other numbers.** The shape and size of a building can identify it. Coordinates are
  removed from the fields above only. Embedded ACIS data is not opened.
- **Models and drawings at real coordinates.** A model built far from its origin at survey coordinates, or
  an imported drawing that uses them, still has them in its boxes, placements and shapes.
- **Identity.** `UniqueId`s are kept because the graph is built from them, so anyone who has the
  original model can match the copy to it. Warnings name elements by `UniqueId` too. The
  capture time, the Revit version and the scope manifest hash are kept.

`srvt redact` refuses a file that does not pass `srvt validate`, and any schema version it does not
know, because such a file may hold values in places the policy does not cover. Anything in the file
that is not part of the schema is left out of the copy.

## Changing the policy

A rule has a `category`, an `action` (`replace` or `drop`) and exactly one selector:

| Selector | Matches |
|---|---|
| `"envelope": "source"` | the envelope field |
| `"class"` + `"member"` | a member of a node or nested object of that type (simple type name) |
| `"nodeName"` | the name of nodes of that class |
| `"nodeGeometry"` | the box, placements and materials of nodes of that class; `drop` only |
| `"parameterKind"` + `"parameterKey"` | a parameter on any node, including the `key#2` form of a repeated one |
| `"text": "absolutePath"` | any string containing an absolute path |

Loading fails on an unknown category, action, property or version, and on two rules with the same
selector. `"sweep": "value"` or `"fileName"` is optional on every selector but `text` and `nodeGeometry`. A caller with its own fields can pass `RedactionPolicy.Parse(json)`.

Add the slot to `RedactionTests` with the rule: a test removes each rule in turn and expects a planted
value to survive.
