# Geometry capture and rebuild

_Implements steps 5–7 of [PROJECT-CAPTURE-PLAN.md](PROJECT-CAPTURE-PLAN.md) (instances, Layer 1,
Layer 2) and chain C4 of [RECONSTRUCTION-PLAN.md](RECONSTRUCTION-PLAN.md), ahead of step 4, because
[issue #13](https://github.com/chartreuseUNICORN/sRfa/issues/13) needs recorded geometry. Written
2026-12-18. Where this file and those two differ, this file wins for geometry._

## What a consumer gets

1. A capture whose instances say **what shape** they have, **where** it is, and whether either changed.
2. A library, `sRvt.Geometry`, that turns recorded geometry back into Revit solids, with no source
   model open.

## Principle: generic and procedural

_Added 2026-12-18 on the user's direction: "geometry extraction needs to be generic and procedural,
not conditional and explicit." It overrides anything below that says otherwise._

One procedure handles every element and every geometry type. There is no list of supported element
classes, and no branch per curve or surface type, in either direction.

1. **Any element.** Extraction starts from `Element.get_Geometry(options)` for whatever element it is
   given. It never asks whether the element is a family instance, a wall or a duct. The only structure
   it follows is the geometry's own: element, instance (a transform around more geometry), solid, mesh,
   curve, point. This drops the earlier "system families are out of scope" bound.
2. **Any primitive.** A curve or surface is recorded as a `PrimitiveDef`: its runtime type name and a
   map of its readable members, read by reflection with the same walker and policy the project capture
   uses. A type nobody has thought of yet is captured the same way as a line.
3. **Any rebuild.** A primitive is recreated by finding the public factories and constructors that
   return its type and binding their arguments from the recorded members by name and type. What
   reflection cannot infer (an argument called `startAngle` that is stored as the first end parameter)
   is an entry in a small data catalog, not a code branch. The recreated object then goes to the calls
   that already accept any `Surface` and any `Curve`.
4. **Any failure** falls back the same way for every type: tessellated points or triangles, plus a
   problem text.

The topology (faces, loops, co-edges, edges) stays typed, because it is the same for every solid.

**Placement** follows from the same rule. Geometry under an instance node uses that node's transform.
Geometry with no instance node is stored relative to its bounding-box minimum, with a translation as
its placement, so moving a wall is also seen as a move. A rotated wall reads as a shape change.

Because subtracting an offset can move a value across a rounding boundary, a hash that differs is
confirmed by a numeric comparison of the two shapes (1e-7) before it is called a shape change.

## Data model (`sRvt.Model`, Revit-free)

Topology is typed, because it is the same for every solid. Curves and surfaces are not: each is its
runtime type name and the members reflection read. Lengths are in internal units (feet), angles in
radians.

| Type | Carries |
|---|---|
| `PrimitiveDef` | `Type` (runtime type name) and `Members` (name to `ValueNode`), for every curve and every surface. Replaces the typed `CurveDef` and `SurfaceDef` of the first G1 commit. |
| `EdgeDef`, `CoEdgeDef`, `LoopDef`, `FaceDef` | as in the project plan. A face whose surface cannot be read carries its triangles. |
| `BRepDef` | `Kind` (`Solid`, `OpenShell`), `IsVoid` for a solid turned inside out, edges, faces, an optional `BuildOrder`, and an optional `Fallback` mesh |
| `MeshDef` | vertices and triangle indices |
| `TransformDef` | origin, basis X/Y/Z, scale |
| `GeometryBlob` | `Summary`, `Solids` (a list, because one type often has several), `Meshes`, `Sat`. `Solids` replaces the `Brep` placeholder, which nothing ever wrote. |
| `NodeGeometry` (on `Node`) | a list of placed shapes (`Shape` blob key, `Placement`, `PlacementHash`, face materials) and one `Box` in model coordinates |

## Hashes

`Shape` is a sha256 over the canonical B-rep with every number rounded to 1e-9, with negative zero
normalised. The stored numbers keep full precision. `PlacementHash` is the same over the transform.

| `Shape` | `PlacementHash` | Meaning |
|---|---|---|
| same | same | unchanged |
| same | different | moved |
| different | either | shape changed |

The `Fallback` mesh and the summary are not hashed, because triangulation is not a stable identity.
Nor is `IsVoid`, because the faces and edges of a void already run the other way.

**Order.** Revit's face and edge order is not a contract. Each face gets a key from its full rounded
content (surface, then loops with their curves). Faces sort by that key, loops rotate to their
lowest co-edge, and edges are numbered by first use. Faces can tie only if they are identical, so
the order of a tie cannot matter. This replaces the weaker key that tied 190 times in spike 3.

**Build order.** Revit approximates the area of a planar face with curved edges, and the result
depends on the order faces are added to `BRepBuilder`. Where the canonical order does not
build, or misses the original's volume or area, the original's own order is tried, and `BuildOrder`
records it when used. That is not reported as a problem, because the recorded form then has the
original's size. If neither order has it, the first one close enough is used and reported.
It is not hashed, so two captures of one shape can store different build orders.

## Reading (`sRvt.Geometry`, Revit-facing, packable)

- Every `GeometryInstance` contributes its symbol geometry and its transform. Reading it through the
  element matters, because instance parameters can give two instances of one type different shapes.
  Equal shapes share a blob.
- Open shells are read as `OpenShell`.
- **A B-rep is test-rebuilt at capture time when the capture asks for it** (`ScopeManifest.TestRebuild`,
  `GeometryReadOptions.TestRebuild`, the dialog's "Test that each shape can be rebuilt"). It is off by default
  since December 2026, because it reads every solid twice; `scope.rebuildTested` is then `false`, and only a
  B-rep that the read itself showed incomplete gets a `Fallback` (see `docs/FORMAT.md`, `scope`). A family
  capture always tests. When the test runs: a volume or area that differs by more than 1e-6
  relative is always reported, as a warning that names the element and both differences. It does not
  decide which form is used, because Revit's own numbers are approximate for solids with curved edges.
  The distance decides: points inside the faces and along the edges of each solid, measured to the
  nearest face or edge of the other. It cannot tell a solid from its inverse, so a rebuild whose volume
  has the other sign is never used.
- A `Fallback` mesh is recorded only where it will be used: the B-rep does not build, or it builds
  with another size and is more than 1e-5 ft (3 micrometres) from its original. So a capture never
  claims to be rebuildable when it is not, unless its `scope.rebuildTested` says that nothing was tested.

## In the project capture (`sRvt.Capture.Project`)

- After the manifest's roots, every element that is not a type is read, whatever its class or
  category. That includes view-specific ones such as detail lines and filled regions.
- An element that already has a node gets its geometry there. Any other gets a node with class,
  category, name, geometry and one member, `GetTypeId`, the `ref` to its type. It is not a stub, and
  it is not walked: its parameters and other members are step 5 of the project plan.
- A type or face material that no root yields gets a stub, so every `ref` resolves.
- What the reader reports becomes the warning `node <UniqueId>: geometry: <problem>`. An element that
  throws is named the same way and the next one is read.
- `"geometry"` in the scope manifest is `"none"`, `"summary"` or `"full"`; `false` and `true` still mean
  the first and the last. The default is full, also for a manifest that does not mention it. A summary
  keeps boxes, placements, sizes and hashes and leaves out the shapes and the materials of single faces. Revit still has to compute them.
- **Size.** Measured on a synthetic capture: the earlier Snowdon Towers capture (11.7 MB), 2737
  added nodes (4.9 MB) and 97.9 MB of recorded shapes, repeated from 16 real ones. Not yet measured on a real capture;
  the live check reports it.

  | | MB |
  |---|---|
  | as written (indented) | 127.4 |
  | without indentation | 43.5 |
  | indented, gzip | 5.7 |
  | without indentation, gzip | 3.9 |

## In the family capture (`sRvt.Capture`)

- Every element in `Elements` is read the same way, with the same reader and options. The shapes are in
  `FamilyReference.Geometry` and the placements in `ElementSnapshot.Geometry`, as in a project capture.
  Both are additions: a file without them still reads, and rewrites to the same bytes. No table means
  that geometry was not read; an empty one, that no element has any.
- It is the geometry of the family type that is current at capture. A warning names the type.
- A form is recorded whether or not it is visible. A void is a solid turned inside out: its volume is
  negative, its `BRepDef` has `IsVoid`, and `BRepBuilder` builds it as a void. Nothing else is built as
  one, so a solid that does not build cannot come back as its own inverse. From triangles a void comes
  back as an ordinary solid, with a positive volume, and the rebuild's reason says so.
- A form that is joined to another, cut by a void, or the void that cuts, has no geometry. Revit gives the
  result to the `GeomCombination`, which is an element of the capture with the category `Geometry Combination`.
  Its `members` are the UniqueIds of those forms, so a form listed there is drawn by the combination.
  A change to one member shows as a shape change of the combination. A warning names a combination that
  has no geometry itself.
- Face materials are UniqueIds that nothing in the file resolves, as materials are not captured.
- The comparer adds the rows `Geometry Shape` and `Geometry Placement` to a matched element, by the same
  rules as for a project. They do not cover a change of face material only. Where a summary left the materials
  out, the row `Geometry Materials` says `NotCompared`, and the result counts as different.

## Rebuilding (`sRvt.Geometry`)

- `BRepDef` to a solid through `BRepBuilder`. If it has a `Fallback` mesh, that is used instead,
  through `TessellatedShapeBuilder`. So the JSON alone tells which route applies. The result always
  says which route was used and why.
- A blob plus placement to Revit geometry objects, for a viewer that never touches the model.
- Into a project: a `DirectShape` per instance. Into a family: a free-form element. The caller owns
  the transaction.

## Steps

- **G1.** Data model, canonical order, hashes, comparer, validator, tests. No Revit.
- **G2.** `sRvt.Geometry`: reader and rebuilder, plus a dev command that round-trips every solid
  through **JSON text**, not through live Revit objects.
  *Verify:* at least the spike's 98.7% rebuild and better than its 95.3% match; every solid that does not build, or lies more than 1e-5 ft from its original, has a fallback.
- **G3.** Geometry for every model element in the project capture, with its type `ref`. *Verify:* two captures are byte-identical;
  moving one instance changes only its placement (inside a rolled-back transaction).
  _Done 2026-12-18. `GeometryCaptureCheckCommand` passes on Snowdon Towers HVAC: 2,737 elements, 769 distinct
  shapes, 124.7 MB as written (4.5 MB zipped), about 84 s a capture._
- **G4.** Family form solids in `FamilyReference`, in the same `GeometryBlob` shape. This changes
  what a family capture contains, so the golden is recaptured on purpose.
  _Done 2026-12-18. The golden family: 6 solids, all rebuilt exactly; 570 kB instead of 196 (24 kB
  instead of 14 zipped), about 0.17 s a capture instead of 0.05.
  Geometry combinations were added the same day, as their members have no shape of their own._

## Bounds

- Edge direction is stored as Revit gives it. If Revit ever flips one, the shape reads as changed.
- Rounding cannot remove every false change: a value on a rounding boundary can fall either way.
