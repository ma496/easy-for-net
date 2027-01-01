# 03: Lay out a whole project through one interface

**What to build:** One layout module turns a template into every file of a generated project, so a test can run the real sequence in one call. It takes the template repository's folder, a target that does not exist yet, the options and the chosen ports. It starts no process, uses no network and probes no port. A developer whose run fails during layout can run the same command again, because the half-made project is removed. A name clash is reported before anything is downloaded. A default generated project contains what it does today. See "Layout", "Command", "Gate and documents" and "Testing Decisions" in `../spec.md`.

**Blocked by:** 02 (Recover from an interrupted or failed download): both restructure the same method.

**Status:** ready-for-agent

Before changing anything, generate a default project from each template and keep both for the comparison below.

Behaviour:

- [x] The command checks the target before asking for the template, picks the ports, calls the cache and then layout, links the skills, creates the repository and first commit, and prints the help
- [x] Layout refuses an existing target and leaves it unchanged
- [x] Layout creates the target, and on failure deletes it and reports the original error
- [x] After layout succeeds the project is never deleted; a skill-link or git failure is still only a warning
- [x] Layout writes the `.slnx` as text, with the same projects and solution folders as today, and the project builds from it
- [x] Default projects made before and after differ only in random passwords and keys and in the solution file's formatting

Tests:

- [x] The fixture copies the working tree by Git's list of tracked and new unignored files. It never reads an ignored file, and skips a listed file deleted from disk
- [x] Each template is laid out once with the default options, and its tests share the result
- [x] They check that expected files exist, and that migrations, left-out skills and the template repository's own workflows do not
- [x] They check that no example marker remains, and no template name outside a short, explicit list of exceptions
- [x] They check that the API's resource files and the web app's locale list name the same locales, and that example pages and their keys are absent
- [x] They check that ports agree across `.env`, the settings and the documents
- [x] They check that the solution file names both projects and both exist
- [x] The project's own agent-setup, guard and conventions tests pass in it, skipped without Node. The test makes the skill link itself
- [x] Failure cleanup and the refused target each have a test
- [x] The hand-built agent-setup sequence, the display-name tests and the copying half of the workflow tests are gone. The check that CI's matrix names every template stays, as do the edge-case tests the spec lists as kept

Gate and documents:

- [x] `pnpm gate --changed` runs the tool tests for a change to any path layout reads: everything under a template's folder and the shared root files it copies, including paths the gate treats as inert
- [x] The time the layout tests add is reported. If the gate is too slow, speed up the C# rewriting before narrowing the watched paths
- [x] The `template-maintenance` skill describes the three modules, the solution file, and what the tool tests and CI cover
- [x] `pnpm verify --autostart` passes
