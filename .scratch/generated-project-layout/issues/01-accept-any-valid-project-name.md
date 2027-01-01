# 01: Accept any valid project name

**What to build:** A developer can create a project with any name the CLI accepts, including `true`, `null`, `nan` and `infinity`. Today the first two become a JSON boolean and null in the generated files, and the last two crash the tool. The JSON updater stops guessing types and writes the string it is given. No name is banned. See "Rewrites" in `../spec.md`.

**Blocked by:** None (can start immediately).

**Status:** ready-for-agent

- [x] The JSON updater writes `true`, `null`, `nan`, `infinity` and digits as strings, each covered by a test
- [x] The updater still leaves a missing property missing and untouched values as written
- [x] The updater's documentation no longer says it detects types
- [x] Creating projects named `true` and `nan` by hand succeeds, with the name a string in both `package.json` files and in `agentic.config.json`
- [x] The tool tests pass
