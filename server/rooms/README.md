# Room service

Introduces XRCades that share a room code. Everything after that goes directly from PC to PC, encrypted: pictures,
voices and games never pass through here.

XRCade comes with a room service, so nobody needs their own. Run one when you want to depend on nobody else, or want a list
of open rooms only for your group.

## Set up your own

| Way | You need | Guide |
|---|---|---|
| Cloudflare | A free Cloudflare account. No server, no domain | [cloudflare.md](cloudflare.md) |
| Your own server | A server or PC that is always on, and a domain | [self-hosting.md](self-hosting.md) |
| Only at home or in a VPN | A PC with Node.js | [self-hosting.md](self-hosting.md#without-a-domain) |

## Use it in XRCade

1. Open the settings, page "Together", tab "Connection", and enter the address at **Room service**, for example `rooms.example.com`.
   The line below it says whether it works.
2. Open a room as always and press "Copy" beside the room code. The copied text names your service:
   `1234 5678 password 482913 https://rooms.example.com`
3. Send it to your friends. They copy it, press "Enter code…" at "Join a room" and then "Paste". They do not have to change a setting.

Friends who type the eight digits, or want to see your list of open rooms, have to enter the same address at "Room service".
An empty field means the service that comes with XRCade.

## What it knows

- It stores connection offers and answers, which contain the internet addresses of the PCs, and uses them for a minute.
- It keeps the hash of a sender's address for ten minutes, to stop somebody who tries codes.
- It never sees the password of a room, only that a room in the list has one. Guests prove to the host that they know it.
- Name, number of players and cabinets of a room are only stored while the host shows the room to everyone.
- It counts requests for each hashed address until the day is over, for the limits below.
- All of this is deleted when the next room is opened after that.
- Everybody who knows the address of your service can use it. It has no accounts.

## Limits

| Limit | Value |
|---|---|
| Requests from one address | 150 a minute, and a fifth of `REQUESTS_PER_DAY` |
| Requests in all | `REQUESTS_PER_DAY`: 80,000 on Cloudflare, no limit on an own server unless you set it |
| Open rooms | 10 from one address, 500 in all |
| Wrong codes from one address | 30 in ten minutes |

## Files

| Path | What it is |
|---|---|
| `src/service.js` | The service itself. Knows neither Cloudflare nor Node.js |
| `src/cloudflare.js`, `wrangler.jsonc` | Runs it on Cloudflare |
| `src/node.js` | Runs it with Node.js |
| `self-hosted/` | Docker, Caddy and systemd files for an own server |
| `public/` | The page people see at the address |
| `test/` | Tests, and the service for tests of XRCade on one PC |

This folder needs nothing from outside of it. Cloudflare's button copies only this folder.

## How it works

A host opens a room and gets a code of eight digits. It then asks for guests every two to twenty seconds, as the service tells it. A guest leaves its
connection offer, the host answers it, and the guest fetches the answer. All requests are `POST /api/<action>` with JSON:
`open`, `wait`, `ask`, `answer`, `result`, `list`, `close`.

Tests, for both ways to run it:

```
npm test
npx wrangler dev --port 47700
ROOMS_URL=http://127.0.0.1:47700 npm test
```
