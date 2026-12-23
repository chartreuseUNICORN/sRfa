# Explorer

`srvt-explorer` shows what a project capture holds, on a computer without Revit. It is a small program that opens a
page in your browser. It is an application of its own, `source/sRvt.Explorer`: it uses `sRvt.Model` and `sRvt.Index`
through their public API, and no other project references it.

```powershell
dotnet run --project source/sRvt.Explorer -c Release -- model.project.json.gz
```

Without a file, choose one in the page or drop one there. `--port <number>` fixes the port and `--no-browser` only
prints the address. Ctrl+C stops it.

## What it shows

- **Objects** by class or category, with a search over name, class, category and key. Stubs are hidden at first.
- **One object:** its parameters as Revit showed them with the stored number beside, its members, what it refers to
  as links, and what refers to it. "Find same" lists every object with that value.
- **Shapes in their serialized form,** as a tree and as JSON to copy. Nothing is drawn. The tree leaves out the kind of
  each value; the JSON is what `CanonicalJson` writes.
- **Overview:** what the capture was asked to read, how much of each class it has, what it can never hold, and its
  warnings.

It does not compare captures, change them, or open family captures.

## Files and privacy

- The server listens on this computer only and refuses requests that come from other web sites.
- The search index is written beside the capture, where `srvt` puts it too ([INDEX.md](INDEX.md)), and stays. If that
  folder cannot be written, it goes to a temporary folder.
- A file chosen in the page is first copied to a temporary folder, because a browser does not say where it is. The
  copy and its index are deleted when another capture is opened or the program stops. If the program is killed, the
  next start deletes them.

## One program to hand on

```powershell
dotnet publish source/sRvt.Explorer -c Release -r win-x64 -o artifacts/explorer
```

This gives `srvt-explorer.exe`, which needs no .NET installed. A capture can be dropped on it.
