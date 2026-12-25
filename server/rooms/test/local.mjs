// Runs the service on this PC, with SQLite in memory: node test/local.mjs [port]
import { createServer } from "node:http";
import { DatabaseSync } from "node:sqlite";
import { pathToFileURL } from "node:url";
import worker from "../worker.js";

export function start(port = 0) {
  const sqlite = new DatabaseSync(":memory:");
  const DB = {
    query: async (sql, params = []) => sqlite.prepare(sql).all(...params),
    batch: async (list) => list.map(([sql, params = []]) => ({ rows: sqlite.prepare(sql).all(...params) })),
  };
  const server = createServer(async (from, to) => {
    const parts = [];
    for await (const part of from) parts.push(part);
    const body = from.method === "POST" ? Buffer.concat(parts) : undefined;
    const headers = { "CF-Connecting-IP": from.headers["x-test-address"] ?? "127.0.0.1" };
    try {
      const answer = await worker.fetch(new Request(`http://localhost${from.url}`, { method: from.method, body, headers }), { DB });
      to.writeHead(answer.status, Object.fromEntries(answer.headers));
      to.end(await answer.text());
    } catch (error) {
      console.error(error);
      to.writeHead(500).end();
    }
  });
  return new Promise((done) => server.listen(port, "127.0.0.1", () => done({ server, sqlite, url: `http://127.0.0.1:${server.address().port}` })));
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) console.log((await start(Number(process.argv[2] ?? 47680))).url);
