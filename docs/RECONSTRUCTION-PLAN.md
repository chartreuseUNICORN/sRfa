# Create From Serialized: rebuilding document components from a capture

**Status: design proposal (2026-12-17).** This document records the requirement and a general
design, so later steps capture what a rebuild will need. Since 2026-12-18 `source/sRvt.Compose` holds
the part that needs no Revit: the support table, the dependency order and the result (issue 21, steps
1 to 4), and `source/sRvt.Compose.Revit` carries it out in an open document. Levels passed its check in
Revit 2024 on 2026-12-18. Level types, text note types, line patterns and line styles were created in
Revit 2024 on 2026-12-25; [DEVLOOP.md](DEVLOOP.md) says how to run the check.

The **Create From Serialized** button uses it in a project since 2026-12-25: `ComposeCatalog` lists what can be created by class,
with a search, and `ComposePickerDialog` shows it as a tree. The button has not been run in Revit. Kinds that Compose has a support
row for but no way to make, which are views and view templates, have a `NoRoute` reason there and are not offered. They are the
next step.

## The requirement

"Create From Serialized" must rebuild document components from a serialized reference, for any
document type. It should find construction methods and their arguments **by reflection**, rather
than through hand-written code for each element class. It must also handle components that depend on
other components. Two examples:

- **Geometry**, which is built through a chain: B-rep data, then `BRepBuilder`, then a solid, then
  the element that holds the solid.
- **A view template**, which comes with graphic overrides. Those overrides refer to filters, so the
  filters must exist before the template can be configured.

## The idea in one paragraph

A capture is already a graph of nodes joined by `ref`s. A rebuild walks that graph in dependency
order. For each node it asks a **construction catalog** how to bring an object of that class into
existence. It then applies the captured members through the setters that mirror the getters the
capture read. Reflection proposes the construction methods and the getter–setter pairs. A small
reviewed catalog settles the cases reflection can't decide. The proof is a round trip: capture A,
rebuild A into an empty document, capture that document as B, and diff A against B. Whatever the
diff still shows is the honest coverage report.

## Five parts

### 1. The dependency graph

- Every `ref` in a node is an edge. That covers node to node, and node to value to node, such as a
  rule inside a filter that refers to a parameter. Built-in refs (`BuiltInCategory.X`,
  `BuiltInParameter.X`) always exist, so they are leaves.
- A topological order gives the creation order. A filter comes before the template that overrides
  it, a material before the elements that use it, and a type before its instances.
- **Cycles are normal**, for example a view and its template, or a family and its types. They are
  broken with **two phases**:
  1. *Create* makes the object with only the arguments its constructor needs.
  2. *Configure* sets the remaining members once everything they point to exists.

  So edges are classed as *construction edges*, needed by the constructor, or *configuration
  edges*, needed only by a setter. Only construction edges have to be acyclic.
- **Bind before create.** Many targets already exist in the destination document: built-in
  categories, default types, the project's own ProjectInfo, and elements carried by the template.
  These are matched by class and name, and are bound instead of created. Element ids and UniqueIds
  cannot be chosen, so the rebuild keeps an **id map** from captured key to new `ElementId` and
  resolves every later `ref` through it.

### 2. Construction discovery by reflection

For a node of class `T`, these are the candidate ways to create one:

| Strategy | Shape found by reflection | Typical use |
|---|---|---|
| Static factory | `static T Create(Document, …)` or `static ElementId Create…(Document, …)` on `T` | most modern elements, e.g. `Material.Create`, `ParameterFilterElement.Create` |
| Factory object | instance methods returning `T` on `Document.Create`, `FamilyItemFactory`, `FamilyManager` | older APIs (`New…` methods), family parameters and types |
| Duplicate | `ElementType.Duplicate(string)` on an existing, bound element of the same class | types with no public factory, e.g. text and line styles |
| Constructor | public constructors of `T` | value objects: filters, rules, `OverrideGraphicSettings`, `XYZ`, `Color` |
| Builder | a builder type whose result is `T` | geometry: `BRepBuilder`, `TessellatedShapeBuilder` |

**Binding arguments.** For each candidate:
- `Document` comes from the context.
- A `ref` parameter is filled from the id map.
- Every other parameter is matched to a captured member by name. The match ignores case and a
  `Get` prefix, so the parameter `name` takes the member `Name`. Parameter names are available
  through reflection metadata.
- Values are converted back by the **inverse converters**:
  - `ref` becomes an `ElementId` through the id map;
  - `typeId` becomes a `ForgeTypeId`;
  - `enum` becomes the enum value;
  - `object` is built recursively by the same discovery;
  - `list` and `map` become the collection type the parameter asks for.

A candidate is valid only if every parameter binds. Valid candidates are ranked: first those that
consume the most captured members, then those with the fewest optional parameters. Equal ranks are
ambiguous. That ambiguity is the job of the catalog.

**Applying members (configure phase).** Reflection pairs each captured getter with its setter:
- a property with a public setter;
- `GetX()` with `SetX(value)`;
- `GetX(key)` with `SetX(key, value)` for keyed members, such as a view's `GetFilterOverrides(filterId)`
  with `SetFilterOverrides(filterId, overrides)`;
- `GetXs()` with `AddX(item)` for collections, such as a view's filters with `AddFilter`.

These are the same `Set`/`Add` methods the capture walker denies, which is why they are the
natural inverse. A captured member with no setter, and not consumed by the constructor, is
reported as **read-only**. It is not an error.

**The construction catalog.** This is a reviewed JSON file, the counterpart of the capture's scope
manifest and descriptors. It pins three things:
- the chosen strategy and overload where reflection is ambiguous;
- members to skip or order, because some setters only work after others;
- extra steps, such as "call `CreateViewTemplate` on a view, then configure".

Reflection still does the binding. The catalog only removes ambiguity. A tool command lists every
class in a capture that has no unambiguous strategy, so the catalog grows from evidence.

### 3. Construction chains

A chain is a short pipeline from captured data to an element, written once per kind of component:

- **Geometry.** The steps are:
  1. Layer 2 B-rep data (`BRepDef`, from project plan step 7) goes to `BRepBuilder` (surfaces,
     edges, loops, faces), then `Finish`, then a `Solid`.
  2. In a project, the solid goes into a `DirectShape` (create the element, then set its shape).
  3. In a family, it goes into a free-form element.

  The spike-3 findings feed this chain directly: keep Hermite edges exact, build one-face solids as
  open shells, and use a stable face order. Where Layer 2 is missing, the fallback is a tessellated
  shape from Layer 1. It is reported as an approximation.
- **View templates and graphic overrides.** The steps are:
  1. Filters first. The filter tree (logical filters, then parameter filters, then rules with
     evaluators) is rebuilt by constructors.
  2. Then the template.
  3. Then the template's filter list.
  4. Then each filter's visibility and `OverrideGraphicSettings`, built through its setter chain
     (colours, patterns, line weights, which point at fill and line patterns).
  5. Then category overrides.
- **Families, types and instances.** A family is loaded or rebuilt from its `FamilyReference`. Types
  are bound or duplicated, then parameters are set. Instances are placed with the captured transform
  and host, through the factory overload the catalog pins.
- **Schedules.** Create the schedule for its category, then add fields in captured order, then
  filters, sorting and grouping, which refer to fields by position.

Each chain is just a catalog entry with several steps. The engine has no special cases.

### 4. Running it safely

- Everything runs inside one transaction group, with one transaction per node. A failure rolls back
  only that node, and the rebuild carries on with the nodes that don't depend on it.
- A failures preprocessor records Revit warnings against the node that caused them, instead of
  showing dialogs.
- Each node is reported as created, bound, partial (some members read-only or failed), skipped (a
  dependency failed) or unsupported (no strategy). The report says which members failed, and why.
- The default target is a new, empty document made from a chosen template. Rebuilding into an open
  document is opt-in, because of name clashes.

### 5. What the capture must hold for this to work

A rebuild can only use what was captured. Two things follow for the capture steps:

- **Keyed getters must be captured** wherever a rebuild needs them. `GetFilterOverrides(id)`,
  `GetCategoryOverrides(id)` and `GetFilterVisibility(id)` take arguments, so today's walker skips
  them. They need descriptors that enumerate the keys, in project plan step 4.
- Each scope row should record whether it is **reconstructible**, so the capture can warn early
  about data no rebuild can restore.

## How it is verified

- **Round trip.** Capture A, rebuild into an empty document, capture B, then run the graph diff A
  against B (project plan step 8). The goal per scope row is no differences apart from those listed
  as read-only or unsupported. That list is the coverage report and should shrink over time.
- **Negative controls.** Break one `ref` in A and confirm the dependent nodes are reported as
  skipped, not silently created wrong. Make a construction-edge cycle and confirm the rebuild names
  it instead of hanging.
- **Families.** Rebuild each golden family from its `.family.json` and compare it, fact for fact,
  with the typed reader, as in project plan step 9.

## Where it sits in the schedule

The rebuild needs three things:
- the graph diff (project plan step 8), for its round-trip check;
- view-template capture with keyed overrides (step 4);
- exact geometry (step 7).

So it comes after step 8. It will also land under the new name, sRvt. The proposed steps are:

- **C1.** Inverse converters and the reflection discovery report. Add a dev command that lists, for
  each class in a capture, its candidate strategies and its getter–setter pairs. It changes
  nothing. *Verify:* run on the Snowdon capture. Every class gets a strategy or an explicit "none",
  and tests cover the binding rules.
- **C2.** Dependency graph, ordering and two-phase run for the non-view scope (styles, materials,
  filters). *Verify:* round trip of the step 3 scope into an empty project.
- **C3.** The view-template chain. *Verify:* a round trip of two templates with filter overrides
  gives an empty diff.
- **C4.** The geometry chain to `DirectShape`. *Verify:* rebuilt solids match the volume and area of
  Layer 1.
- **C5.** Families, types and instances, and the existing button's family path moving onto the same
  engine.

Until C5, the "Create From Serialized" button stays family-only and greys out in projects, as in
SRVT-PLAN.md.

API names in this file are written from memory as illustrations. Each must be checked against the
revit-api reference before any code uses it.
