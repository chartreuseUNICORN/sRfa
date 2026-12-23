# Redacting a project capture

A project capture records the client, the author, the address and the survey coordinates of the
project it came from. `srvt redact` writes a copy without those known fields, without Revit:

```
srvt redact tower.project.json -o tower.redacted.json
srvt redact tower.project.json -o tower.redacted.json --only client,person
```

The library call is `CaptureRedactor.Redact(capture, policy, categories)` in `sRvt.Model`. It returns
a redacted copy and leaves its argument alone. An overload also gives the number of fields removed in each
category, without any text of the capture.

In Revit, **Capture Document** offers the same for a project, with the categories as check boxes. It
removes them in memory, before anything is written. The suggested file name is then always `redacted`, because
the model's name can hold the client's. The report leaves out the path, and an error or a refusal leaves out
its details, because they can quote the model. The save dialog still opens in the model's folder. A family
file has no redaction.

**This is not anonymization.** It removes known fields. Read "What is not covered" before you send a
redacted file to anyone.

## What is covered

The rules are data: `source/sRvt.Model/Redaction/RedactionPolicy.json`. Each category covers the
reflected member, the built-in parameter that repeats it, and that parameter's display string.

| Category | Fields |
|---|---|
| `client` | Project information: client name |
| `person` | Project information: author. The names of worksets, which are often called after a person, also in the parameter `ELEM_PARTITION_PARAM` of each element. The text of a warning of Revit, which can quote any name. The texts in the cells of schedules and panel schedules. What add-ins stored in elements: every field of an entity, with its name, because nothing says what an add-in put there. `EDITED_BY`. Sheet approved, checked, designed and drawn by. Revision issued by and issued to. The creator of a markup. The user in the name of a default 3D view, `{3D - ada}` |
| `organization` | Project information: organization name and description. The IFC organization. The vendor id of the schemas that add-ins store their data under |
| `project` | Project information: name, building name, number, issue date, status. Sheet issue date. The IFC project, building and site GUIDs |
| `location` | Project information: address, postal code. Everything on `SiteLocation` that places it (latitude, longitude, place name, coordinate system, time zone, weather station, elevation), and its name. The same position on `SunAndShadowSettings` (latitude, longitude, time zone, location name). The name and transforms of each `ProjectLocation`. The positions, bounding boxes, coordinate parameters and geometry of the base points and the internal origin. The offset of a point cloud type. The values of spot elevations and spot coordinates, the structural elevations at survey height, the location parameter of an energy analysis, and the weather file of a systems analysis |
| `path` | The capture's `source`. The name and title of the document, which repeat it, and the id made when the document was created. The file name of a linked Revit model, CAD file, image, point cloud or topography link: the name of the type and of its instances, and the parameters that repeat it. The category of an imported or linked drawing. Where a cloud or server model is (server, region, and the ids of the project, folder, model and version), and the reference information, display path and version of an external resource. The background image of a view and of a rendering. The folder of the energy and systems analysis reports, whatever it looks like, and the workflow file. The layer mapping, pattern, line type and seed files of the DWG, DXF and DGN export settings, and the file name of the PDF ones. A layer mapping goes also when it is only the name of a standard, such as AIA. Absolute paths, as described below |

A member rule also applies when its type is met as an object nested inside another element.

### Absolute paths

A text is removed whole when it contains a drive path (`C:\...`), a network share (`\\server\share`),
a path from the root of a drive (`\Users\...`), `/home/...` or `/Users/...`, a path that starts with an
environment variable (`%APPDATA%\...`), or an address with a scheme other than `http`, `https` or `ftp`
(`RSN://`, `BIM 360://`, `file://`). Other Unix paths (`/mnt/...`, `~/...`, `./home/...`), a drive
without a slash (`D:Jobs`) and `%ProgramFiles(x86)%` are not recognized.

This is checked in string values, display strings, node names, `source`, warnings, and the `reason`,
`typeName`, type id and enum text of a value, in elements and in curves and surfaces. It is also checked
in the type names of `types`, in the areas and reasons of `coverage`, and in `scope`. It is **not** checked in other
dictionary keys, parameter keys, class names or category names, also where `types` repeats them.

### The scope and the keys of categories

`scope` should hold only ids, classes and categories, but nothing stops a caller from putting something else
there. An entry of `views` or `uniqueIds` that is a removed value becomes `redacted`.

A category without a built-in name has its own name in its node key (`Category:/Tower.dwg`), and an imported
drawing makes a category called after its file. A removed file name or `value` sweep is replaced in those keys
by `redacted`, `redacted#2` and so on, and every reference to them follows.

Such a category is judged by its key alone, because the default scope captures neither the import nor its type. Revit
and its API let a user add subcategories only, so a category with neither a built-in name nor a parent is taken
for a drawing's, whatever its name ends with. Its name goes from the key, the node, its styles and every reference. This rests
on the API documentation, not on a test with every file format.

The layers below it are subcategories. They **keep their names**, like other categories: `A-WALL` says nothing,
but a layer called `Contoso lobby` stays. The exception is a layer that AutoCAD names after another drawing
(`Survey|Walls`, or `Survey$0$Walls` once bound), whose name is removed whole.

A drawing without an extension goes like a `value` sweep, so a view with the same name loses it too. The
exception is a drawing called like a built-in category in the file, such as `Walls`: its name goes from its own
category and styles only. The node of a built-in category always keeps its name. When a client
has the same name, the category's recorded `Name` member is still redacted.

### The user in the name of a view

In a workshared model the default 3D view of each user is called `{3D - ada}`. Under `person` it becomes
`{3D - redacted}` in every text and in the keys of maps, and the user's name goes like a `value` sweep. The form is what users see in Revit
in English; the API documentation does not give it, so other languages are unverified. A view that a user renamed keeps its name.

### The texts for links

A capture writes a reference to a link, or to an element in a linked file, as a text:
`(7)Tower.rvt : 2 : location X <RevitLinkInstance>`. When a whole string has this form, the name in it is judged as
if it were a text of its own:

- It goes when it is a removed `value`, or a removed file name, also without its extension. What an instance adds after
  the file name (` : 2 : location X`) does not hide it.
- It goes when a rule removes the name of elements of the class in the text, also when the element is not in the
  capture. The rules are `nodeName`, and for a class without one, `member` `Name`.

The whole text then goes, with the id and the class. The user in the name of a view goes as described above, and the
rest of that text stays. This holds in values, display strings, node names, `views` and `uniqueIds` of the scope, the keys
of maps, and a warning that is nothing but such a text. The name of a file goes from the other elements as well, as the
name of a node does. A name that only contains a removed text stays, and so does an ordinary text such as "Structural"
when a link is called `Structural.rvt`.

### Geometry

Shapes, boxes and placements are kept, except those of the base points and the internal origin. They are in the model's own
coordinates. What ties those to a place on earth (the base points, the transforms of each
`ProjectLocation`, the site) is removed by `location`, and a base point's box would repeat the position
removed from its members. So the box of its geometry goes, and so does its member `BoundingBox`. See "What is not covered" for models drawn at real coordinates.

When the geometry of one of these points is removed, only the shapes that the remaining elements use stay in the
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

A node name that a rule removes goes from the other fields of the same node where it is the whole text, also
without a `sweep`: a site repeats its name in a parameter that every element has.

The sweep can remove an unrelated value that happens to be equal: with a client called Autodesk, a
material whose manufacturer is "Autodesk" loses its manufacturer.

## How it shows

- A parameter's `spec` stays if it has the form of an id, and is removed if it is any other text.
- A value becomes `{ "kind": "denied", "reason": "redacted" }`, and the parameter's `display` is
  removed. A reader can tell it from a blank.
- `source` and node names, which are plain strings, become `redacted`.
- A removed name identifies nothing. While the warnings say that a file was redacted, an object called `redacted`, a layer or
  a style below such a category, and the document itself have no logical key. They match nothing by
  themselves, and the result gives the redaction as the reason. An object that still has its name, and finds no match in a
  redacted file, is told how many of its class lost theirs.
- A remap table from an earlier run is not used for a category key with a mark in it, because each redaction
  numbers the marks anew: `Category:/redacted` can be another drawing next time. Map it again by hand.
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
uses it only for the geometry of the base points and the internal origin, which then looks as if none was captured.

## What is not covered

- **Free text.** Descriptions, comments, notes and keywords can hold anything, and a longer text that
  mentions the client is left as it is.
- **Names.** Materials, types, views, sheets, levels, filters, phases and categories keep
  their names. "Contoso lobby wall" stays.
- **Heights.** A level keeps its elevation and its project elevation. Their difference can give the height of
  the survey point.
- **Revisions and markups.** Dates, descriptions, notes and history stay. Only the people are removed.
- **Web addresses,** such as the URL of a type or a material.
- **Custom parameters.** The firm's own shared and project parameters, also those of a title block, are not
  known to the policy. A "Project Manager" parameter stays unless its value equals a swept one. A parameter's own name stays.
- **People, dates and places that are not swept.** The name of whoever drew a sheet is removed from
  that parameter, and stays in a comment that repeats it. See the table above.
- **Other spellings.** An address typed on one line instead of two, or an accent stored as a separate
  character, is a different text.
- **Other files.** Keynote and assembly code tables, RPC and photometric files, coordination models, fabrication items and
  material textures lose their absolute paths, but a bare file name stays.
- **Sun angles.** An altitude and azimuth with a date and time still narrow down where the project is.
- **The reason a value is missing.** `reason` and `typeName` are checked for absolute paths only.
- **Dictionary keys,** including asset property names, except the keys of categories, the users in view names and the texts for links described above.
- **What a linked file calls its own.** The client or author of a linked file is not known here. An element of it that is
  named after them keeps that name in the text for it, unless the class is one that loses its name.
- **Which add-ins stored data.** The GUID and the name of a schema stay, and so does which elements hold its
  data. Only what the add-in stored, and its vendor id, are removed.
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

### Members that can hold such data and stay

A capture can record these, they can hold a position, a date, a file name or a GUID, and no rule names them. An
absolute path in one is still removed.

- **Positions in the coordinates of the model or of a view, as in the boxes and shapes:** `AnalyticalElement.GetCurve`,
  `AnalyticalElement.GetTransform`, `AnnotationSymbol.GetLeaders`, `AssemblyInstance.Location`,
  `BoundaryConditions.GetCurve`, `BoundaryConditions.GetLoops`, `Curve.GetEndPoint`,
  `DatumPlane.GetCurvesInView`, `DatumPlane.GetLeader`,
  `ElectricalSystem.GetCircuitPath`, `Element.BoundingBox`, `Element.Location`, `ExtrusionRoof.GetProfile`,
  `FaceSplitter.GetBoundaries`, `FamilyInstance.GetSpatialElementCalculationPoint`,
  `FamilyInstance.GetSpatialElementFromToCalculationPoints`, `FamilyInstance.Location`,
  `FamilyPointPlacementReference.Location`, `FilledRegion.GetBoundaries`, `FootPrintRoof.GetProfiles`,
  `Group.Location`, `Instance.GetTransform`, `MEPAnalyticalNode.Location`, `ModelText.Location`,
  `Mullion.LocationCurve`, `PathOfTravel.GetCurves`, `PathOfTravel.GetWaypoints`, `PathOfTravel.PathEnd`,
  `PathOfTravel.PathMidpoint`, `PathOfTravel.PathStart`,
  `PointOnEdge.LocationOnCurve`, `Railing.GetPath`, `RebarCurvesData.GetDistributionPath`,
  `ReferencePlane.GetPlane`, `RevisionCloud.GetSketchCurves`, `SketchPlane.GetPlane`,
  `SpatialElement.GetBoundarySegments`, `SpatialElement.Location`, `SpatialElementTag.Location`, `StairsLanding.GetFootprintBoundary`,
  `StairsLanding.GetStairsPath`, `StairsRun.GetFootprintBoundary`, `StairsRun.GetStairsPath`,
  `StructuralConnectionHandler.GetInputPoints`, `StructuralConnectionHandler.GetOrigin`, `Sweep.Path3d`, `SweptBlend.SelectedPath`, `TextNote.GetLeaders`,
  `TopographySurface.GetPoints`, `View3D.GetSavedOrientation`,
  `ViewCropRegionShapeManager.GetCropShape`.
- **Heights and dates:** `Level.ProjectElevation`, `Revision.RevisionDate`,
  `SunAndShadowSettings.StartDateAndTime`, `SunAndShadowSettings.EndDateAndTime`,
  `ViewSystemsAnalysisReport.AnalysisDateAndTime`.
- **File names that are not absolute paths:** `AssetProperties.Get`, `CoordinationModelLinkData.DisplayPath`,
  `CoordinationModelLinkData.SourcePath`, `FabricationPartType.ItemPath`,
  `PhotometricWebLightDistribution.PhotometricWebFile`.
- **GUIDs and names that can tell whose shared parameters, add-ins or products were used:**
  `Element.GetEntitySchemaGuids`, `FabricationPart.PartGuid`, `FabricationPart.Vendor`,
  `FabricationPart.VendorCode`, `MEPCalculationServerInfo.ServerName`, `Parameter.GUID`,
  `Rebar.FreeFormAlignedServerGuid`, `Rebar.FreeFormSurfaceServerGuid`,
  `RebarFreeFormAccessor.GetServerGUID`, `Schema.GUID`, `Schema.SchemaName`, `SharedParameterElement.GuidValue`,
  `StructuralConnectionHandlerType.ConnectionGuid`,
  `StructuralConnectionMatchType.GUID`, `StructuralConnectionTypeInfoData.ConnectionTypeGuid`.
- **Names and texts that a user can type:** `HVACLoadBuildingType.BuildingTypeName`,
  `KeyBasedTreeEntryTable.GetKeyBasedTreeEntries`, `ScheduleField.GetName`, `ScheduleFilter.GetStringValue`.

`RecordedMembersTests` keeps this list complete as far as the documentation of the Revit API allows. It takes
every method that the scope manifests and the descriptors name, and the properties whose name or description
speaks of a path, a file, a GUID, a person or a place, in the oldest and the newest supported release. Each needs a
rule, a place in this list, or a line in the test that says it holds nothing of the kind. The documentation does not give
the type of a property, so one whose name and description say nothing is not found. Names and texts (`Name`,
`Text`, `Comments`) are the free text and the names described above.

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
| `"text": "drawingCategory"` | the name of a category made by an imported or linked drawing |
| `"text": "userView"` | the user in `{3D - user}`, in any string |

Loading fails on an unknown category, action, property or version, and on two rules with the same
selector. `"sweep": "value"` or `"fileName"` is optional on every selector but `text` and `nodeGeometry`. A caller with its own fields can pass `RedactionPolicy.Parse(json)`.

Add the slot to `RedactionTests` with the rule: a test removes each rule in turn and expects a planted
value to survive. A rule goes by the type of the object at run time, so each type that inherits a member needs its
own.
