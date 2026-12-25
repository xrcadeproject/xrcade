// The service for tests, for this PC only: node server/rooms/test/local.mjs [port]
import { start } from "../src/node.js";

const { port } = await start({ port: Number(process.argv[2] ?? 47680), host: "127.0.0.1" });
console.log(`http://127.0.0.1:${port}`);
