import { strict as assert } from "node:assert";
import { test } from "node:test";
import { descendantsOf } from "../lib/proc.mjs";

const node = (script) => ["-e", script];

test("descendants are found through every generation, and only below the root", () => {
  const table = [
    [10, 1],
    [11, 10],
    [12, 11],
    [13, 10],
    [20, 1],
  ];
  assert.deepEqual(descendantsOf(table, 10), [11, 13, 12]);
  assert.deepEqual(descendantsOf(table, 20), []);
});

test("a table that loops back on itself is walked once", () => {
  assert.deepEqual(descendantsOf([[2, 1], [1, 2]], 1), [2]);
});

