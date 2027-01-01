import { strict as assert } from "node:assert";
import { test } from "node:test";
import { isRecordedApiProcess, matchApiProcesses, matchWatchHosts, parseProcessList } from "../lib/api-process.mjs";

const pids = (r) => r.map((p) => p.pid);

test("the apphost running from this checkout's bin directory is matched, however the path is spelled", () => {
  const listing = [
    { pid: 10, exe: "D:\\Projects\\app\\src\\backend\\Source\\bin\\Debug\\net10.0\\Backend.exe", commandLine: "" },
    { pid: 11, exe: "C:\\Program Files\\dotnet\\dotnet.exe", commandLine: "dotnet run --project src/backend/Source" },
  ];
  const r = matchApiProcesses(listing, "d:/projects/app/src/backend/Source/bin", { windows: true, selfPid: 1 });
  assert.deepEqual(pids(r), [10]);
});

test("dotnet running the API's dll is matched", () => {
  const listing = [
    { pid: 20, exe: "", commandLine: 'dotnet "/repo/src/backend/Source/bin/Debug/net10.0/Backend.dll"' },
    { pid: 21, exe: "", commandLine: "/repo/src/backend/Source/bin/Debug/net10.0/Backend --urls http://localhost:5000" },
  ];
  const r = matchApiProcesses(listing, "/repo/src/backend/Source/bin", { windows: false, selfPid: 1 });
  assert.deepEqual(pids(r), [20, 21]);
});

test("another checkout's API, a test host and this process are left alone", () => {
  const listing = [
    { pid: 30, exe: "", commandLine: "/other/src/backend/Source/bin/Debug/net10.0/Backend" },
    { pid: 31, exe: "", commandLine: "dotnet exec /repo/src/backend/Tests/bin/Debug/net10.0/testhost.dll" },
    { pid: 32, exe: "", commandLine: "node scripts/stop-api.mjs /repo/src/backend/Source/bin/" },
    { pid: 33, exe: "", commandLine: "/repo/src/backend/Source/binaries/tool" },
  ];
  const r = matchApiProcesses(listing, "/repo/src/backend/Source/bin", { windows: false, selfPid: 32 });
  assert.deepEqual(pids(r), []);
});

test("case matters on POSIX and not on Windows", () => {
  const listing = [{ pid: 40, exe: "", commandLine: "/Repo/src/backend/Source/bin/Debug/Backend" }];
  assert.deepEqual(pids(matchApiProcesses(listing, "/repo/src/backend/Source/bin", { windows: false, selfPid: 1 })), []);
  assert.deepEqual(pids(matchApiProcesses(listing, "/repo/src/backend/Source/bin", { windows: true, selfPid: 1 })), [40]);
});

test("a dotnet watch host of this checkout's project is matched, as launched and as it runs", () => {
  const listing = [
    { pid: 50, exe: "C:\\Program Files\\dotnet\\dotnet.exe", commandLine: '"C:\\Program Files\\dotnet\\dotnet.exe" watch --project D:\\Projects\\app\\src\\backend\\Source --non-interactive' },
    {
      pid: 51,
      exe: "",
      commandLine:
        '"C:\\Program Files\\dotnet\\dotnet.exe" "C:\\Program Files\\dotnet\\sdk\\10.0.103\\DotnetTools\\dotnet-watch\\10.0.103\\tools\\net10.0\\any\\dotnet-watch.dll" --project D:\\Projects\\app\\src\\backend\\Source',
    },
    { pid: 52, exe: "", commandLine: 'C:\\WINDOWS\\system32\\cmd.exe /d /s /c "dotnet watch --project "D:\\Projects\\app\\src\\backend\\Source" --non-interactive"' },
  ];
  const r = matchWatchHosts(listing, "d:/projects/app/src/backend/Source", { windows: true, selfPid: 1 });
  assert.deepEqual(pids(r), [50, 51, 52]);
});

test("a plain dotnet run, another checkout's watch host, a sibling project and this process are not matched as watch hosts", () => {
  const listing = [
    { pid: 60, exe: "", commandLine: "dotnet run --project /repo/src/backend/Source --no-launch-profile" },
    { pid: 61, exe: "", commandLine: "dotnet watch --project /other/src/backend/Source" },
    { pid: 62, exe: "", commandLine: "dotnet watch --project /repo/src/backend/SourceGenerators" },
    { pid: 63, exe: "", commandLine: "dotnet test --project /repo/src/backend/Tests --watchdog /repo/src/backend/Source" },
    // A copy whose path merely ends the same way.
    { pid: 65, exe: "", commandLine: "dotnet watch --project /mnt/backup/repo/src/backend/Source" },
    { pid: 64, exe: "", commandLine: "dotnet watch --project /repo/src/backend/Source" },
  ];
  assert.deepEqual(pids(matchWatchHosts(listing, "/repo/src/backend/Source", { windows: false, selfPid: 64 })), []);
});

test("a watch host's directory is compared with its case on POSIX and without it on Windows", () => {
  const listing = [{ pid: 70, exe: "", commandLine: "dotnet watch --project /Repo/src/backend/Source" }];
  assert.deepEqual(pids(matchWatchHosts(listing, "/repo/src/backend/Source", { windows: false, selfPid: 1 })), []);
  assert.deepEqual(pids(matchWatchHosts(listing, "/repo/src/backend/Source", { windows: true, selfPid: 1 })), [70]);
});

test("a recorded API is still this checkout's launcher, by its absolute path or the relative one a configured command uses", () => {
  const p = (commandLine) => ({ pid: 80, exe: "", commandLine });
  assert.equal(isRecordedApiProcess(p('"C:\\Program Files\\nodejs\\node.exe" D:\\Projects\\app\\scripts\\serve-api.mjs --watch'), "d:/projects/app", { windows: true }), true);
  assert.equal(isRecordedApiProcess(p("node scripts/serve-api.mjs"), "/repo", { windows: false }), true);
  assert.equal(isRecordedApiProcess(p("node ./scripts/serve-api.mjs"), "/repo", { windows: false }), true);
  assert.equal(isRecordedApiProcess(p('dotnet "/repo/.agent-runs/api-bin/beta/Backend.dll" --urls http://localhost:5002'), "/repo", { windows: false }), true);
  assert.equal(isRecordedApiProcess(p('dotnet "D:\\Projects\\app\\.agent-runs\\api-bin\\app\\Backend.dll" --urls http://localhost:5002'), "d:/projects/app", { windows: true }), true);
});

test("a pid since taken by something else, or another checkout's launcher, is not the recorded API", () => {
  const p = (commandLine) => ({ pid: 81, exe: "", commandLine });
  assert.equal(isRecordedApiProcess(p("C:\\Program Files\\Code\\Code.exe --type=renderer"), "d:/projects/app", { windows: true }), false);
  assert.equal(isRecordedApiProcess(p("node /other/scripts/serve-api.mjs"), "/repo", { windows: false }), false);
  assert.equal(isRecordedApiProcess(p("node /repo/scripts/serve-api.mjs.bak"), "/repo", { windows: false }), false);
  assert.equal(isRecordedApiProcess(p("dotnet /repo/src/backend/Source/bin/Debug/net10.0/Backend.dll"), "/repo", { windows: false }), false);
  assert.equal(isRecordedApiProcess(p("dotnet /backup/repo/.agent-runs/api-bin/app/Backend.dll"), "/repo", { windows: false }), false);
  assert.equal(isRecordedApiProcess(undefined, "/repo", { windows: false }), false);
});

test("a process that only waits for its exit to be read is not listed, one whose other threads still run is, as exiting", () => {
  const listing = parseProcessList(`
      1     0     1 Ss   /sbin/init splash
     90     1    90 Z    [node] <defunct>
     91     1    91 Zs   [node] <defunct>
     92     1    92 Zl   [node] <defunct>
     93     1    92 Zsl  [node] <defunct>
     94     1    94 Sl+  node /repo/scripts/serve-api.mjs --app a
  `);
  assert.deepEqual(listing.map((p) => [p.pid, p.exiting]), [[1, false], [92, true], [93, true], [94, false]]);
  assert.deepEqual(listing[3], { pid: 94, ppid: 1, pgid: 94, exe: "", commandLine: "node /repo/scripts/serve-api.mjs --app a", exiting: false });
});
