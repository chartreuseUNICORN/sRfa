# Third-party code in sRvt.Explorer

## d3-force

- Repository: https://github.com/d3/d3-force
- Versions: d3-force 3.0.1, with d3-quadtree 3.0.2, d3-dispatch 3.0.2 and d3-timer 3.0.2 (npm, read 2026-12-23)
- License: ISC; the text is at the top of `web/d3-force.js`

`web/d3-force.js` is those packages in one file, made with
`esbuild --bundle --format=esm --minify` from a module that exports `forceSimulation`, `forceLink`, `forceManyBody`,
`forceCollide`, `forceX` and `forceY`. It places the dots of the graph. Nothing in it was changed.
