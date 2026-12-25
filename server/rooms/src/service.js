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
const MOST_ROOMS = 20; // Open rooms from one address.
const MOST_ASKS = 16; // Waiting guests of one room.
const LONGEST = 8_000;
const MOST_LISTED = 100;
const MOST_CABINETS = 8;

const ready = new WeakMap();

const reply = (body, status = 200) => Response.json(body, { status, headers: { "Cache-Control": "no-store" } });
const refuse = (error, status) => reply({ error }, status);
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

async function prepare(db) {
  await db.query("CREATE TABLE IF NOT EXISTS rooms (code TEXT PRIMARY KEY, secret TEXT NOT NULL, version INTEGER NOT NULL, owner TEXT NOT NULL, seen INTEGER NOT NULL)");
  await db.query("CREATE TABLE IF NOT EXISTS asks (id TEXT PRIMARY KEY, code TEXT NOT NULL, offer TEXT NOT NULL, answer TEXT, taken INTEGER NOT NULL DEFAULT 0, at INTEGER NOT NULL)");
  await db.query("CREATE TABLE IF NOT EXISTS tries (who TEXT NOT NULL, at INTEGER NOT NULL)");
  await db.query("CREATE TABLE IF NOT EXISTS listed (code TEXT PRIMARY KEY, name TEXT NOT NULL, players INTEGER NOT NULL, cabinets TEXT NOT NULL)");
  await db.query("CREATE INDEX IF NOT EXISTS asks_code ON asks (code)");
}

const clean = (db, now) => db.batch([
  ["DELETE FROM rooms WHERE seen < ?", [now - ROOM_MS]],
  ["DELETE FROM asks WHERE at < ?", [now - ASK_MS]],
  ["DELETE FROM listed WHERE code NOT IN (SELECT code FROM rooms)"],
  ["DELETE FROM tries WHERE at < ?", [now - TRY_MS]],
]);

// Shown to strangers: one line, no control characters or marks that turn the direction of the text.
const line = (value, longest) => String(value ?? "").replace(/[\p{C}\p{Zl}\p{Zp}]/gu, "").trim().slice(0, longest);

const actions = {
  async open(db, body, now, who) {
    if (!Number.isInteger(body.version)) return refuse("bad request", 400);
    await clean(db, now);
    const [mine] = await db.query("SELECT COUNT(*) AS n FROM rooms WHERE owner = ?", [who]);
    if (mine.n >= MOST_ROOMS) return refuse("too many rooms", 429);
    for (let i = 0; i < 5; i++) {
      const code = digits(8), key = secret();
      const made = await db.query("INSERT INTO rooms (code, secret, version, owner, seen) VALUES (?, ?, ?, ?, ?) ON CONFLICT DO NOTHING RETURNING code",
        [code, await hash(key), body.version, who, now]);
      if (made.length) return reply({ code, key });
    }
    return refuse("no free code", 503);
  },

  // Rooms whose hosts want them to be found.
  async list(db, body, now) {
    if (!Number.isInteger(body.version)) return refuse("bad request", 400);
    const rooms = await db.query("SELECT listed.code, name, players, cabinets FROM listed JOIN rooms ON rooms.code = listed.code WHERE version = ? AND seen >= ? ORDER BY players DESC, seen DESC LIMIT ?",
      [body.version, now - ROOM_MS, MOST_LISTED]);
    return reply({ rooms: rooms.map((room) => ({ ...room, cabinets: JSON.parse(room.cabinets) })) });
  },

  // The host asks for guests who wait. "listed" says how the room shows in the list, null takes it out.
  async wait(db, body, now) {
    const [room] = await db.query("SELECT seen FROM rooms WHERE code = ? AND secret = ? AND seen >= ?", [body.code, await hash(body.key), now - ROOM_MS]);
    if (!room) return refuse("no such room", 404);
    if (now - room.seen > SEEN_MS) await db.query("UPDATE rooms SET seen = ? WHERE code = ?", [now, body.code]);
    if (body.listed && typeof body.listed === "object") {
      const { name, players, cabinets } = body.listed;
      const shown = Array.isArray(cabinets) ? cabinets.slice(0, MOST_CABINETS).map((c) => line(c, 40)).filter(Boolean) : [];
      await db.query("INSERT INTO listed (code, name, players, cabinets) VALUES (?, ?, ?, ?) ON CONFLICT (code) DO UPDATE SET name = excluded.name, players = excluded.players, cabinets = excluded.cabinets WHERE name <> excluded.name OR players <> excluded.players OR cabinets <> excluded.cabinets",
        [body.code, line(name, 24) || "Player", Number.isInteger(players) ? Math.min(Math.max(players, 1), 8) : 1, JSON.stringify(shown)]);
    } else if (body.listed === null) {
      await db.query("DELETE FROM listed WHERE code = ?", [body.code]);
    }
    const asks = await db.query("UPDATE asks SET taken = 1 WHERE code = ? AND taken = 0 AND at >= ? RETURNING id, offer", [body.code, now - ASK_MS]);
    return reply({ asks });
  },

  async ask(db, body, now, who) {
    if (!isText(body.offer) || !Number.isInteger(body.version)) return refuse("bad request", 400);
    const [tries] = await db.query("SELECT COUNT(*) AS n FROM tries WHERE who = ? AND at >= ?", [who, now - TRY_MS]);
    if (tries.n >= MOST_TRIES) return refuse("too many tries", 429);
    const [room] = await db.query("SELECT version FROM rooms WHERE code = ? AND seen >= ?", [body.code, now - ROOM_MS]);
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
    const [room] = await db.query("SELECT code FROM rooms WHERE code = ? AND secret = ?", [body.code, await hash(body.key)]);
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
    const gone = await db.query("DELETE FROM rooms WHERE code = ? AND secret = ? RETURNING code", [body.code, await hash(body.key)]);
    if (gone.length) await db.batch([["DELETE FROM asks WHERE code = ?", [body.code]], ["DELETE FROM listed WHERE code = ?", [body.code]]]);
    return reply({});
  },
};

/** Answers a request to /api/. "address" is that of the sender, as far as it can be trusted. */
export async function handle(request, store, address) {
  const action = new URL(request.url).pathname.match(/^\/api\/([a-z]+)$/)?.[1];
  if (!action || !Object.hasOwn(actions, action)) return refuse("not found", 404);
  if (request.method !== "POST") return refuse("POST only", 405);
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
  const now = Date.now();
  // Addresses are only compared, so a hash that changes every day is enough.
  const who = await hash(`${Math.floor(now / 86_400_000)} ${address}`);
  return actions[action](store, body, now, who);
}
