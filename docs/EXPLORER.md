# Explorer

`srvt-explorer` shows what a project capture holds, on a computer without Revit. It is a Windows application with its
own window. There is no web server, no port and no browser tab: the window draws its page with the WebView2 that Windows
has, and answers the page itself.

```powershell
dotnet run --project source/sRvt.Explorer.Desktop -c Release -- model.project.zip
```

It opens `.project.json`, `.project.json.gz` and `.project.zip`. Without a file, choose one in the window or drop one there.

| Project | What it is |
| --- | --- |
| `source/sRvt.Explorer.Core` | Reads captures and answers the page (`ExplorerApi`). No interface and no server. Uses `sRvt.Model` and `sRvt.Index` through their public API |
| `source/sRvt.Explorer.Desktop` | The application, `srvt-explorer.exe` |
| `source/sRvt.Explorer` | The page (`web`), and a local server to work on it and test it in a browser: `dotnet run --project source/sRvt.Explorer -- <capture> [--port <number>] [--no-browser]` |

Only the explorers reference these.

## Finding your way

The page is text, and the keyboard is enough. A row in **bold** opens a view of its own: another object, a list, a
nested value, a shape. Everything else is shown where it stands. Of a text over 2,000 letters the row has the start; `y`
copies the whole object.

- **The path** is at the top, one crumb for each step. Click a crumb to go back to it. `h` goes back one step.
- **Home** (`⌂`) shows a map of the classes, nested as the classes derive from each other, and the coverage and
  warnings of the capture. The area grows with the square root of the count, so that small classes can be found.
- **The graph** (`:graph`, or the row on Home and on each object) shows how things depend on each other, see
  [below](#the-graph).
- **The panel** (`:?`) finds an object by name or ElementId, in a tree of classes and their objects that shrinks as you type.
- **The status bar** has the project, the container (one for now) and the mode.

These are the default keys.

| Key | What it does |
| --- | --- |
| `j` `k`, arrows | Move |
| `l`, `Enter`, click | Open the row |
| `h`, `Backspace` | One step back |
| `gg` `G` | First and last row |
| `Ctrl+d` `Ctrl+u` | Half a page down and up |
| `/` | Narrow the rows by what they show. `Enter` keeps the filter, `Esc` clears it |
| `:/` and a pattern | Jump to the first row that matches a regular expression, while you type. `Enter` stays there, `Esc` goes back. A capital letter makes the case matter |
| `n` `N` | Next match, match before. `Esc` clears the marks |
| `m` | Next mode |
| `gh` | Home, with the path and filters cleared |
| `s` | List every object with the value of this row |
| `u` | What refers to this object |
| `y` | Copy the object or shape as JSON |
| `r` | Read again, also after a failure |
| `Esc` | Close or cancel |
| `:?` | Show or hide the panel |
| `:` and an ElementId or text | Open the panel with that search |
| `:home` `:graph` `:m` `:p` `:open` `:help` | Commands. `:open` chooses another file |
| `:settings` `:keys` `:theme <name>` | Your settings, see [below](#settings) |
| `?` | Show the keys |
| `Ctrl+Enter`, `Ctrl`+click | Open the row, a class of the map or a found object in a new panel |
| `Ctrl+h` `j` `k` `l`, `Ctrl`+arrows | Go to the panel on that side |
| `Ctrl+1` to `Ctrl+9` | Go to a panel by its number |
| `Ctrl+Shift+h` `j` `k` `l` | Change places with the panel on that side |
| `Ctrl+.` `Ctrl+,` | Make the panel larger, smaller. The line between two panels can be dragged |
| `Ctrl+Shift+Enter` | Show the panel alone, and all again |
| `Ctrl+w`, `:q` | Close the panel. A browser keeps `Ctrl+w` for its own tab, so use `:q` there |
| `:vs` `:sp` `:only` | Split side by side, split one above the other, close the other panels |

On Home, the arrows and `h` `j` `k` `l` move over the map; `k` at its top edge goes to the rows above it.

**ElementIds are derived.** A capture does not record them. The number in `Name [123]` comes from the last eight digits
of the UniqueId, and can be wrong in a workshared model.

## Panels

The page can hold up to nine panels. Each has its own path, mode, cursor and filter; the status bar shows the number and
the mode of the active one, which has a coloured frame and path.

- A new panel takes half of the active one, along its longer side, to the right or below, and becomes active. It is not
  made where it would have no room.
- `Ctrl+Enter` gives it the path so far and the opened row, so `h` goes back there too. `:vs` and `:sp` copy the panel as it is.
- When a panel closes, the panel or panels it was split from get its place, and the one that was active before is active
  again. The last one does not close.
- To one side there can be several panels: the one that was active last is chosen.
- The browser's Back also undoes opening and closing a panel.

## What it shows

- **M, members:** what the capture holds of an object, its shapes, and what refers to it. A filled bar names the class that
  declares the members below it, from the most general class at the top, `Element`, to the object's own class. A member
  that the capture does not hold stands in its place, with a short note as its value and the whole reason in its tooltip.
  The list comes from the members that the capture itself names in `coverage.notCaptured`, so an older capture can lack
  some. `Parameters` opens the parameters, which a capture has apart from the members, and `BoundingBox`
  is the box of the object's shapes.
- **Document,** the first row of Home and a member of every element: what belongs to the project and not to a place in it,
  such as its units, phases, categories, settings and parameter definitions. A capture has no object for the document
  itself, so the explorer puts this together, and lists the known parts of it that no capture has, such as
  `ParameterBindings`.
- **P, parameters:** the parameters of the object and then those of its type, as Revit showed them, with the stored
  number beside. Built-in names are made readable, and the row under the cursor shows the recorded one. A shared parameter has its
  name when the capture holds its definition, or else its GUID. Views that are not of an object are the same in both modes.
- **Shapes in their serialized form,** as rows and as JSON to copy. Nothing is drawn. The rows leave out the kind of
  each value; the JSON is what `CanonicalJson` writes.
- **Coverage and warnings:** what the capture was asked to read, how much of each class it has, what it can never hold,
  and its warnings.
- **Stubs,** objects that are only named because another refers to them, are left out of the map. A list of a class
  counts them in a row that shows them.

It does not compare captures, change them, or open family captures.

**The declaring class is worked out.** A capture records the bases of each class, but not which of them declares a
member. The explorer puts a member at the highest base below which every class in the capture has it. A bar with two
names, such as `MEPCurve or Duct`, means that no other class in the capture tells them apart. A member that a class
declares again over its base, such as `Location` of a family instance, is shown at the base. There are no bars where the
capture does not record the bases.

## The graph

From Home, each dot is a class and each line is how its objects are related to those of another. From an object, the dots
are the object and what is one step away; up to four can be followed. Click a dot to see its relations in words, and
which members say so.

The graph is a tree from the middle outwards, with rings around it for what objects belong to or are in: systems and
groups, spaces and rooms, levels, views, materials. A dot on a ring stands where most of what is related to it is.

- Of classes, the tree is what each derives from.
- Of objects, you choose: **types** (family, type, object), **places** (level, space, object) or **systems**. What is
  hosted by an object or tags it hangs from that object.
- From an object, that one is in the middle, and each circle of the tree is one step further.

A line has the color of the dots it leads to, and its pattern tells the relations of one color apart; the list of
relations shows each. A small circle in the middle of a line says that the relation was worked out, not recorded. Lines
that are not of the tree get fainter the more there are, and stand out at the dot under the mouse.

| Key | In the graph |
| --- | --- |
| arrows, `h` `j` `k` `l` | Choose the next dot |
| `Enter`, double click | Open the object or the list of the class |
| `e` | Also show what is around an object. For a class: a graph of its objects |
| `x` | Hide the class of the dot, with all that derive from it. What the graph starts from stays |
| `+` `-` `0`, wheel, two fingers, drag | Zoom, fit, move |
| `Ctrl+Enter`, `Ctrl`+click | Open the object or the list of the class in a new panel |
| `/` | Go to the filter. `Esc` goes back. A narrow panel hides the filter behind a button |

- **Relations** are sorted into kinds by the class at the other end or the name of the member, in the tables of
  `GraphRelations.cs`. An edge goes from the part to the whole. A relation that several members and parameters state is
  one edge. The top level of a wall or a room is only one that it refers to; the level it is on is the one at its base.
- **The filter** takes words, classes with all that derive from them, kinds of relations, and stubs. Materials, phases,
  categories, styles and parameters are off at first, because nearly every object leads to the same few.
- **The objects of a class** (`e`) come with what they are related to; a box in the filter turns that off.
- **At most 300 dots** are shown (`graph.most` in the settings), and the line below says of how many. An object with over 40 relations, such as a level,
  is shown but not followed further, or everything would be two steps from everything.
- **Worked out,** not recorded: the space or room an object is in, and the level below an object that
  names none. A space is tested by its solid, and by its box where the capture has no faces that can be tested. A
  straight duct or pipe is tested at five points along it, and any other object at the middle of its box. Where spaces of
  two phases overlap, the one of the object's phase counts. A space that the capture records stands. Objects with no one
  place, such as walls, sketches and dimensions, get none.
- **Not in the graph:** which elements a view shows. A capture records only the view that a tag, dimension or detail line
  belongs to, and the crop of a view says nothing of its filters, its range or what is hidden.

## Settings

`:settings` opens `settings.json` and `:keys` opens `keybindings.json` in your editor, and makes the file when it is not
there. They are in `%APPDATA%\sRvt\explorer` on Windows and `~/.config/sRvt/explorer` elsewhere. As in VS Code, a file has
only what differs from the defaults, and may have comments and trailing commas. `settings.schema.json` beside them gives
an editor the names and descriptions. The explorer reads the files again when you come back to its window, or with
`:reload`. It tells what is wrong in a file and uses the rest; `?` lists every problem.

```jsonc
{
  "$schema": "./settings.schema.json",
  "font.family": "\"JetBrains Mono\", monospace",
  "font.size": 14,
  "theme": "auto",                                      // or light, dark, or one of your own
  "colors": { "accent": "#ffcc66", "[light]": { "accent": "#884400" } },
  "emphasis": {
    "composite": { "style": "bold" },                   // shape: atomic, composite
    "bool": { "color": "#d19a66", "style": "italic" },  // type: int, double, bool, string, enum, typeId, list, map, geometry
    "class": { "color": "#8fb8f0" },                    // every object, and names of classes
    "class.Wall": { "style": "bold underline" }         // one class, without Autodesk.Revit.DB.
  },
  "highlight.keywords": [{ "words": ["fire", "rated"], "color": "#e06c75", "style": "bold" }]
}
```

- **Emphasis** goes from the general to the special: the shape, then the type, then one class. A shape is for the name and
  the value of a row, the others for the value. `"color": "none"` takes a color away, and `"style": ""` is plain.
- **A theme** is a file `themes/<name>.json` with `"type": "light"` or `"dark"`, and `colors` and `emphasis` as above. What it
  leaves out comes from the built-in theme of that type. `:theme <name>` tries one until the explorer closes.
- **Colors** are `#rgb`, `#rrggbb` or `#rrggbbaa`.

```jsonc
[
  { "key": "ctrl+r", "command": "capture.reload" },
  { "key": "g d", "command": "rows.usedBy", "when": "view" },  // one key after another
  { "key": "s", "command": "-rows.same" }                      // takes a default away
]
```

`?` shows the id of every command; an id can also be typed after a colon. The last binding that fits a key wins, and the
bindings of the user come last. `when` joins contexts with `&&`, each with an optional `!`: `view` (the active panel), `map`,
`filter`, `find`, `command`, `help`, `typing`, `text` (the field is not empty) and `terminal`.

### Adding to them

Every command, key, setting, color and emphasis is in `source/sRvt.Explorer.Core/contributions`, one file for each feature,
with the lists `commands`, `contexts`, `keybindings`, `settings`, `colors` and `emphasis`. Nothing else names a key or a color.

- In the page, `register('graph.show', run)` of `commands.js` says what a command does. A `run` that gives `false` passes the
  key on to the next binding. `context('graph', test)` says when a name in a `when` holds. A context is besides `view`, so a
  part that has the keys itself binds with its own name, and its file goes over `core.json`.
- The color `graph.line` is `var(--graph-line)` in a style sheet. What draws by itself listens for `themechange` on the
  document. `value('graph.most')` of `settings.js` gives a setting.
- An explorer ignores commands that it does not register. A binding with `terminal` in its `when` is for the terminal only.

## Files and privacy

- The window lets its page read from the explorer and nowhere else, so nothing in a capture can reach the network. It
  keeps no history on the disk.
- The search index is written beside the capture, where `srvt` puts it too ([INDEX.md](INDEX.md)), and stays. If that
  folder cannot be written, it goes to a temporary folder.
- A capture is opened where it is, not copied. Temporary files are deleted when another capture is opened or the program
  stops. If the program is killed, the next start deletes them.
- The development server listens on this computer only and refuses requests from other web sites. A browser does not say
  where a file is, so there a chosen file is first copied to a temporary folder.

## One program to hand on

```powershell
dotnet publish source/sRvt.Explorer.Desktop -c Release -r win-x64 -o artifacts/explorer
```

This gives `srvt-explorer.exe`, which needs no .NET installed. A capture can be dropped on it. It needs the
WebView2 Runtime, which comes with Windows 11 and with Microsoft Edge.
