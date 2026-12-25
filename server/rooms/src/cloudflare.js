// The room service on Cloudflare: a Worker, and one Durable Object that keeps the rooms in its own SQLite.
import { DurableObject } from "cloudflare:workers";
import { handle } from "./service.js";

export class Rooms extends DurableObject {
  constructor(context, env) {
    super(context, env);
    const run = (sql, params = []) => context.storage.sql.exec(sql, ...params).toArray();
    this.perDay = Number(env.REQUESTS_PER_DAY);
    this.store = {
      query: async (sql, params) => run(sql, params),
      batch: async (list) => context.storage.transactionSync(() => list.map(([sql, params]) => ({ rows: run(sql, params) }))),
    };
  }

  fetch(request) {
    return handle(request, this.store, request.headers.get("CF-Connecting-IP") ?? "", this.perDay);
  }
}

export default {
  // The page in public/ is served before this runs.
  fetch: (request, env) => env.ROOMS.getByName("rooms").fetch(request),
};
