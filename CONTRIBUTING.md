# Contributing to sRvt

Thank you for helping. Coding agents should also read [AGENTS.md](AGENTS.md).

## Before you start

- Look for an [open issue](https://github.com/chartreuseUNICORN/sRfa/issues), or open one for
  anything larger than a small fix. The planned work is written up there, each with steps and proofs.
- Check that the change belongs here. sRvt serializes Revit documents and composes objects from the
  result, and `sRvt.Explorer` shows what a capture holds. Other viewers, project diffs and reports belong in the
  applications that use it.

## Make a change

1. Branch from `main`. Name the branch after the work, such as `format-versioning`. Use one branch
   and one pull request per change.
2. Read the code around your change and follow its style. Comments here explain *why*.
3. Add a test that fails without your change.
4. Run the tests listed in the [README](README.md#build-and-test).
5. Open a pull request. Say what changed, how you checked it, and **what you did not check**, such as
   Revit versions you could not run.

## Rules the format depends on

- **The same input gives the same bytes.** Keys are sorted, numbers are culture-independent, lines end
  in LF, and there is no byte order mark. Write files through `CanonicalJson`.
- **Old files keep loading.** Do not change the meaning of an existing field. A change that an older
  reader would misread needs a new schema version.
- **Nothing is dropped silently.** Record a value that could not be read as an error, denied or
  truncated value, or add a warning.
- **The shared libraries stay small.** Add-ins share one process inside Revit, so every dependency can
  clash with another add-in's copy. `sRvt.Model` uses only `System.Text.Json`. Discuss any new
  package in an issue first.
- **No Revit types in `sRvt.Model` or `sRvt.Compare`.** They must work without Revit.
- **Reflection before special cases.** Prefer one procedure that reads any type. Put what reflection
  cannot know in a data file, such as `ScopeManifest.json`, and not in a branch per type.

## Code that uses the Revit API

Check every signature against the [Revit API documentation](https://www.revitapidocs.com/) for each
version you build for. If you could not check something, write "unverified" next to it. A clean build
shows that a call exists, not that it works, so say which Revit version you ran it in.

[docs/DEVLOOP.md](docs/DEVLOOP.md) describes how to run changed code without restarting Revit.

## Test data and private information

This repository is public.

- Do not commit a capture of a client's model. Captures can hold names, addresses and file paths.
- Files under `tests/sRvt.Model.Tests/TestData` are real captures with recorded origins. Do not
  reformat them. If one must change, capture it again and update the `README.md` in that folder.

## Third-party code and licences

Contributions are accepted under the project's [MIT licence](LICENSE). If you copy or port code,
check that its licence allows it, and record its source, commit, changes and licence text in a
`THIRD-PARTY.md` beside the project file. The build then puts that notice in the output.

Do not contribute code or data obtained by decompiling Autodesk software. See
[docs/LICENSING.md](docs/LICENSING.md).
