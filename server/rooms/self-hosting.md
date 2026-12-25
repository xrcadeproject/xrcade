# Room service on your own server

Any Linux server, home server or PC that is always on. It needs very little: one small program, no database, no files.

The address has to start with `https://` when it is reachable from the internet. XRCade refuses `http://` there, because
somebody on the way could change what the two PCs tell each other.

- **You have a domain:** use [Docker](#with-docker) or [Node.js and Caddy](#without-docker).
- **Only at home or in a VPN:** [without a domain](#without-a-domain).

## Before you start

For the first two ways:

1. Point a name of your domain at your server, for example `rooms.example.com`, with an A record, and an AAAA record when the server has IPv6.
2. Open the ports TCP 80 and 443. At home, forward them in the router. That does not work when your provider gives you no
   public IPv4 address of your own.
3. Get the files: download the XRCade repository. You only need the folder `server/rooms`.

## With Docker

In the folder `server/rooms/self-hosted`, make a file `.env` with your domain:

```
DOMAIN=rooms.example.com
```

Then start it:

```
docker compose up -d --build
```

This starts the service and [Caddy](https://caddyserver.com), which gets a certificate for the domain and renews it. Open
`https://rooms.example.com`: the page says "XRCade rooms".

To update, get the new files and run the same command again. To stop it, `docker compose down`. To see what is wrong, `docker compose logs`.

## Without Docker

You need [Node.js](https://nodejs.org) 22.13 or newer and [Caddy](https://caddyserver.com/docs/install) on the server. No `npm install` is needed.

Copy the folder `server/rooms` to `/opt/xrcade-rooms`, then:

```
sudo cp /opt/xrcade-rooms/self-hosted/xrcade-rooms.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now xrcade-rooms
```

Add this to `/etc/caddy/Caddyfile` and run `sudo systemctl reload caddy`:

```
rooms.example.com {
	reverse_proxy 127.0.0.1:8080
}
```

Logs: `journalctl -u xrcade-rooms`.

**Another reverse proxy** works too. It has to pass on the address of the sender. For nginx:

```
location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
}
```

**A limit for the day** is off on an own server. Set the environment variable `REQUESTS_PER_DAY` to have one.

## Without a domain

For players in one home network, or in a VPN such as WireGuard or Tailscale. Run in the folder `server/rooms`, on Windows as well:

```
node src/node.js
```

Allow the program in the firewall. In XRCade enter the address of that PC with `http://` and the port, for example
`http://192.168.1.20:8080`.

In one home network you do not need this for playing: XRCades find each other there by themselves.

## Settings

Environment variables of `src/node.js`:

| Name | Default | What it does |
|---|---|---|
| `PORT` | `8080` | The port to listen on |
| `HOST` | all | The address to listen on. `127.0.0.1` when a reverse proxy runs on the same server |
| `TRUST_PROXY` | off | `1` behind a reverse proxy. Otherwise all players look like one, and a few wrong codes lock out everybody. Leave it off when players reach the service directly: they could name any address |

Rooms are only kept in memory. After a restart, hosts with an open room get a new code within seconds. Players who are in a room stay connected.

## Enter it in XRCade

Settings, page "Together", **Room service**. See [Use it in XRCade](README.md#use-it-in-xrcade) for how friends join.
