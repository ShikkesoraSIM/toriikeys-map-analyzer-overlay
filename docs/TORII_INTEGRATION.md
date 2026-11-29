# Torii Local Overlay Integration

Reviewed 2026-11-29 against overlay commit
`cc2f73df11670492a692e0afc809b69cbd0f765e` and a separate checkout of tosu.

## Implemented

- Exact Windows process-name matching for Torii and upstream clients, including
  foreground protection, window presence, minimizing, and focus restoration.
- Launcher update checks and the standalone updater target this fork. Managed
  tosu and ManiaMapAnalyser components still target their own upstream projects.
- Process-name unit tests cover case-insensitive matches and reject helper,
  updater, overlay, and generic dotnet processes.

Both modified Windows clients now provide an opt-in local data bridge. Existing
public clients without the bridge remain unsupported by process detection alone.
This is a preview pending manual in-game acceptance on both streams.

## Setup

1. Start the modified client using its `torii.exe` apphost, not `dotnet torii.dll`.
2. Enable **Allow local analysis overlays (Windows)** in integration settings.
3. Start the modified overlay and complete its existing component setup.
4. Select a Torii Keys map. With multiple clients open, focus the intended game.

The setting defaults to off and takes effect without restarting. The bridge is
Windows-only. The existing tosu/ManiaMapAnalyser host is still required, but its
upstream memory offsets are not used for Torii data.

Version 2.5.3 checks the analyzer page independently of tosu's memory API, so a
ready host does not require an upstream game to be attached. A fork containing
only GitHub previews has no latest stable release; that is not an installation
failure. Missing analysis metrics can still produce partial results.

## Actual Data Path

The launcher consumes tosu HTTP snapshots and beatmap files. It does not itself
read game memory. The examined tosu InstanceManager searches for osu!.exe and
osulazer.exe. Its LazerInstance loads osu!.deps.json, looks for an osu!/ library,
and obtains offsets keyed by the upstream release number. LazerMemory then walks
objects using those offsets and a game-base signature.

Adding Torii.exe to a process list or renaming an executable cannot correct
different object layouts. Applying lazer offsets to Torii by matching only its
date/version would risk incorrect map/mod/state values. No such override was
added.

## Implemented Data Contract

The bridge uses the same-user Windows named pipe `Torii.Overlay.v1.<process-id>`.
Bounded, length-prefixed JSON requests support only `snapshot` and `beatmap`.
Snapshots export the selected map, mods including settings/custom rate,
screen/gameplay state, and basic score counters. Beatmap requests require the
currently selected hash and return only that map's `.osu` text. Credentials,
chat, arbitrary files, and writable commands are not exposed. No TCP listener is
opened. Other programs running as the same Windows user are the trust boundary.

The overlay validates schema, process ID, timestamps, and map identity, caches
the current map, and rejects source changes rather than mixing different games.
An unavailable Torii source produces actionable status instead of falling back
to upstream offsets. Launcher updates target this fork; component updates retain
their existing upstream sources.

This decouples schema 1 from runtime/audio backend/class-layout changes.
Incompatible future protocol changes still require coordinated tests and a new
schema. Analysis uses the existing analyzer, not official Torii server PP. Hit
error, UR, per-column input, and full viewed-score/replay export are not supplied.

If memory access without client changes were required instead: maintain a tosu
fork plus offsets identified by the exact client/framework build and runtime,
publish verified matching data with every release, preserve unsupported-build
errors, and prevent upstream component updates from overwriting that fork.
Generic future-build compatibility cannot be guaranteed by offsets alone.

## Required Manual Acceptance Tests

Automated coverage includes custom DT 1.85, source selection, caching, stale and
malformed envelopes, cancellation, changed maps, counter resets, and real named
pipe requests. Manual in-game validation is still pending:

- Real Torii stable and Nova binaries, not just process-name fixtures.
- Correct selected map and raw map in both modern and Classic song select.
- DT/HT custom speed, mod settings, converts and mania key counts.
- Gameplay, pause, retry, results, skin changes and client restart.
- Two clients running: never combine a map from one with state from the other.
- Unsupported build/schema, access denial, stale data, and disconnected source
  must not be displayed as a successful live analysis.
- No screenshot, automated desktop input, client patching or production changes
  were performed during this investigation.
