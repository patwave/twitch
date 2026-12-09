# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A Node/Express server that bridges Twitch (EventSub webhooks + chat) to Pure Data via OSC. Twitch events (follows, subs, cheers, raids) and chat messages/commands are converted to OSC messages sent over UDP to a Pd patch. No database — followers are cached in memory.

## Commands

```bash
cp .env.example .env   # fill in required vars, see table in README.md
npm install
npm start               # node index.js
npm run dev             # node --watch index.js (auto-restart on change)
```

There is no test suite, lint config, or build step in this project.

To receive EventSub webhooks locally, the server must be exposed over public HTTPS (ngrok or similar) — see README.md for the ngrok/localtunnel setup and Twitch dev console app registration steps.

## Architecture

**Entry point**: `index.js` starts the HTTP server (`src/server.js`), then — if `CHAT_ENABLED=true` — loads the initial follower list from Helix and starts the tmi.js chat client.

**Request/event flow**:
- `src/server.js` — Express app. Handles:
  - `POST /webhooks/twitch`: verifies the EventSub HMAC signature (`src/twitch/verifySignature.js`) against the raw request body (captured via the `express.json({ verify })` hook, since signature verification needs the exact raw bytes), handles the `webhook_callback_verification` handshake, and for `notification` messages, normalizes the event (`src/twitch/parseEvent.js`) and forwards it to OSC (`src/osc/sendAlert.js`). New followers from `channel.follow` events are also added to the in-memory allowed-viewers store.
  - `GET/POST /api/followers`, `/api/refresh-followers`: read/refresh the follower cache.
  - `GET /oauth/start`, `/oauth/callback`: manual OAuth code flow to (re)generate `CHAT_OAUTH_TOKEN` (needs `chat:read` + `moderator:read:followers` scopes) — used by the "Renouveler le token" button in the UI, not automated refresh.
  - Static UI served from `src/public/` (`index.html`) at `/`.
- `src/chat/client.js` — tmi.js client for chat. Every message is forwarded to OSC as `/twitch/chat`. Messages starting with the configured command prefix (default `!`) are additionally forwarded as `/twitch/command`, but **only if the sender is in the allowed-viewers store** (i.e., a follower) — this is the sole authorization gate for commands.
- `src/data/allowedViewers.js` — in-memory `Map` of `user_id -> { user_name, added_at }` acting as the follower/command-permission list. Populated via `refreshFromHelix` (calls `src/twitch/helix.js`, paginated) and incrementally via `add()` on new `channel.follow` webhook events. This store is not persisted — it resets on restart until refreshed.
- `src/twitch/helix.js` — raw HTTPS calls to the Twitch Helix API (get broadcaster ID by login, paginated followers list). No SDK; requests are built by hand with `https.request`.
- `src/osc/client.js` — lazily-instantiated singleton `node-osc` UDP client; `send(address, ...args)` returns a Promise.
- `src/osc/sendAlert.js` — maps normalized EventSub event types to specific OSC addresses (`/twitch/follow`, `/twitch/sub`, `/twitch/bits`, `/twitch/raid`); unrecognized types fall back to `/twitch/event` with the type name and raw JSON.
- `src/config.js` — single source of truth for env vars (loads `.env` via `dotenv`), imported wherever config is needed instead of reading `process.env` directly.

**OSC contract with Pure Data** (UDP, `OSC_HOST:OSC_PORT`, default `127.0.0.1:9000`): the full address/argument table is documented in README.md ("Adresses OSC envoyées") — consult it when changing anything in `sendAlert.js` or `chat/client.js`, since the Pd patch depends on this exact wire format (address names, arg order, arg types `s`/`i`).

## Working in this repo

- All Twitch API/webhook code speaks the raw Helix/EventSub HTTP contract directly (no `tmi.js`-style SDK for Helix, no Express middleware framework beyond the base app) — follow the existing hand-rolled `https.request` pattern in `helix.js` rather than introducing an HTTP client library.
- Comments and user-facing strings (OAuth pages, README) are in French; keep new user-facing text and comments consistent with that unless told otherwise.
- When adding a new EventSub subscription type, updates typically span three places: `parseEvent.js` (normalize the payload), `sendAlert.js` (map to an OSC address), and README.md's OSC address table.
