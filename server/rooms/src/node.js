// The room service on any PC or server, with Node.js 22.13 or newer and nothing else: node src/node.js
//   PORT         the port to listen on, 8080
//   HOST         the address to listen on, all of them
//   TRUST_PROXY  1 behind a reverse proxy, which then names the sender in X-Forwarded-For
//   REQUESTS_PER_DAY  the service rests until midnight UTC after this many, no limit
import { readFileSync } from "node:fs";
import { createServer } from "node:http";
import * as sqlite from "node:sqlite";
import { pathToFileURL } from "node:url";
import { handle } from "./service.js";

const LONGEST = 64 * 1024;
const page = readFileSync(new URL("../public/index.html", import.meta.url));
const Database = sqlite.Database ?? sqlite.DatabaseSync;

/** Rooms live for a minute, so they are only kept in memory. After a restart hosts get a new code by themselves. */
function memory() {
  const database = new Database(":memory:");
  const run = (sql, params = []) => database.prepare(sql).all(...params);
  return {
    database,
    query: async (sql, params) => run(sql, params),
    batch: async (list) => {
      database.exec("BEGIN");
      try {
        const done = list.map(([sql, params]) => ({ rows: run(sql, params) }));
        database.exec("COMMIT");
        return done;
      } catch (error) {
        database.exec("ROLLBACK");
        throw error;
      }
    },
  };
}

// The last entry is the one that the own proxy added. The ones before it are whatever the sender claims.
const senderOf = (request, trustProxy) =>
  (trustProxy && request.headers["x-forwarded-for"]?.split(",").at(-1).trim()) || request.socket.remoteAddress || "";

async function read(request) {
  const parts = [];
  let size = 0;
  for await (const part of request) {
    size += part.length;
    if (size > LONGEST) return null;
    parts.push(part);
  }
  return Buffer.concat(parts);
}

async function answer(from, to, store, { trustProxy, perDay }) {
  const path = from.url.split("?")[0];
  if (!path.startsWith("/api/")) {
    const found = path === "/" && (from.method === "GET" || from.method === "HEAD");
    to.writeHead(found ? 200 : 404, { "Content-Type": found ? "text/html; charset=utf-8" : "text/plain" });
    to.end(from.method === "HEAD" ? undefined : found ? page : "Not found");
    return;
  }
  const body = await read(from);
  if (!body) {
    to.writeHead(413, { Connection: "close" }).end();
    return;
  }
  const request = new Request(`http://rooms${path}`, { method: from.method, body: from.method === "POST" ? body : undefined });
  const reply = await handle(request, store, senderOf(from, trustProxy), perDay);
  to.writeHead(reply.status, Object.fromEntries(reply.headers));
  to.end(await reply.text());
}

const log = (text) => console.log(`${new Date().toLocaleString("sv")} ${text}`);

export function start({ port = 0, host, trustProxy = false, perDay = 0 } = {}) {
  const store = memory();
  const server = createServer({ requestTimeout: 15_000 }, (from, to) =>
    answer(from, to, store, { trustProxy, perDay }).catch((error) => {
      // Somebody who hangs up in the middle is nothing to report.
      if (from.complete) log(error.stack);
      if (!to.headersSent) to.writeHead(500);
      to.end();
    }));
  return new Promise((done, failed) => {
    server.once("error", failed);
    server.listen(port, host, () => done({ server, database: store.database, port: server.address().port }));
  });
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const { PORT = "8080", HOST, TRUST_PROXY, REQUESTS_PER_DAY = "0" } = process.env;
  const { server, port } = await start({ port: Number(PORT), host: HOST || undefined, trustProxy: TRUST_PROXY === "1", perDay: Number(REQUESTS_PER_DAY) });
  log(`XRCade rooms on port ${port}${TRUST_PROXY === "1" ? ", behind a proxy" : ""}`);
  for (const signal of ["SIGINT", "SIGTERM"])
    process.on(signal, () => {
      log("stopped");
      server.close();
      server.closeAllConnections();
    });
}
