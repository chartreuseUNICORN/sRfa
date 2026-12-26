# Lessons learned

Mistakes and surprises from building sRvt, written for the next person or agent. Each entry gives what
you see, why it happens, and what to do. Some happened while the project was still named sRfa.

**Adding an entry:** include the date and how it was established. Correct or remove entries that stop
being true. Leave out anything private.

## Revit and the add-in

### `MissingMethodException` right after changing `sRvt.Model`

- **You see:** a hot reload fails with `MissingMethodException` naming an sRvt type.
- **Why:** Revit 2024 and earlier run on .NET Framework, which never unloads an assembly. The new
  add-in is calling the old `sRvt.Model` that is still loaded.
- **Do:** restart Revit. The code is probably fine. This applies to `sRvt.Compare` too.
- **Also:** a change in `sRvt.Capture.Project` can be ignored without any error: the run passes and has the old
  result (December 2026, Revit 2024). Look for the change in the output before you trust the run.

### A capture that succeeds but comes from someone else's code

- **You see:** exit code 0 and a valid file, but your change is missing from it.
- **Why:** the assemblies are not strong-named, so Revit uses whichever copy loads first. Another
  add-in had shipped its own copy (July 2026).
- **Do:** read the end of `%LOCALAPPDATA%\sRvt\last-run.report.txt`, which lists the folder each
  assembly came from. [DEVLOOP.md](DEVLOOP.md) explains how to read it.

### JSON fails with `TextEncoder.FindFirstCharacterToEncodeUtf8` not found

- **You see:** on Revit 2022 to 2024, a `JsonLoadException` or `TypeInitializationException` for
  `JsonSerializer`, around that `MissingMethodException`. It lasts until Revit restarts.
- **Why:** `System.Text.Json` and `System.Text.Encodings.Web` got different `System.Memory` versions,
  because another add-in's handler answers any request by name alone. Reproduced outside Revit by
  `sRvt.NetFramework.Tests` (December 2026).
- **Do:** read the loaded versions in the message. `AssemblyPin` prevents this for code in the add-in's
  folder, and the add-in installs it in `JsonPin.cs`. It cannot help when another add-in's `sRvt.Model`
  is the one in use, or after a wrong copy has been bound.

### An assembly handler that helps sRvt breaks another add-in

- **You see:** another add-in's JSON fails with a `MissingMethodException` once sRvt is loaded.
- **Why:** the handler answered that add-in, because it asked with the same `System.Text.Json` version
  or through its own `sRvt.Model`. The same version can ship with other dependencies (December 2026,
  `sRvt.NetFramework.Tests`).
- **Do:** answer only code in our own folder, and load with `Assembly.LoadFile`. The runtime hands a
  `LoadFrom` copy to anyone who asks for that version.

### .NET Framework uses another add-in's copy without asking a handler

- **You see:** an `AssemblyResolve` handler is first, and `sRvt.Model` still gets a foreign assembly.
- **Why:** a loaded copy of exactly the referenced version is used at once. `sRvt.Model` referenced
  `System.Text.Encodings.Web` that way, for one property (December 2026).
- **Do:** let `sRvt.Model` reference only `System.Text.Json` of the pinned set. `RelaxedEscaping` sets the
  encoder without naming its type, and a test checks the references. The other
  shipped assemblies reference none of the set, because another add-in with the same `System.Text.Json`
  version can then get our copy and fail. They use `CanonicalJson` and `JsonText` of `sRvt.Model`, and
  `ShippedReferencesTests` fails on any other use, an attribute such as `[JsonIgnore]` included.

### An assembly handler disappears after `OnStartup`

- **You see:** an `AssemblyResolve` handler added in `OnStartup` or `Execute` is never called later.
- **Why:** Nice3point.Revit.Toolkit saves the handlers before those methods and puts the saved ones back
  afterwards (read in its source, December 2026).
- **Do:** add the handler earlier. `JsonPin.cs` uses a module initializer.

### The same source uses spans in one project and not in another

- **You see:** on .NET Framework, code with no span in it asks for `System.Memory`.
- **Why:** `sRvt.Addin` compiles with the latest C# and `sRvt.Model` with C# 12. Newer C# can bind
  `array.SequenceEqual(...)` to the span version. This broke `AssemblyPin`, which loads that very file
  (found with a stack trace in the handler, December 2026).
- **Do:** avoid such calls in code that must run before `System.Memory` loads. Test the linked copy too.

### An old add-in is still installed

- **You see:** an older schema version or missing sections, and no error.
- **Why:** each Revit year has its own add-ins folder, and the last Debug build from any checkout wins.
- **Do:** name the year, as in `-c Debug.R24`. Then check `schemaVersion` and `warnings` in the result
  before trusting it. Never make test data from a capture that you have not checked this way.

### The harness times out and no dialog is open

- **You see:** `rvtharness` exits with code 5.
- **Why:** Revit only runs external events when idle. A command waiting for a pick blocks it just as a
  dialog does (July 2026).
- **Do:** ask the person at Revit to press Esc a few times. Do not retry in a loop.

### Harness files are missing in a new worktree

- **Why:** `hotreload.json` and `build/HotReload.targets` are ignored by git.
- **Do:** copy both from the main checkout, and run the harness from inside the worktree.

## Data and determinism

### The same enum value has different names

- **You see:** a comparison between Revit versions shows renamed parameters where nothing changed.
- **Why:** 24 `BuiltInParameter` values have several names. `Enum.ToString` picked different ones by
  Revit version, and even by .NET runtime for the same assembly (measured December 2026).
- **Do:** use `EnumNames.Canonical`. Check for new duplicates when a Revit version is added.

### A Revit release renames an enum value

- **You see:** `Enum.Parse` fails for a name in a capture of another release, or a parameter seems to be missing.
- **Why:** 31 `BuiltInParameter` values have another name in 2027 than in 2022, and the old one is gone. `UNIFORMAT_CODE` has been
  `ASSEMBLY_CODE` since 2026 (found by comparing the reference assemblies, December 2026).
- **Do:** read a captured name with `EnumNames.Parse`, and add new ones to `EnumNames.RenamedValues`.

### .NET 10 writes no gzip file for no data

- **You see:** a test that joins an empty gzip member to another finds only one member.
- **Why:** on .NET 9 and 10, `GZipStream` writes nothing if it was given an empty array. .NET 8 wrote a header (measured on
  8.0.34 and 10.0.16, December 2026).
- **Do:** write the 20 bytes out. No capture is empty, so only tests meet this.

### Two sources share one dictionary

- **You see:** a value you wrote has been replaced, with no error.
- **Why:** the family reader keeps its own values and real Revit parameters in one dictionary, and the
  parameters are written last. `Visible` and `Subcategory` collided.
- **Do:** prefix your key with the element kind, as in `Form Visible`. Look at a real capture; reading
  the code does not reveal this.

### One capture does not prove determinism

- **Why:** an ordering bug stayed hidden within one Revit session and appeared only across sessions.
- **Do:** capture twice in one session, then again after a restart, and compare the bytes.

### Revit returns numbers it never set

- **You see:** two captures of an unchanged model differ in a double such as `1.58E-322`, then `1.14E-311`, and
  sometimes `0`. Seen for the parameter `SPOT_ELEV_SINGLE_OR_UPPER_VALUE`, with the display text `0` (Revit 2024,
  December 2026, issue 47: 2 of 40,573,286 lines).
- **Why:** it looks like memory that Revit did not initialize. That is a conclusion from the values, not confirmed.
- **Do:** pass every double read from Revit through `UnsetDouble`, which makes a subnormal 0; the walker does it for
  members. Do not write a warning into the capture: Revit sometimes returns a real 0 for the same value, so the
  warning would differ between two captures. The report of a dev run counts the replaced numbers by name.

### Names and display text depend on the language

- **Why:** category names, built-in pattern names and `display` strings come from the user interface.
- **Do:** identify things by built-in id, UniqueId or type id. Treat `display` as information only.

### A key can hold the name you removed

- **Why:** a category without a built-in name is keyed by its name, and an imported drawing names its category
  after the file. The redaction cleaned the names and left the keys and every reference to them.
- **Do:** when you remove a value, search the whole output for it, keys included.

### A mark for a removed value is not a value

- **Why:** redaction called every removed name `redacted`, so two different places, materials or drawings had
  the same logical key and matched without a word.
- **Do:** when you replace values with a constant, find whatever compares them and make the constant unknown
  there. Recognize it by a sign the writer left, because a real object can have the same name.

### A rule must not need another object to be in the capture

- **Why:** the name of an imported drawing was learned from its import node. The default scope does not capture
  that node, so the name stayed in the category made from the same file.
- **Do:** test a redaction rule on a capture that holds only the object it protects.

### Memory goes to the checks, not to the capture

- **You see:** a full project capture needs about 2 GB to write a 304 MB file, and a redaction of it over 5 GB.
- **Why:** measured outside Revit in December 2026 (issue 20). The graph was about 570 MB; the rest was the
  checks around it: the whole text as a string, a second graph parsed from it, and a `JsonDocument` for duplicate
  keys. The redaction compared texts made with `CanonicalJson.Serialize`, which builds a sorted `JsonNode` tree
  of the whole capture, once for each category not chosen.
- **Do:** measure each stage before streaming any of them. Check a file a node at a time
  (`DocumentCaptureValidator.ValidateFile`), compare large captures by a hash of `CanonicalJson.Write`, and
  copy one through bytes, not text. `JsonSerializer.Deserialize(Stream)` hands a dictionary to its `Add` an entry
  at a time, and holds only that entry, which is how `sRvt.Model` reads a map without `Span`.

### A new section that holds nodes reads as an empty capture

- **You see:** after nodes moved from `nodes` to `tables` (December 2026), a file read without an error and with
  `capture.Nodes` empty. Only `The_small_fixture_reads` noticed.
- **Why:** the reader set `Nodes` only when it had seen a member named `nodes`, so that a file without one keeps
  null. Every place that asks "did the file have nodes" has to learn each new place nodes can be.
- **Do:** when nodes can live somewhere new, search for every use of the old member name (`NodesName`,
  `"nodes"`) in the readers, the validator and the index reader, and add a test that a file with the new form
  alone reads to the same node count.

### A limit on some pieces of the text is a limit on none

- **You see:** a 200 MB number, or 200 MB of white space, where a capture has a node, crashes every command, though
  strings and entries had limits (December 2026, second review of schema version 2).
- **Why:** the checks counted only the pieces someone had thought of. The parser buffers any token whole before it
  can refuse it, and the scans of "checked" text assumed a whole JSON value, which a file cut short is not.
- **Do:** make every byte belong to a piece with a limit (string, number, literal, run of white space) inside a unit
  with a limit, and refuse a cut text in the same check. Test each rule in every place and with every reader, and
  keep the fuzz test (`CaptureFuzzTests`) green: it found the cut-text crash and a crash on a missing
  `schemaVersion` that the hand-written cases did not.

### A name in another case is a second reader's member

- **You see:** `Tables` beside `tables` validates, `show` counts 0 nodes, and `index` refuses the file.
- **Why:** one reader matches names case-insensitively and another does not, so each takes a different member.
- **Do:** read names as written, and refuse a known name in another case in every reader, reported by both
  validators in the same words.

### A parser reads in bursts, so one chunk of read-ahead hides nothing

- **You see:** the checks of the text run on another thread one 64 KiB chunk ahead of the parser, and `validate`
  is no faster than with the checks on the same thread (December 2026). Timed, the parser found the next chunk
  ready 69 times in 3770.
- **Why:** System.Text.Json reads a whole value before it looks at any of it, so it takes many chunks back to back
  and then parses for a long time. Averaged, it is slower than the checks; in each burst it is faster.
- **Do:** let the checks bank many chunks while the parser works (32 MiB took `validate` from 21% to 7% over no
  checks on a 123 MB capture), and measure how often the consumer waits before you tune anything else.
### A file that lists its parts needs a check of the list itself

- **Why:** the parts of a package each have a hash in its manifest, and the manifest had none. One changed letter in
  the `kind` of a part made it a kind to pass over, so a damaged package was read without its tables, with no error.
  The ZIP classes do not compare the checksum of an entry. A test that flips random bytes of the file missed it on one
  system and met it on another (December 2026).
- **Do:** hash the list too, and test each character of it rather than some bytes of the compressed file.

### The ZIP classes of .NET Framework ask for the position of a stream that cannot seek

- **You see:** `NotSupportedException` from `get_Position` when a `ZipArchive` entry closes, on .NET Framework only.
- **Do:** let a write-only stream given to `ZipArchive` say how many bytes it took (`Nowhere`).

### Inside Revit, every member call costs several times more

- **You see:** a profile in Revit takes 0.45 ms to create a geometry primitive and 0.13 ms to read one. The same
  code over stub classes outside Revit takes 0.06 and 0.02 ms.
- **Why:** measured in December 2026 on a 28,551-element model with `capture-profile`. The ratio of create to read
  is the same inside and outside Revit, so the cost is the number of member calls, each several times dearer in
  Revit. A create was mostly read-backs: the binder made a `Line` unbound, read it back, found it unbound, bounded
  it and read it again, and read back both of its points as well.
- **Do:** count calls before timing them: the binder blocks in the profile give read-backs per object. Leave out a
  call only where its answer is already known: the binder skips reading back an object whose bool property
  (`IsBound`) contradicts the record when an adjustment will follow. Reuse an object Revit copies when given it
  (`BRepBuilderEdgeGeometry.Create`, `BRepBuilderSurfaceGeometry.Create`), rather than create it twice. Count
  first-chance exceptions in Revit too: the profile lists them by stage.

### A number that reaches the output limits what may be sped up

- **You see:** a shortcut in the rebuild test's distance check that gives a nearer distance "just as good".
- **Why:** December 2026. The distance is written into a problem's text, so any change to it is a change to the
  capture. The check stops at the first face within 1e-9 ft, not at the nearest, so even measuring faces in another
  order can change the number.
- **Do:** find whether a value reaches the file before you change how it is computed. A shortcut must give the
  same bits; test it against a copy of the old code over random inputs, as `SolidDistanceEquivalenceTests` does.
  A face's bounding box from Revit is in its own parameters (UV), so it cannot rule a face out in model space.

### One long command can block every finalizer of the process

- **You see:** a full capture as the first command of a fresh Revit 2024 spends 80 to 95% of its time in garbage
  collection. The counter `# GC Handles` climbs from 200,000 to 3.65 million over two captures, and reading the
  geometry takes 922 s where a healthy run takes 161 s. A later capture in the same session stays at 205,000
  (December 2026).
- **Why:** reproduced outside Revit, and the cure confirmed in Revit 2024: with it, the first capture of a fresh
  session stayed below 217,000 handles, read in 396 s instead of 1,323 s, and waited 3 times for 49 ms in all.
  Which object blocked the thread is not known. All finalizers run on one thread. To release a COM
  object of a single-threaded apartment, that thread calls the apartment's thread and waits for it. Revit's main
  thread is one, and during a command it serves such calls only while it waits in managed code (`Monitor.Wait`,
  `Thread.Join`, `WaitOne`; not `Thread.Sleep`). In a small .NET Framework program one dropped `Scripting.Dictionary`
  stopped every finalizer until the main thread waited. In Revit the handles fell back to 201,000 in the middle of a
  command, about when the capture's check waited for another thread to read a file.
- **Do:** in a loop over many elements, call `FinalizerWait.IfDue` between elements. It waits only when finalizers
  are found blocked, and for 50 ms at most. Do not use `GC.WaitForPendingFinalizers`: it has no limit and hangs if a
  finalizer does. A wait lets COM calls and sent messages of other threads, and window painting, run on the main
  thread, so do it only where nothing is half done. The timing report has the line `blocked finalizers`; heavy
  garbage collection can cause waits too, so check that `# GC Handles` falls after one.

## Reading the API

### "There is no constructor" does not mean "it cannot be created"

- **Why:** Revit often puts the factory on another class, such as `Creation.Application` or
  `Document.Create`. `PARITY.md` wrongly listed `SweepProfile` as impossible for months.
- **Do:** search for methods that *return* the type before calling it impossible.

### A successful compile is limited evidence

- **Why:** it proves a member exists in one version. It says nothing about what happens at run time.
- **Do:** keep "compiles", "documented" and "ran in Revit 2024" as separate claims.

### `InternalsVisibleTo` can break only the .NET 8 builds

- **You see:** `CS0433: The type 'IsExternalInit' exists in both` for R25 and later, while R22 to R24 build.
- **Why:** PolySharp and C# records put internal helper types in our netstandard2.0 libraries. A project
  that may see those internals sees them beside the real ones in .NET 8 (seen December 2026, when
  `sRvt.Compose` was opened to `sRvt.Compose.Revit`).
- **Do:** make the one member public, and build R25 or later as well as R24.

### A member with parameters is not read

- **You see:** its name under "members that need an argument" in `coverage.notCaptured`. Until December 2026 it was
  missing without a trace.
- **Why:** the walker cannot choose arguments. `ScheduleDefinition.GetField` is one: without a descriptor a
  schedule has no columns. An indexed property is one too: nobody missed `Element.BoundingBox[View]` until a user looked for it.
- **Do:** when you add a class, read that list of a capture that has one. Give what matters a descriptor. Put it in
  `capturedElsewhere` of `ScopeManifest.json` only if the file has the same data in another form.

### A room's boundary names an element of another model

- **You see:** an id that finds nothing, or a wrong element, for a wall in a link.
- **Why:** `BoundarySegment.LinkElementId` and the ids in `RevitLinkGraphicsSettings` belong to the linked document. The same number
  can be another element of the host (from the documentation, December 2026).
- **Do:** never look one up in the host. Write it with `CaptureContext.EncodeLinkedId`.

### A schedule can say that its cells are out of date

- **Why:** the documentation of `TableSectionData.IsDataOutOfDate` says that the body is not updated while the schedule is closed.
  `RefreshData` would fill it, and a capture does not do that.
- **Do:** ask first, and record that the section is out of date. Empty cells would look like an empty schedule.

### A generic dictionary does not give `DictionaryEntry`

- **You see:** `InvalidCastException`, or an error in place of a map, but only when the map has an entry.
- **Why:** `map.Cast<DictionaryEntry>()` goes through `IEnumerable`, and there a generic dictionary gives `KeyValuePair`.
- **Do:** use `ReadyMade.EntriesOf`, and test with an entry in the map. *Test:* `A_dictionary_of_any_type_gives_its_entries`.

### Most errors say only that a member does not apply

- **You see:** thousands of `error` values, such as `Curve.Period` of a line. The few that are real losses disappear among them.
- **Why:** Revit throws where a property has no meaning, and often has a check beside it (`IsCyclic`).
- **Do:** count the errors of a capture by member. If the API has a check, add it to `appliesWhen`. If it has none, leave the error.

### An element can be a collection too

- **You see:** a node without members, and the warning "the root walk produced 'list', not an object".
- **Why:** `FluidType`, `RebarContainer` and the MEP size settings implement `IEnumerable`, and the walker took each for a
  list and lost its members (found December 2026).
- **Do:** read a node with `ObjectWalker.WalkObject`, which gives the members and puts the items under `#items`. `Walk` is
  for a value inside one.

### A document changes ids that look fixed

- **Why:** the documentation says that `WorksetId` can change when a user synchronizes, and that `Workset.UniqueId` does not.
- **Do:** make the key of a node from what the API calls stable, and keep the id as a member, for matching inside one file.

### A new member can bring back what redaction removes

- **Why:** a rule names a class and a member. `BoundingBox` of a base point is its position again, which the rules for
  `Position` and `SharedPosition` had removed (found while adding it, December 2026).
- **Do:** for each new member, ask which removed value it repeats, and add a rule to `RedactionPolicy.json` or a line to
  `REDACTION.md`. `RecordedMembersTests` finds a member that a descriptor resolves, but not the class where it is sensitive.

### An API object can lead into .NET itself

- **You see:** a capture that is many times too large, with `typeName`s such as
  `System.Reflection.RuntimeAssembly`.
- **Why:** `StructuralSection` can be enumerated, and its items are the `PropertyInfo` of its own properties.
  From there the walk reached methods, modules and assemblies: 1.56 of 1.86 GB, from 6 sections
  (first capture of every element, December 2026).
- **Do:** set `WalkerOptions.ModelNamespace`. Do not extend a list of classes.

### `IsReadOnly` tells about the object in memory

- **Why:** `APIObject.IsReadOnly` of the curves in `Zone.Boundary` was false in the first capture and true in
  the second, with no edit between (December 2026).
- **Do:** put such members under "state of the API object" in `ScopeManifest.Wide.json`.

### The harness ignores Revit's transaction attribute

- **Why:** it calls the command's `Execute` directly, so `[Transaction(ReadOnly)]` protects nothing there.
- **Do:** mark a command that only reads with `[RvtDevHarness.HarnessQuery]`, and run it with the gate closed.

### Every type-specific branch is a gap

- **Why:** an early geometry design had one branch per curve and surface type, and left out walls,
  floors and ducts.
- **Do:** record a type name plus the members found by reflection. Put exceptions in a data file.

### Recognising repeated shapes was right and saved nothing

- **Why:** on a whole model, reading every element with shapes plainly and again with
  `GeometryReadOptions.RecogniseRepeats` gave identical nodes, shapes and problems on all 18,059 elements
  (0 differences), but saved no time (December 2026).
- **Do:** leave `RecogniseRepeats` off by default. Measure a shortcut before you turn it on, not only
  its correctness.

### Revit computes a solid's volume at every call

- **Why:** the summary asked `Solid.Volume` four times per solid, plus `SurfaceArea`, and the read and the
  rebuild test asked again. A whole-model profile charged 31 ms per shape to the summary, 7.6 ms per solid
  to the rebuild test when it was off, and 3.4 ms per solid to the rest of reading solids: each about one to
  four such calls (December 2026; the cause was found in the code, and a profile in Revit has yet to confirm it).
- **Do:** ask a computed property of a Revit object once and keep it for the shape in hand
  (`GeometryReader.VolumeOf`). Give each such call its own profile stage, so its cost has a name.

### A timed region that writes text times the writing

- **Why:** the fourth pass of the profile timed `Text(reader.Read(element))`, so serializing each node and
  its shapes was charged to the reader, most likely the bulk of its `other` line of 77 s (December 2026).
- **Do:** time only the call being measured; put the check's own work on a line of its own.

### `JsonProperty.Name` makes a new string at every read

- **Why:** sorting an object's properties by `Name` made two strings for each comparison. With each value converted
  twice, writing a version 2 file of 219 MB allocated 15 GB, and Revit spent its time in garbage collections
  (December 2026).
- **Do:** compare with `NameEquals` and `ValueEquals`, which make none; read names through `PropertyNames` and sort
  with `SortedProperties`. Measure with `AppDomain.MonitoringTotalAllocatedMemorySize` on .NET Framework.

## Working with agents

### A worker's "done" is a claim

- **Why:** agents here have under-reported what they did. One correctly stopped at the edge of its file
  list, which left a comparison that did not see three new fields until a test caught it.
- **Do:** check the result against the finish condition you set, and have someone else check anything
  that is not trivial.

### Parallel work collides through shared things, not only shared files

- **Why:** worktrees separate files. They still share the git stash, the Revit session, the installed
  add-in and the local package folder.
- **Do:** list who owns each before starting.

### Plans go out of date

- **Why:** `VISION.md` and some plans still describe a project diff that was later ruled out of scope.
- **Do:** prefer the README and open issues when they disagree with a plan, and check a claim in the
  code before you rely on it.
