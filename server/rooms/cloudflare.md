# Room service on Cloudflare

Costs nothing on Cloudflare's free plan and needs no server. You get an address like
`https://xrcade-rooms.your-name.workers.dev`.

## With the button

[![Deploy to Cloudflare](https://deploy.workers.cloudflare.com/button)](https://deploy.workers.cloudflare.com/?url=https://github.com/xrcadeproject/xrcade/tree/main/server/rooms)

1. Press the button and log in to Cloudflare, or make a free account.
2. Connect a GitHub or GitLab account. Cloudflare copies this folder into a new repository there and builds from it.
3. Keep the settings as they are and deploy. The storage for the rooms is made for you.
4. Open the address that Cloudflare shows. The page says "XRCade rooms" and the address to enter in XRCade.

## With the command line

You need [Node.js](https://nodejs.org) 22.19 or newer and the files of this folder. Run in this folder:

```
npm install
npx wrangler login
npx wrangler deploy
```

`login` opens the browser. The first deploy may ask you to choose a name for your `workers.dev` address. The last lines show
the address of your service.

To update, get the new files and run `npx wrangler deploy` again. To remove the service with everything in it, run `npx wrangler delete`.

## Enter it in XRCade

Settings, page "Together", **Room service**. See [Use it in XRCade](README.md#use-it-in-xrcade) for how friends join.

## Your own domain

Only when the domain is managed by Cloudflare. In the dashboard open the Worker, then its settings for domains, and add for
example `rooms.example.com`. On the command line, remove the slashes in front of `routes` in `wrangler.jsonc`, put in your
domain and deploy again.

## Limits of the free plan

100,000 requests a day, for all Workers of your account together. The service stops by itself at 80,000: change
`REQUESTS_PER_DAY` in `wrangler.jsonc` and deploy again. A host with an open room asks every two seconds at first, every ten
seconds after half an hour, and half as often once half of the day's requests are used. That is enough for more than 200 hours
of open rooms every day.

Over the limit no new players can join until it starts again at 00:00 UTC. Players who are in a room already stay connected,
and invitations still work. On the free plan nothing is ever charged. ([Limits of Durable Objects](https://developers.cloudflare.com/durable-objects/platform/pricing/), read on 25 December 2026)

**On a paid plan** more requests cost money. The service answers "used up" after `REQUESTS_PER_DAY` and lets one address use at
most 150 requests a minute and a fifth of the day, without touching the database. But Cloudflare also counts requests that are
refused. Two things in the dashboard stop those: a rate limiting rule for the path `/api/` on your own domain (one is free),
and a spending limit for Workers.

## When something is wrong

| What you see | What to do |
|---|---|
| XRCade says that no room service answers | Open the address in a browser. A new one can take a few minutes. |
| The page opens, but XRCade gets no code | Look at the errors with `npx wrangler tail` while you open a room. |
| "The room service is used up for today" | The limit of the day is reached. It starts again at 00:00 UTC. An invitation works without the service. |
| "There is no room … at …" | The friend uses another room service than the host. Send the copied text, not only the digits. |
