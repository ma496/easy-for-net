# 04: Prove the language and example options

**What to build:** `-m` and `-e` are tested on both real templates, so neither can break unseen. A single-language project keeps only English, whatever locales the template ships, so a new locale needs no change to the generator. If the web configuration's locale list cannot be found, generation fails with a clear message instead of shipping a mismatch. See "Rewrites" and "Testing Decisions" in `../spec.md`.

**Blocked by:** 01 (Accept any valid project name), 03 (Lay out a whole project through one interface).

**Status:** ready-for-agent

- [x] A single-language project keeps only the English resource file; the generator holds no list of other locales
- [x] A test with a locale the generator has never heard of shows that it is removed
- [x] A missing web locale list fails layout with a message naming the file, and leaves no target; a test covers it
- [x] Each template is also laid out once with multi-language and examples both on, using non-default ports, and its tests share the result
- [x] The general rules from 03 hold for these layouts too
- [x] Every shipped locale is in both the API and the web app
- [x] The example pages, their navigation and search entries and their keys are present, with no marker left
- [x] The non-default ports appear in `.env`, the settings and the documents, and no default port is left where a chosen one belongs
- [x] A whole project named `true` is laid out, and its name is a string wherever it is written as JSON
- [x] The `template-maintenance` skill describes the locale rule and the tested options, and no longer says to check `-m` and `-e` only by hand
- [x] `pnpm verify --autostart` passes
