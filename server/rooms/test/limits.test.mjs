// node --test server/rooms/test/limits.test.mjs
import assert from "node:assert/strict";
import { after, mock, test } from "node:test";
import { start } from "../src/node.js";

// The limits count by the minute. It must not change in the middle of a test.
mock.timers.enable({ apis: ["Date"], now: Date.now() });

const PER_DAY = 1000;
const { server, port, database } = await start({ host: "127.0.0.1", trustProxy: true, perDay: PER_DAY });
after(() => server.close());

const call = (action, body, address) =>
  fetch(`http://127.0.0.1:${port}/api/${action}`, { method: "POST", body: JSON.stringify(body), headers: { "X-Forwarded-For": address } });
const many = async (count, address) => {
  const seen = {};
  for (let i = 0; i < count; i++) {
    const { status } = await call("list", { version: 1 }, address(i));
    seen[status] = (seen[status] ?? 0) + 1;
  }
  return seen;
};

test("one address gets a part of the day, all together no more than the day", async () => {
  // Two minutes' worth from one address, without waiting for the second one: 150 pass, the limit of a minute stops the rest.
  assert.deepEqual(await many(160, () => "192.0.2.1"), { 200: 150, 429: 10 });
  const passed = (await many(1200, (i) => `198.51.100.${i % 250}`))[200];
  assert.ok(Math.abs(passed + 150 - PER_DAY) <= 1, `${passed + 150} of ${PER_DAY}`);
  const refused = await call("open", { version: 1 }, "203.0.113.1");
  assert.equal(refused.status, 503);
  assert.ok(Number(refused.headers.get("Retry-After")) > 0);
  // Written down, so that a service that starts again knows it. The last few may only be in memory.
  const written = database.prepare("SELECT requests FROM usage WHERE who = ''").get().requests;
  assert.ok(written > PER_DAY - 20 && written <= PER_DAY, String(written));
  // Whoever is refused does not reach the database.
  const before = database.prepare("SELECT total_changes() AS n").get().n;
  await many(50, (i) => `203.0.113.${i}`);
  assert.equal(database.prepare("SELECT total_changes() AS n").get().n, before);
});

test("a host asks less often once half of the day is used", async () => {
  const { handle } = await import("../src/service.js?half");
  const store = { query: async (sql, params = []) => database.prepare(sql).all(...params), batch: async (list) => list.map(([sql, params = []]) => ({ rows: database.prepare(sql).all(...params) })) };
  database.exec("DELETE FROM usage");
  const ask = async (action, body, address = "192.0.2.7") => (await handle(new Request(`http://rooms/api/${action}`, { method: "POST", body: JSON.stringify(body) }), store, address, 100)).json();
  const room = await ask("open", { version: 1 });
  assert.equal((await ask("wait", room)).pause, 2);
  database.exec("UPDATE usage SET requests = 60 WHERE who = ''");
  let pause;
  for (let i = 0; i < 18; i++) pause = (await ask("wait", room)).pause;
  assert.equal(pause, 2);
  assert.equal((await ask("wait", room, "192.0.2.8")).pause, 4);
  database.exec("UPDATE open_rooms SET opened = opened - 3600000");
  assert.equal((await ask("wait", room, "192.0.2.8")).pause, 20);
});
