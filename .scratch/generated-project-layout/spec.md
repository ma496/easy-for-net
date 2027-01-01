# Separate laying out a generated project from fetching the template

Status: ready-for-agent

Terms (**template**, **template repository**, **generated project**, **layout**) are defined in `GLOSSARY.md`.

## Problem Statement

One method of the `dotnet efn` CLI fetches the template repository, copies files, runs rewrites that depend on
their order, runs external commands and prints help. Because it shells out, it has no unit test. Tests call its
helpers one at a time, and one test rebuilds part of the sequence by hand, so the real order is exercised only
in CI, and there only with the default options: never with `-m true` or `-e true`, and never on a failure.

Developers creating a project also meet these faults. All but the last were reproduced by running the tool:

1. A run killed while cloning leaves a broken cached template repository. Every later run of that version trusts
   it and stops with "The template 'multi-tenant' is not in version …" until the folder is deleted by hand.
2. When generation fails after this run made the clone, the good clone is deleted and the half-made project is
   kept. The retry clones again, then stops with "already exists".
3. A project named `true` or `null` gets a JSON boolean or null as its name in both `package.json` files and in
   `agentic.config.json`. One named `nan` or `infinity` crashes the tool and leaves a half-made project.
4. The locales removed from a single-language project are a hard-coded list. It matches the shipped files today,
   but a new locale can be forgotten. A reshaped locale line in the web configuration is skipped silently.

## Solution

Split the work in three: a **template cache** that returns a complete template repository on disk, a **layout**
that turns one of its templates into the complete files of a generated project without starting a process, and
the **command** that joins them and does everything else. Fix the four faults on the way. Test layout as a whole,
on the real templates, with the default options and with both options on.

A default generated project contains what it does today.

## User Stories

1. As a developer creating a project, I want a run after an interrupted download to work, so that I never have to find and delete a hidden cache folder.
2. As a developer creating a project, I want a failed checkout to leave nothing that looks like a cached version, so that the next run starts clean.
3. As a developer creating a project, I want a good download kept when a later step fails, so that my retry does not clone again.
4. As a developer creating a project, I want a half-made project removed when its layout fails, so that I can run the same command again.
5. As a developer creating a project, I want an existing folder with that name reported before anything is downloaded, so that I do not wait to be refused.
6. As a developer creating a project, I want an existing folder of mine never deleted or changed, so that a name clash costs me nothing.
7. As a developer creating a project, I want a finished project kept when linking skills or the first commit fails, so that a warning never costs me the project.
8. As a developer creating a project, I want names such as `true`, `null`, `nan` and `infinity` to work, so that no valid name breaks my project.
9. As a developer creating a single-language project, I want only English resources and only the English route, so that the API and the web app agree.
10. As a developer creating a multi-language project, I want every shipped locale in both the API and the web app, so that each language works.
11. As a developer asking for the examples, I want the example pages, their navigation and their translations, with no marker left in the code.
12. As a developer not asking for the examples, I want no page, entry or translation key left behind.
13. As a developer with services already running, I want the chosen ports to agree in `.env`, the settings and the documents, so that the project starts as generated.
14. As a developer, I want a solution file that names the API and test projects, so that I can build straight away.
15. As a developer without Git or Node on my machine but with the template already cached, I want the project still created, with a warning about what was skipped.
16. As a maintainer, I want to lay out a project in a test by calling one interface, so that the real order is what gets tested.
17. As a maintainer, I want layout tested against my uncommitted template edits, so that I see a break before I commit.
18. As a maintainer, I want those tests never to read git-ignored files, so that my secrets are not copied.
19. As a maintainer, I want both templates tested with the default options and with both options on, so that `-m` and `-e` cannot break unseen.
20. As a maintainer adding a locale, I want single-language projects to drop it with no change to the generator.
21. As a maintainer reshaping the web locale configuration, I want generation to fail with a clear message, so that the mismatch is not shipped.
22. As a maintainer, I want cache failures tested without the network, so that the tests are fast and reliable.
23. As a maintainer, I want the changed-files gate to run the layout tests when I edit a template, so that I find out before the pull request.
24. As a maintainer, I want CI's way of seeding the cache to keep working, so that it still tests the commit under review.
25. As a maintainer, I want one place that knows how a template becomes a project, so that a change to the sequence is made once.

## Implementation Decisions

### Template cache

- Takes a version and a repository address, and returns the path of a complete template repository. Only this module clones and checks out.
- Clones and checks out into a temporary sibling folder, then renames it to the version. So an existing version folder means a complete one, and existence stays the only check.
- No marker file: CI and the documented local steps seed the cache by cloning straight into the version folder, and must keep working.
- On a clone or checkout failure it tries to remove the temporary folder. One left by a killed run is harmless.
- If another run finishes the same version first, its folder is used.
- Nothing after this module deletes a cached version.

### Layout

- Takes the template repository's folder, a target that does not exist yet, the options (name, template, multi-language, examples) and the chosen ports. It produces every file of the generated project, the solution file included.
- It starts no process, uses no network and probes no port. Its other inputs are the files embedded in the tool (`AGENTS.md`, `README.md`, `CLAUDE.md`, `dependabot.yml`). Passwords and keys are still generated at random inside it.
- It refuses a target that exists, without touching it. It creates the target itself, and deletes it if layout then fails, reporting the original error.
- It writes the `.slnx` as text, in place of the three `dotnet` calls. The file names the API and test projects in the same solution folders as today.
- The order of the steps is private to the module. The existing helpers may stay as internal seams for their edge-case tests.

### Command

- Checks the target before asking for the template, picks the ports, calls the cache and then layout, links the skills, creates the repository and first commit, and prints the help.
- Once layout succeeds the project is never deleted: a skill-link or git failure stays a warning.
- A killed run can still leave a partial project folder. This is accepted over building elsewhere and moving the result.

### Rewrites

- The JSON updater always writes the string it is given. Type guessing is removed: every caller passes a string and wants one. No project name is banned.
- For a single-language project, every shipped resource file but English is deleted, whatever the others are. If the locale list in the web configuration cannot be found, generation fails with a message naming the file.

### Gate and documents

- The changed-files gate runs the tool tests for any change under a template's folder. By the gate's own rule, that a step watches every path able to break it, this includes the shared root files layout copies. Check how it treats paths it lists as inert.
- Update the `template-maintenance` skill where it describes the generator's structure, the cache, locale filtering, the solution file, and what the tool tests and CI cover.

## Testing Decisions

- A good test crosses a module's interface and checks the files that result, not which helper ran. Two seams: the template cache and layout. The command is left to the existing CI workflow, which also remains the proof that a project builds and runs.
- **Layout fixture:** the real working tree, copied by Git's list of tracked and new unignored files. This includes uncommitted edits and never reads an ignored file. A listed file deleted from disk is skipped.
- **Combinations:** each template with the default options, and with multi-language and examples both on. Four layouts, each made once and shared by its tests. The second pair uses non-default ports.
- **Rules, not a saved copy of the output:**
  - Expected files exist. Migrations, left-out skills and the template repository's own workflows do not.
  - No example marker remains. No template name remains outside a short, explicit list of exceptions. Known today: the credit in the README, a `.gitignore` entry, some C# string constants, and fixtures in the scripts' own tests.
  - The API's resource files and the web app's locale list name the same locales.
  - Example pages and their keys are present or absent as asked.
  - Ports agree across `.env`, the settings and the documents.
  - The solution file names both projects, and both exist.
  - The project's own agent-setup, guard and conventions tests pass, skipped without Node as today. The test makes the skill link itself, since layout does not.
- **Separate layout tests:** a project named `true` gets string names; a failing layout leaves no target and reports the cause; an existing target is refused and left unchanged; a missing locale list fails.
- **Template cache tests** use a small local Git repository and no network: a good fetch; a failed clone and a missing version, each leaving no version folder; an existing version reused without fetching; leftovers of an interrupted run not trusted.
- **JSON updater:** `true`, `null`, `nan`, `infinity` and digits are all written as strings.
- **Replaced:** the hand-built sequence in the agent-setup test, the display-name tests, and the copying half of the workflow tests. Keep the check that CI's matrix names every template.
- **Kept:** edge-case tests for example markers, example keys, `.env`, settings, ports, namespaces, the overlay and `apps`, whose cases the real templates do not contain.
- Prior art: the agent-setup test lays out part of a real template and runs the project's own tests in it; the settings tests find the real template above the test output folder.

## Out of Scope

- A CI job that builds a project made with `-m true -e true`.
- Repairing broken caches left by already released versions. Each new version uses a new folder.
- Faster C# rewriting, unless the gate proves too slow. Then speed it up before narrowing the watched paths.
- New CLI options, or any change to what a default project contains.

## Further Notes

- Measured on one 8-core machine: a full run took 24 seconds, most of it in the customizing step, which includes the C# rewriting. Copying the 2,971 tracked files took about 1 second. The 88 tool tests take about 5 seconds today. The cost of the four layouts has not been measured.
- Both templates were generated once with `-m true -e true`: no markers were left and all eight locales were kept. Those projects were not built.
- Not reproduced: on Windows, Git marks its object files read-only, so deleting a failed clone may itself fail. The rename makes that harmless, because the leftover never has the version's name.
- Before the refactor, generate a default project from each template and compare it with one made afterwards. Only random passwords, keys and the solution file's formatting should differ.
- No ADR: every decision here is easy to reverse.
