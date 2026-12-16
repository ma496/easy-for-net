import { strict as assert } from "node:assert";
import { test } from "node:test";
import { RESTART_SENTINEL, restartReason, watchLineEvent } from "../lib/watch-output.mjs";

test("the API's restart sentinel at the start of a line asks for a restart", () => {
  assert.equal(watchLineEvent(`${RESTART_SENTINEL} startup code changed (NotificationsFeature)`), "restart-required");
  assert.equal(watchLineEvent(`\u001b[0m${RESTART_SENTINEL} startup code changed`), "restart-required");
  assert.equal(restartReason(`${RESTART_SENTINEL} startup code changed (NotificationsFeature)`), "startup code changed (NotificationsFeature)");
  assert.equal(restartReason("nothing here"), "");
});

test("a log line that only quotes the sentinel does not restart the API", () => {
  assert.equal(watchLineEvent(`info: GET /api/users?name=${RESTART_SENTINEL}x 404`), null);
  assert.equal(restartReason(`info: GET /${RESTART_SENTINEL} 404`), "");
});

test("dotnet watch's own lines are read as they are worded in .NET 10", () => {
  assert.equal(watchLineEvent("dotnet watch : Building D:\\repo\\src\\backend\\Source\\Backend.csproj ..."), "build-started");
  assert.equal(watchLineEvent("dotnet watch : Build succeeded: D:\\repo\\src\\backend\\Source\\Backend.csproj"), "build-succeeded");
  assert.equal(watchLineEvent("dotnet watch : File updated: .\\src\\backend\\Source\\Program.cs"), "files-changed");
  assert.equal(watchLineEvent("dotnet watch : Files updated: .\\a.cs, .\\b.cs"), "files-changed");
  assert.equal(watchLineEvent("dotnet watch : [Backend (net10.0)] Hot reload succeeded."), "hot-reload-succeeded");
  // A comment-only save: nothing to apply, and the running API is as current as after an applied edit.
  assert.equal(watchLineEvent("dotnet watch : No C# changes to apply."), "hot-reload-succeeded");
});

test("dotnet watch's own lines are read as they are worded in .NET 11", () => {
  // An applied edit (a comment that moves code lines counts as one) is worded this way…
  assert.equal(watchLineEvent("dotnet watch : C# and Razor changes applied in 3812ms."), "hot-reload-succeeded");
  // …and a save that changes no code this way.
  assert.equal(watchLineEvent("dotnet watch : No managed code changes to apply."), "hot-reload-succeeded");
  assert.equal(watchLineEvent("dotnet watch 🔥 C# and Razor changes applied in 12ms."), "hot-reload-succeeded");
  assert.equal(watchLineEvent("dotnet watch : File updated: .\\src\\backend\\Source\\Program.cs"), "files-changed");
});

test("colour codes and the emoji spelling do not hide a line", () => {
  assert.equal(watchLineEvent("\u001b[32mdotnet watch : Build succeeded: x.csproj\u001b[0m"), "build-succeeded");
  assert.equal(watchLineEvent("dotnet watch 🔥 [Backend (net10.0)] Hot reload succeeded."), "hot-reload-succeeded");
});

test("lines that are not dotnet watch's say nothing, even when they use its words", () => {
  assert.equal(watchLineEvent("info: Build succeeded in the user's log message"), null);
  assert.equal(watchLineEvent("Now listening on: http://localhost:5000"), null);
  assert.equal(watchLineEvent("dotnet watch : Restart is needed to apply the changes."), null);
  assert.equal(watchLineEvent("dotnet watch : Press Ctrl+R to restart."), null);
  assert.equal(watchLineEvent("dotnet watch : No changes applied."), null);
  assert.equal(watchLineEvent(""), null);
  assert.equal(watchLineEvent(undefined), null);
});
