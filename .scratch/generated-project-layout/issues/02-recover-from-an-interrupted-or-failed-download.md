# 02: Recover from an interrupted or failed download

**What to build:** After a download of the template repository is killed or fails, running the same command again works, and a good download is never thrown away because a later step failed. The template cache becomes its own module: given a version and a repository address, it returns the path of a complete template repository. It clones and checks out in a temporary sibling folder, then renames it to the version, so an existing version folder is always complete. See "Template cache" in `../spec.md`.

**Blocked by:** None (can start immediately).

**Status:** ready-for-agent

- [ ] Only this module clones and checks out, and the command gets the template repository through it
- [ ] Nothing after this module deletes a cached version
- [ ] Tests use a small local Git repository and no network
- [ ] Tests cover a good fetch, and an existing version reused without fetching
- [ ] Tests cover a failed clone and a missing version, each leaving no version folder
- [ ] A test shows that the leftovers of an interrupted run are not trusted and do not stop the next run
- [ ] When another run finishes the same version first, its folder is used
- [ ] Cloning straight into the version folder still seeds the cache, as CI and the documented local steps do; there is no marker file
- [ ] A cached version still works on a machine without Git
- [ ] The `template-maintenance` skill describes the new cache behaviour
- [ ] The tool tests pass
