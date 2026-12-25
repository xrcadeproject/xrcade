# Room service

Introduces two XRCades that share a room code. Everything after that goes directly from PC to PC, encrypted.

- `worker.js`: one ES module for a Cloudflare Worker with a SQLite database behind `env.DB` (`query(sql, params)` returns rows, `batch(list)` runs several).
- `public/`: the page people see when they open the address.
- A host opens a room and gets a code of eight digits. It then asks every two to five seconds for guests. A guest leaves its connection offer, the host answers it, and the guest fetches the answer.
- It stores offers and answers (they hold the addresses of the PCs) and uses them for a minute, and the hash of a sender's address for ten, to stop somebody who tries codes. Both are deleted the next time a room is opened. No names.

Run it on your own PC, and test it (Node 24 or newer):

```powershell
node server/rooms/test/local.mjs 47680
node --test server/rooms/test/rooms.test.mjs
```

XRCade uses another service when `play.room_server` in its settings file names one.
