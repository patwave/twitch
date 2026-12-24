# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

An F# (.NET 10, ASP.NET Core minimal API) server that bridges Twitch (EventSub webhooks + chat) to Pure Data via OSC. Twitch events (follows, subs, cheers, raids) and chat messages/commands are converted to OSC messages sent over UDP to a Pd patch. No database — followers are cached in memory. No NuGet dependency beyond the SDK: OSC encoding, IRC chat and Helix calls are hand-rolled. Exception: the music server references the bank library (`../bank/lib/BankLib.fsproj`, which brings Tomlyn) to play the music bank through Pd with the same engine as `bank play`.

The project was ported from Node/Express (first commit keeps the JS version for reference).

## Commands

```bash
cp .env.example .env          # fill in required vars, see table in README.md
dotnet run                    # server on PORT (default 3000)
bash scripts/start-live.sh    # Release build + ngrok tunnel, prints the webhook URL
```

There is no test project. To check a change end to end: run with `PORT=3999 OSC_PORT=9999 TWITCH_WEBHOOK_SECRET=test CHAT_ENABLED=false` (real env vars override `.env`), POST a webhook signed with HMAC-SHA256 over `message_id + timestamp + body`, and decode what arrives on UDP 9999. Measure the OSC packets rather than reading the code.

To receive EventSub webhooks the server must be exposed over public HTTPS (ngrok or similar) — see README.md.

## Architecture

Compile order (`TwitchOsc.fsproj`) is dependency order:

- `src/Config.fs` — single source of truth for env vars; loads `.env` from the current directory (dotenv semantics: existing env vars win).
- `src/Osc.fs` (compiled by `bank/lib`, shared with the `bank` tool) — OSC 1.0 encoding for `s` and `i` args (`encode`, pure) and a lazy UDP `Sender`.
- `src/Signature.fs` — EventSub HMAC check. Twitch signs `Twitch-Eventsub-Message-Id + Twitch-Eventsub-Message-Timestamp + raw body`; constant-time compare.
- `src/Events.fs` — `TwitchEvent` union, `parse` (subscription type + `event` JSON → union) and `toOsc` (union → address + args). Pure; this is the OSC contract.
- `src/Helix.fs` — raw `HttpClient` calls to Helix (broadcaster id by login, paginated followers).
- `src/Token.fs` — the chat's Twitch token, kept valid by the server: device code login (`POST /api/chat/login`, `GET /api/chat/state`, Chat row in the dock; only the chat's own account is accepted), refresh when Twitch refuses the token, both tokens in `CHAT_TOKEN_FILE` (0600). Falls back to `CHAT_OAUTH_TOKEN`, which expires after about 4 h and is not renewed. `TWITCH_ID_URL` / `TWITCH_API_URL` point it at a fake Twitch for tests.
- `src/Followers.fs` — in-memory `ConcurrentDictionary` of allowed viewers (= followers), the sole authorization gate for chat commands. Refreshed from Helix every 5 minutes / on demand, and `add`ed on each `channel.follow` webhook.
- `src/Chat.fs` — Twitch IRC over TLS (`irc.chat.twitch.tv:6697`, tags capability), with PING/PONG, RECONNECT and backoff reconnection; a refused token is renewed, or the chat waits for a login. A follower with `CHAT_ENABLED=false` forwards `/api/chat/*` and the followers routes to the brain. `parseLine` and `parseCommand` are pure. Every PRIVMSG → `/twitch/chat`; prefixed messages from followers → `/twitch/command`.
- `src/OAuth.fs` — manual authorization-code flow for the "Renouveler le token" button (scopes `chat:read moderator:read:followers`); shows the token to paste into `.env`.
- `src/Monitor.fs` — server load for the dock (`MUSIC_MONITOR`, Linux only): CPU from `/proc/stat`, container and Pd shares, measured JACK rate, and dropouts of Pd's sound (abrupt runs of exact zeros) caught by an ffmpeg JACK client; served as `GET /api/music/server`.
- `src/Session.fs` — brain/follower session over a WebSocket (`/api/music/session`): the brain (no `MUSIC_BRAIN`) broadcasts the shared playback state (`EtatLecture`, on change and every second, `GET /api/music/playback`); a follower (`MUSIC_BRAIN` set, optional `MUSIC_TUNNEL` SSH tunnel) converges on it with its own Pd. The brain announces the next piece, waits for followers (`MUSIC_SYNC_WAIT` at most) and sets the start time; a late follower joins at an upcoming bar, a drift is absorbed by playing up to 2 % faster or slower, and beyond 400 ms it joins again. A dropped link leaves the current movement playing. The link also measures the clock offset (NTP-style, `GET /api/music/clock`, with each follower's drift). Both sides must run the same version of the protocol. In follower mode `Program.fs` forwards `/api/music/*` to the brain (plan in `PLAN.md`).
- `src/Music.fs` — music server: never stops on its own (background loop at startup, selections fall back to it, errors become silence then the next movement); one `Banque.Player` run at a time on its own thread, commands through a queue, state snapshot for the API and SSE; starts the score view (`View.fs`, `SCORE_PORT`). Changing a voice's sound (`ChooseSound`, dock) makes a signed arrangement (`Arrangements.fs`) that waits in the playlist: `Player.Seance.Inserer` plays it between two movements, a movement asked for explicitly goes first. Jumping to a passage and changing the arrangement mid-movement are one manoeuvre (`Player.relayer`): the other deck loads the rest and takes over at a bar line; followers see a new play with the new sounds (`Hub.Relais`) and join it. Followers get its sounds in `EtatLecture` (`sounds`, `comingSounds`). Off when the bank is not found.
- `src/Arrangements.fs` — signed arrangements in `state/arrangements.json` (never in the bank; private, it holds viewers' names): authors, origin, credits, playlist. A change goes in the same arrangement until the movement that plays it ends (final only if its last changes were heard), then makes a new one from it; removed ones are only hidden, so descendants still credit them. No network, no Pd: tested from a script.
- Playing by meaning (`Music.Play`, `Ask`, `PlayPassage`; search in `../bank/lib/Meaning.fs`): words add up; only titles/composers → whole movements, a meaning word → a passage, which goes on to the end of its movement (bars `76-`), nothing → the music goes on. When the whole request finds nothing, `Listening.Vocabulaire.Comprendre` keeps the words that do. Requests wait in `demandes` (memory only), before the arrangements playlist; the other matches (`fil`, one per movement) follow after both, until new words replace them. A movement found by words gives way at the end of a passage when new words are waiting. A single passage (picked by hand) is a bar range given by `Seance.Bornes`; it is part of the shared state (`bars`, `comingBars`, `comingPos`) so that followers stop at the same bar. Jumping elsewhere lifts it.
- Following the chat: `../bank/lib/Listening.fs` (pure) finds in an ordinary sentence a title, a composer, an arranger's version or a meaning word, and what is refused (`Separer`: « triste sans piano », « pas de vivaldi »; instruments are judged on the sounds played, `Listening.instrumentsJoues`: descriptor, or the arrangement's sounds by the words of their names; over the background, arrangements without what is refused come first). A refusal lasts 30 minutes or until everything else was played (then the oldest one is lifted first), and covers movements not validated yet, also over the background music; an explicit request passes; `src/Conversation.fs` (no network, clock injected) weighs the subjects, forgets them after ten minutes and prepares three movements; `Music.Listen` links them, and `Inserer` takes from it only over the background music, after requests and the playlist. Word lists and rules only, **never an LLM** (a promise to viewers); messages are never stored, only counts of unknown words (`state/conversation.json`).
- Mix (`Music.PreviewMix`, `SetMix`): per voice, offsets from the description (`Instrumentation.Dosage`: level in dB, reverb send, pan), kept in the arrangement, shared (`mix`, `comingMix`) and applied live by `Player.Doser`. Plugins ignore controller 7: their level goes through the voice compressor's gain; their pan is a balance in `voix.pd`.
- `src/Commands.fs` — chat commands on the music (`!help`, `!list`, `!more`, `!play <number or words>`, `!next`; table in `../server/README.md`): who may do what, delay between changes, replies in French (they address the viewers). No network and no Pd in it, so it can be tested from a script. Only on the server that has both the chat and the music (the brain).
- `src/Relay.fs` — controls the stream relay on the server over SSH (`docker compose ps/stop/up` in `RELAY_DIR`), for the dock's Stop/Start button, and writes `state/music-delay-ms` there (the relay's MUSIC_DELAY_FILE, read every second) for the dock's music delay − / +.
- `src/Bank.fs` — validation of movements from the dock (`GET /api/bank/state`, `POST /api/bank/status`): writes in this machine's bank (only if it is a git repository) with the same code as `bank validate` (`bank/cli/src/Validation.fs`), then copies the work to the brain over SSH and rsync (`RELAY_SSH`, `MUSIC_BRAIN_BANK`). Never commits.
- `src/AudioDelay.fs` — audio buffer of this machine's Pd, set in the dock: kept in `state/audio-delay-ms` (read by `obs/scripts/music-server.lua`, which opens Pd with `-audiobuf`); the score view is delayed by the same amount.
- `src/Program.fs` — routes: `POST /webhooks/twitch` (message type read from the `Twitch-Eventsub-Message-Type` header: verification, notification, revocation), `GET /api/followers`, `POST /api/refresh-followers`, `GET /oauth/start`, `GET /oauth/callback`, `GET /health`, static UI from `wwwroot/`, and `/api/music/*` (bank, state, events, play, pause, next, stop, volume) for the OBS dock `wwwroot/music.html`.

**OSC contract with Pure Data** (UDP, `OSC_HOST:OSC_PORT`, default `127.0.0.1:9000`): the address/argument table is in README.md ("Adresses OSC envoyées"). The Pd patch depends on the exact wire format (address names, arg order, `s`/`i` types) — keep `Events.toOsc`, `Chat.fs` and that table in sync.

## Working in this repo

- Keep it dependency-free: no Twitch SDK, no OSC or IRC library, no HTTP client library beyond `HttpClient` (the bank library, for the music, is the one exception).
- Comments and user-facing strings (OAuth pages, README, logs) are in French.
- Adding an EventSub subscription type touches three places: a case in `Events.TwitchEvent` + `parse`, its mapping in `toOsc`, and README.md's OSC table.
