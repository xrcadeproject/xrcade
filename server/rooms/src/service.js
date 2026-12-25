// Introduces two XRCades to each other. A host opens a room and gets a code. A guest who knows the code
// leaves an offer, the host answers it. After that both PCs talk directly and this service is out.
// Nothing is kept longer than a few minutes. A host can also show the room in a list that everybody can read.
//
// This file runs anywhere. cloudflare.js and node.js give it a store, which is SQLite behind two functions:
//   query(sql, params) returns the rows, batch([[sql, params], ...]) runs several statements in one transaction.

const ROOM_MS = 60_000; // A host that has not asked for this long is gone.
const SEEN_MS = 15_000; // How exactly "seen" is kept. Free plans count every write.
const ASK_MS = 60_000;
const TRY_MS = 600_000;
const MOST_TRIES = 30; // Wrong codes from one address in TRY_MS.
const MOST_ROOMS = 10; // Open rooms from one address.
const MOST_OPEN = 500; // Open rooms in all.
const MOST_ASKS = 16; // Waiting guests of one room.
const LONGEST = 8_000;
const MOST_LISTED = 100;
const MOST_CABINETS = 8;

const DAY_MS = 86_400_000;
const PER_MINUTE = 150; // Requests from one address. Two PCs behind one router need about 80 at most.
const SHARE = 0.2; // Part of a day's requests that one address may use.
const COUNT_EVERY = 20; // Requests are counted in memory and written down in groups of this size.
const MOST_KNOWN = 5_000; // Addresses in memory.

const ready = new WeakMap();

const reply = (body, status = 200, headers = {}) => Response.json(body, { status, headers: { "Cache-Control": "no-store", ...headers } });
const refuse = (error, status, seconds) => reply({ error }, status, seconds ? { "Retry-After": String(Math.ceil(seconds)) } : {});
const isText = (value) => typeof value === "string" && value.length > 0 && value.length <= LONGEST;

function digits(count) {
  // Bytes from 250 on would make the low digits more likely.
  let code = "";
  while (code.length < count)
    for (const byte of crypto.getRandomValues(new Uint8Array(count))) if (byte < 250 && code.length < count) code += byte % 10;
  return code;
}

const secret = () => crypto.randomUUID() + crypto.randomUUID();

async function hash(text) {
  const bytes = new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text)));
  return Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
}

// ---- the limits of a day ----------------------------------------------------
// Whoever runs the service may pay for every request, so it stops by itself long before that. A refused request
// does not touch the database.

let usage = { day: -1 };
let minute = { at: -1, counts: new Map() };

function overMinute(now, who) {
  const at = Math.floor(now / 60_000);
  if (minute.at !== at || minute.counts.size > MOST_KNOWN) minute = { at, counts: new Map() };
  const count = (minute.counts.get(who) ?? 0) + 1;
  minute.counts.set(who, count);
  return count > PER_MINUTE;
}

const overDay = (who, perDay) => usage.total >= perDay || (usage.known.get(who) ?? 0) >= perDay * SHARE;

async function count(db, now, who, perDay) {
  const day = Math.floor(now / DAY_MS);
  if (usage.day !== day) usage = { day, total: 0, known: new Map(), waiting: new Map(), pending: 0, read: false };
  if (overDay(who, perDay)) return true;
  usage.total++;
  usage.known.set(who, (usage.known.get(who) ?? 0) + 1);
  usage.waiting.set(who, (usage.waiting.get(who) ?? 0) + 1);
  usage.pending++;
  if (usage.read && usage.pending < COUNT_EVERY) return false;
  // Written down, because the memory is gone whenever the service rests, and there can be several of it.
  const mine = usage, write = [...mine.waiting, ["", mine.pending]];
  Object.assign(mine, { waiting: new Map(), pending: 0, read: true });
  const rows = await db.batch(write.map(([name, n]) => [
    "INSERT INTO usage (day, who, requests) VALUES (?, ?, ?) ON CONFLICT (day, who) DO UPDATE SET requests = requests + excluded.requests RETURNING who, requests", [day, name, n]]));
  if (mine.known.size > MOST_KNOWN) mine.known.clear();
  for (const { rows: [row] } of rows) {
    if (row.who === "") mine.total = Math.max(mine.total, row.requests);
    else mine.known.set(row.who, Math.max(mine.known.get(row.who) ?? 0, row.requests));
  }
  return overDay(who, perDay);
}

/** Seconds until a host should ask again. Friends usually come soon after a room was opened. */
function pause(age, perDay) {
  const usual = age < 5 * 60_000 ? 2 : age < 30 * 60_000 ? 5 : 10;
  return usage.total > perDay / 2 ? usual * 2 : usual;
}

// ---- the rooms --------------------------------------------------------------

async function prepare(db) {
  await db.query("CREATE TABLE IF NOT EXISTS usage (day INTEGER NOT NULL, who TEXT NOT NULL, requests INTEGER NOT NULL, PRIMARY KEY (day, who)) WITHOUT ROWID");
  await db.query("CREATE TABLE IF NOT EXISTS open_rooms (code TEXT PRIMARY KEY, secret TEXT NOT NULL, version INTEGER NOT NULL, owner TEXT NOT NULL, opened INTEGER NOT NULL, seen INTEGER NOT NULL)");
  await db.query("CREATE TABLE IF NOT EXISTS asks (id TEXT PRIMARY KEY, code TEXT NOT NULL, offer TEXT NOT NULL, answer TEXT, taken INTEGER NOT NULL DEFAULT 0, at INTEGER NOT NULL)");
  await db.query("CREATE TABLE IF NOT EXISTS tries (who TEXT NOT NULL, at INTEGER NOT NULL)");
  await db.query("CREATE TABLE IF NOT EXISTS shown (code TEXT PRIMARY KEY, name TEXT NOT NULL, players INTEGER NOT NULL, cabinets TEXT NOT NULL, locked INTEGER NOT NULL)");
  await db.query("CREATE INDEX IF NOT EXISTS asks_code ON asks (code)");
}

const clean = (db, now) => db.batch([
  ["DELETE FROM open_rooms WHERE seen < ?", [now - ROOM_MS]],
  ["DELETE FROM asks WHERE at < ?", [now - ASK_MS]],
  ["DELETE FROM shown WHERE code NOT IN (SELECT code FROM open_rooms)"],
  ["DELETE FROM tries WHERE at < ?", [now - TRY_MS]],
  ["DELETE FROM usage WHERE day < ?", [Math.floor(now / DAY_MS)]],
]);

// Shown to strangers: one line, no control characters or marks that turn the direction of the text.
const line = (value, longest) => String(value ?? "").replace(/[\p{C}\p{Zl}\p{Zp}]/gu, "").trim().slice(0, longest);

const actions = {
  async open(db, body, now, who) {
    if (!Number.isInteger(body.version)) return refuse("bad request", 400);
    await clean(db, now);
    const [open] = await db.query("SELECT COUNT(*) AS n, COALESCE(SUM(owner = ?), 0) AS mine FROM open_rooms", [who]);
    if (open.mine >= MOST_ROOMS) return refuse("too many rooms", 429, 60);
    if (open.n >= MOST_OPEN) return refuse("full", 503, 300);
    for (let i = 0; i < 5; i++) {
      const code = digits(8), key = secret();
      const made = await db.query("INSERT INTO open_rooms (code, secret, version, owner, opened, seen) VALUES (?, ?, ?, ?, ?, ?) ON CONFLICT DO NOTHING RETURNING code",
        [code, await hash(key), body.version, who, now, now]);
      if (made.length) return reply({ code, key });
    }
    return refuse("no free code", 503);
  },

  // Rooms whose hosts want them to be found.
  async list(db, body, now) {
    if (!Number.isInteger(body.version)) return refuse("bad request", 400);
    const rooms = await db.query("SELECT shown.code, name, players, cabinets, locked FROM shown JOIN open_rooms ON open_rooms.code = shown.code WHERE version = ? AND seen >= ? ORDER BY players DESC, seen DESC LIMIT ?",
      [body.version, now - ROOM_MS, MOST_LISTED]);
    return reply({ rooms: rooms.map((room) => ({ ...room, cabinets: JSON.parse(room.cabinets), locked: room.locked === 1 })) });
  },

  // The host asks for guests who wait. "listed" says how the room shows in the list, null takes it out.
  async wait(db, body, now, who, perDay) {
    const [room] = await db.query("SELECT opened, seen FROM open_rooms WHERE code = ? AND secret = ? AND seen >= ?", [body.code, await hash(body.key), now - ROOM_MS]);
    if (!room) return refuse("no such room", 404);
    if (now - room.seen > SEEN_MS) await db.query("UPDATE open_rooms SET seen = ? WHERE code = ?", [now, body.code]);
    if (body.listed && typeof body.listed === "object") {
      const { name, players, cabinets, locked } = body.listed;
      const shown = Array.isArray(cabinets) ? cabinets.slice(0, MOST_CABINETS).map((c) => line(c, 40)).filter(Boolean) : [];
      await db.query("INSERT INTO shown (code, name, players, cabinets, locked) VALUES (?, ?, ?, ?, ?) ON CONFLICT (code) DO UPDATE SET name = excluded.name, players = excluded.players, cabinets = excluded.cabinets, locked = excluded.locked WHERE name <> excluded.name OR players <> excluded.players OR cabinets <> excluded.cabinets OR locked <> excluded.locked",
        [body.code, line(name, 24) || "Player", Number.isInteger(players) ? Math.min(Math.max(players, 1), 8) : 1, JSON.stringify(shown), locked ? 1 : 0]);
    } else if (body.listed === null) {
      await db.query("DELETE FROM shown WHERE code = ?", [body.code]);
    }
    const asks = await db.query("UPDATE asks SET taken = 1 WHERE code = ? AND taken = 0 AND at >= ? RETURNING id, offer", [body.code, now - ASK_MS]);
    return reply({ asks, pause: pause(now - room.opened, perDay) });
  },

  async ask(db, body, now, who) {
    if (!isText(body.offer) || !Number.isInteger(body.version)) return refuse("bad request", 400);
    const [tries] = await db.query("SELECT COUNT(*) AS n FROM tries WHERE who = ? AND at >= ?", [who, now - TRY_MS]);
    if (tries.n >= MOST_TRIES) return refuse("too many tries", 429, 600);
    const [room] = await db.query("SELECT version FROM open_rooms WHERE code = ? AND seen >= ?", [body.code, now - ROOM_MS]);
    if (!room) {
      await db.query("INSERT INTO tries (who, at) VALUES (?, ?)", [who, now]);
      return refuse("no such room", 404);
    }
    if (room.version !== body.version) return refuse("other version", 409);
    const [waiting] = await db.query("SELECT COUNT(*) AS n FROM asks WHERE code = ? AND at >= ?", [body.code, now - ASK_MS]);
    if (waiting.n >= MOST_ASKS) return refuse("full", 429);
    const id = secret();
    await db.query("INSERT INTO asks (id, code, offer, at) VALUES (?, ?, ?, ?)", [id, body.code, body.offer, now]);
    return reply({ id });
  },

  async answer(db, body) {
    if (!isText(body.answer) || !isText(body.id)) return refuse("bad request", 400);
    const [room] = await db.query("SELECT code FROM open_rooms WHERE code = ? AND secret = ?", [body.code, await hash(body.key)]);
    if (!room) return refuse("no such room", 404);
    await db.query("UPDATE asks SET answer = ? WHERE id = ? AND code = ?", [body.answer, body.id, body.code]);
    return reply({});
  },

  // The guest asks for the host's answer. It is given once.
  async result(db, body, now) {
    if (!isText(body.id)) return refuse("bad request", 400);
    const [done] = await db.query("DELETE FROM asks WHERE id = ? AND answer IS NOT NULL RETURNING answer", [body.id]);
    if (done) return reply({ answer: done.answer });
    const [still] = await db.query("SELECT id FROM asks WHERE id = ? AND at >= ?", [body.id, now - ASK_MS]);
    return still ? reply({}) : refuse("gone", 404);
  },

  async close(db, body) {
    const gone = await db.query("DELETE FROM open_rooms WHERE code = ? AND secret = ? RETURNING code", [body.code, await hash(body.key)]);
    if (gone.length) await db.batch([["DELETE FROM asks WHERE code = ?", [body.code]], ["DELETE FROM shown WHERE code = ?", [body.code]]]);
    return reply({});
  },
};

/**
 * Answers a request to /api/. "address" is that of the sender, as far as it can be trusted. After "perDay" requests
 * the service rests until midnight UTC; 0 or nothing means no limit.
 */
export async function handle(request, store, address, perDay) {
  const action = new URL(request.url).pathname.match(/^\/api\/([a-z]+)$/)?.[1];
  if (!action || !Object.hasOwn(actions, action)) return refuse("not found", 404);
  if (request.method !== "POST") return refuse("POST only", 405);
  const now = Date.now();
  // Addresses are only compared, so a hash that changes every day is enough.
  const who = await hash(`${Math.floor(now / DAY_MS)} ${address}`);
  if (overMinute(now, who)) return refuse("slow down", 429, 60);
  const text = await request.text();
  if (text.length > LONGEST + 1_000) return refuse("too long", 413);
  let body;
  try {
    body = JSON.parse(text);
  } catch {
    return refuse("bad request", 400);
  }
  if (typeof body !== "object" || body === null) return refuse("bad request", 400);
  // Codes and keys go into the database as text, whatever was sent.
  body.code = String(body.code ?? "");
  body.key = String(body.key ?? "");
  if (!ready.has(store)) ready.set(store, prepare(store));
  try {
    await ready.get(store);
  } catch (error) {
    ready.delete(store);
    throw error;
  }
  const most = perDay > 0 ? perDay : Infinity;
  if (most < Infinity && await count(store, now, who, most)) return refuse("used up", 503, (DAY_MS - now % DAY_MS) / 1000);
  return actions[action](store, body, now, who, most);
}
