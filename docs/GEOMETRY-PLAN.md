# Geometry capture and rebuild

_Implements steps 5–7 of [PROJECT-CAPTURE-PLAN.md](PROJECT-CAPTURE-PLAN.md) (instances, Layer 1,
Layer 2) and chain C4 of [RECONSTRUCTION-PLAN.md](RECONSTRUCTION-PLAN.md), ahead of step 4, because
[issue #13](https://github.com/chartreuseUNICORN/sRfa/issues/13) needs recorded geometry. Written
2026-12-18. Where this file and those two differ, this file wins for geometry._

## What a consumer gets

1. A capture whose instances say **what shape** they have, **where** it is, and whether either changed.
2. A library, `sRvt.Geometry`, that turns recorded geometry back into Revit solids, with no source
   model open.

## Data model (`sRvt.Model`, Revit-free)

Flat types with a `Kind` string and nullable slots, as PHASE-4 decided. Lengths are in internal
units (feet), angles in radians.

| Type | Carries |
|---|---|
| `CurveDef` | `Kind` (`Line`, `Arc`, `Ellipse`, `NurbSpline`, `HermiteSpline`, `CylindricalHelix`, `Unsupported`) and the numbers needed to recreate it. Hermite keeps points, tangents and parameters; it is never converted to NURBS on capture. `Unsupported` keeps its tessellated points. |
| `SurfaceDef` | `Kind` (`Plane`, `Cylindrical`, `Conical`, `Revolved`, `Ruled`, `Hermite`, `Nurbs`, `Unsupported`), frame, radius, half-angle, profile and rail curves |
| `EdgeDef`, `CoEdgeDef`, `LoopDef`, `FaceDef` | as in the project plan. A face of kind `Unsupported` carries its triangles. |
| `BRepDef` | `Kind` (`Solid`, `OpenShell`), edges, faces, and an optional `Fallback` mesh |
| `MeshDef` | vertices and triangle indices |
| `TransformDef` | origin, basis X/Y/Z, scale |
| `GeometryBlob` | `Summary`, `Solids` (a list, because one type often has several), `Meshes`, `Sat`. `Solids` replaces the `Brep` placeholder, which nothing ever wrote. |
| `NodeGeometry` (on `Node`) | `Shape` (blob key), `Placement`, `PlacementHash`, `Modified`, `Box` (model coordinates) |

## Hashes

`Shape` is a sha256 over the canonical B-rep with every number rounded to 1e-9, with negative zero
normalised. The stored numbers keep full precision. `PlacementHash` is the same over the transform.

| `Shape` | `PlacementHash` | Meaning |
|---|---|---|
| same | same | unchanged |
| same | different | moved |
| different | either | shape changed |

The `Fallback` mesh and the summary are not hashed, because triangulation is not a stable identity.

**Order.** Revit's face and edge order is not a contract. Each face gets a key from its full rounded
content (surface, then loops with their curves). Faces sort by that key, loops rotate to their
lowest co-edge, and edges are numbered by first use. Faces can tie only if they are identical, so
the order of a tie cannot matter. This replaces the weaker key that tied 190 times in spike 3.

## Reading (`sRvt.Geometry`, Revit-facing, packable)

- An instance's shape is its `GeometryInstance` **symbol geometry**, read through the instance, since
  instance parameters can give two instances of one type different shapes. Equal shapes share a blob.
- If joins or cuts modified the instance, its solids come back in model coordinates. They are moved
  into instance coordinates before hashing, so moving the instance is still only a move, and
  `Modified` is set.
- Open shells are read as `OpenShell`.
- **Every B-rep is test-rebuilt at capture time.** If the rebuild fails or misses volume or area by
  more than 1e-6 relative, the B-rep stays and a `Fallback` mesh is added, with a warning that names
  the element. So a capture never claims to be rebuildable when it is not, and a viewer can always
  draw it.

## Rebuilding (`sRvt.Geometry`)

- `BRepDef` to a solid through `BRepBuilder`. On failure, the fallback mesh through
  `TessellatedShapeBuilder`. The result always says which route was used and why.
- A blob plus placement to Revit geometry objects, for a viewer that never touches the model.
- Into a project: a `DirectShape` per instance. Into a family: a free-form element. The caller owns
  the transaction.

## Steps

- **G1.** Data model, canonical order, hashes, comparer, validator, tests. No Revit.
- **G2.** `sRvt.Geometry`: reader and rebuilder, plus a dev command that round-trips every solid
  through **JSON text**, not through live Revit objects.
  *Verify:* at least the spike's 98.7% rebuild and better than its 95.3% match; every miss has a fallback.
- **G3.** Instances and geometry in the project capture. *Verify:* two captures are byte-identical;
  moving one instance changes only its placement (inside a rolled-back transaction).
- **G4.** Family form solids in `FamilyReference`, in the same `GeometryBlob` shape. This changes
  what a family capture contains, so the golden is recaptured on purpose, in its own change.

## Bounds

- System families (walls, floors, ducts) are out of the first scope, as in the project plan.
- Edge direction is stored as Revit gives it. If Revit ever flips one, the shape reads as changed.
- Rounding cannot remove every false change: a value on a rounding boundary can fall either way.
