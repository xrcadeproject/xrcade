// node --test server/rooms/test/rooms.test.mjs
// With ROOMS_URL=<address> it tests a service that already runs, for example that of "npx wrangler dev".
import assert from "node:assert/strict";
import { after, beforeEach, mock, test } from "node:test";
import { start } from "../src/node.js";

// The limits count by the minute. It must not change in the middle of a test.
mock.timers.enable({ apis: ["Date"], now: Date.now() });

const own = process.env.ROOMS_URL ? null : await start({ host: "127.0.0.1", trustProxy: true });
const url = process.env.ROOMS_URL ?? `http://127.0.0.1:${own.port}`;
after(() => own?.server.close());

// Every test is another player, so that they do not use up each other's limits.
let player = 1;
beforeEach(() => player++);
const call = async (action, body, address = `192.0.2.${player}`) => {
  const answer = await fetch(`${url}/api/${action}`, { method: "POST", body: typeof body === "string" ? body : JSON.stringify(body), headers: { "X-Forwarded-For": `203.0.113.7, ${address}` } });
  return { status: answer.status, ...(await answer.json()) };
};

test("a guest with the code gets the host's answer, once", async () => {
  const room = await call("open", { version: 2 });
  assert.match(room.code, /^\d{8}$/);
  const ask = await call("ask", { code: room.code, version: 2, offer: "offer" });
  assert.deepEqual(await call("result", { id: ask.id }), { status: 200 });
  const waiting = await call("wait", room);
  assert.deepEqual(waiting.asks, [{ id: ask.id, offer: "offer" }]);
  assert.equal(waiting.pause, 2);
  assert.deepEqual((await call("wait", room)).asks, []);
  await call("answer", { ...room, id: ask.id, answer: "answer" });
  assert.equal((await call("result", { id: ask.id })).answer, "answer");
  assert.equal((await call("result", { id: ask.id })).status, 404);
});

test("only the host can answer, read guests or close", async () => {
  const room = await call("open", { version: 2 });
  const ask = await call("ask", { code: room.code, version: 2, offer: "offer" });
  const wrong = { code: room.code, key: "guess" };
  assert.equal((await call("wait", wrong)).status, 404);
  assert.equal((await call("answer", { ...wrong, id: ask.id, answer: "x" })).status, 404);
  await call("close", wrong);
  assert.equal((await call("wait", room)).asks.length, 1);
  await call("close", room);
  assert.equal((await call("ask", { code: room.code, version: 2, offer: "offer" })).status, 404);
  assert.equal((await call("result", { id: ask.id })).status, 404);
});

test("a host cannot answer a guest of another room", async () => {
  const one = await call("open", { version: 2 }), two = await call("open", { version: 2 });
  const ask = await call("ask", { code: one.code, version: 2, offer: "offer" });
  await call("answer", { ...two, id: ask.id, answer: "x" });
  assert.deepEqual(await call("result", { id: ask.id }), { status: 200 });
});

test("another version is refused", async () => {
  const room = await call("open", { version: 2 });
  assert.equal((await call("ask", { code: room.code, version: 3, offer: "offer" })).status, 409);
});

test("guessing codes ends, for this address only", { skip: !own && "needs several addresses" }, async () => {
  for (let i = 0; i < 30; i++) assert.equal((await call("ask", { code: "x", version: 2, offer: "o" }, "192.0.2.99")).status, 404);
  const room = await call("open", { version: 2 });
  assert.equal((await call("ask", { code: room.code, version: 2, offer: "o" }, "192.0.2.99")).status, 429);
  assert.equal((await call("ask", { code: room.code, version: 2, offer: "o" })).status, 200);
});

test("old rooms and offers are gone", { skip: !own && "needs the database" }, async () => {
  const room = await call("open", { version: 2 });
  const ask = await call("ask", { code: room.code, version: 2, offer: "offer" });
  own.database.exec("UPDATE open_rooms SET seen = seen - 61000; UPDATE asks SET at = at - 61000");
  assert.equal((await call("wait", room)).status, 404);
  assert.equal((await call("result", { id: ask.id })).status, 404);
  await call("open", { version: 2 });
  assert.equal(own.database.prepare("SELECT COUNT(*) AS n FROM asks").get().n, 0);
});

test("a room shows in the list only while its host wants it", async () => {
  const room = await call("open", { version: 7 });
  const list = async (version = 7) => (await call("list", { version })).rooms;
  await call("wait", room);
  assert.deepEqual(await list(), []);
  await call("wait", { ...room, listed: { name: " An\u202ena\n", players: 2, cabinets: ["WACVR", 5, "x".repeat(99)] } });
  assert.deepEqual(await list(), [{ code: room.code, name: "Anna", players: 2, cabinets: ["WACVR", "5", "x".repeat(40)], locked: false }]);
  assert.deepEqual(await list(8), []);
  assert.equal((await call("list", {})).status, 400);
  await call("wait", { code: room.code, key: "guess", listed: null });
  assert.equal((await list()).length, 1);
  await call("wait", { ...room, listed: { name: "", players: 99, cabinets: "no", locked: true } });
  assert.deepEqual(await list(), [{ code: room.code, name: "Player", players: 8, cabinets: [], locked: true }]);
  await call("wait", { ...room, listed: null });
  assert.deepEqual(await list(), []);
  await call("wait", { ...room, listed: { name: "a", players: 1, cabinets: [] } });
  await call("close", room);
  assert.deepEqual(await list(), []);
});

test("nonsense is refused", async () => {
  for (const body of ["", "[", "null", "3", "{}", '{"code":{},"key":[],"offer":5,"version":2}'])
    for (const action of ["wait", "ask", "answer", "result"]) assert.ok((await call(action, body)).status >= 400, `${action} ${body}`);
  assert.equal((await call("open", { version: "2" })).status, 400);
  assert.equal((await call("open", "x".repeat(20_000))).status, 413);
  assert.equal((await call("constructor", {})).status, 404);
  assert.equal((await fetch(`${url}/api/open`)).status, 405);
});

test("the page says that the service runs", async () => {
  const page = await fetch(url);
  assert.equal(page.status, 200);
  assert.match(await page.text(), /XRCade rooms/);
  assert.equal((await fetch(`${url}/src/service.js`)).status, 404);
});

test("one address cannot ask without end", { skip: !own && "needs several addresses" }, async () => {
  const all = await Promise.all(Array.from({ length: 170 }, () => call("list", { version: 2 }, "198.51.100.1")));
  assert.equal(all.filter((a) => a.status === 200).length, 150);
  assert.equal(all.filter((a) => a.status === 429).length, 20);
  assert.equal((await call("list", { version: 2 })).status, 200);
});
