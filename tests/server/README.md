# Expansion Cosmetics Server Test

End-to-end test runner that verifies how Expansion Cosmetics renders on `ADMG101.GameServer.exe` both in single-process pixel-check mode and across two networked `ADMG101.ClaudePlay.Bot.exe` clients, each replaying a JSON scenario script.

## Scene File Format (`tests\server\scenes\*.scene`)

Each `.scene` file describes one test scenario. Blank lines and `#` comments are ignored. Every scene's steps begin with `title`, after its setting lines.

```text
# comment
save littleroot                 # start save name from tests\server\saves\<name>.json (used for both players)
watcher littleroot-b            # optional: player B's start save (defaults to the save line's name)
watcher-offset 2 0              # optional: where B stands relative to A, in map tiles (B minus A)
anchor-tolerance 8              # optional: percent of A's box that may differ when A waits for a shot (2 by default)
looks hat=13 eyes=8|hat=14      # CHARACTER_ITEMS_LOOKS environment variable for the server
month 12                        # optional: CHARACTER_ITEMS_MONTH environment variable
set Unlock items = By playing   # optional (repeatable): server --set "NAME = VALUE" override
title                           # press A for 4 frames every 75 frames from frame 120 to 1170, then wait 300 frames
wait 120                        # wait N frames with no buttons pressed
press R                         # hold button(s) for 4 frames, then release for 4 frames
press A 10                      # hold button(s) for N frames
hold LEFT 32                    # hold button(s) for N frames (e.g. walking)
shot wizard-hat                 # capture and compare a named screenshot at the current frame
```

- Multiple buttons can be joined with `+` (for example, `hold LEFT+B 16`).
- `title` presses `A` at frames `120, 195, ..., 1170` (4 frames each) and waits 300 frames afterward (1473 frames total).
- `anchor-tolerance N` is how much of player A's box may differ from the server's picture when A waits before a shot, in percent (2 by default). The water scene uses 12, because the water behind A moves differently in each game.
- `watcher-tolerance N` is how much of player A's box may differ between A's picture and B's, in percent (0 by default). The looks scene uses 6 (the flowers beside A animate on each game's own clock; a missing or wrong item differs by 10% or more) and the vehicles scene 20 (the vehicles that move by themselves animate on each game's clock too; their detail is judged from the pictures). The water scene uses 100, which turns the check off: the moving water fills the box behind A, so B's view of the rides is judged from the scene's pictures.
- `watcher-offset DX DY` says where player B stands relative to player A, in map tiles (`B minus A`). The looks and vehicles scenes stand A at (1,9), the garage's door, and B at (3,9), so they use `watcher-offset 2 0`; the water scene stands A on Route 103's water at (22,10) and B on the shore at (20,10), `watcher-offset -2 0`. It turns on the watcher check below.

### Watcher check

In the networked run, each PC draws the player it follows in the middle of its own 240x160 screen. For a scene with a `watcher-offset`, the runner takes A's box (A's own 32x40 game-pixel sprite area in the middle, which leaves out the tile beside A, 64x80 pixels in the bots' 2x pictures) from A's picture, moves the same box by `(-DX*16, -DY*16)` game pixels in B's picture (a map tile is 16 game pixels, 32 pixels at 2x), and compares them pixel by pixel. It writes both boxes side by side to `pc-compare-<shot>.png` in the scene's run folder, with differing pixels in magenta. A difference over the scene's `watcher-tolerance` fails the shot with `Player B sees A differently in shot '<name>': N pixels`. Shots whose names end in `-walking` or `-riding` are left out: A moves in those, and the two PCs' pictures aren't taken at the same instant.

## Player PCs

Each networked player's PC runs `ADMG101.ClaudePlay.Bot.exe` headless against the server, replaying a scenario script the runner writes into the scene's run folder (`pc-a.script.json` and `pc-b.script.json`). The screenshots and `result.json` land under `<user-data>\scenarios\<script name>-<timestamp>\`; the runner finds player A's shot pictures by the name the script's `screenshot` step gave them. Player B's pictures are matched by time instead (below).

- **Player A** replays the scene's steps in order: `title`, `wait`, `press` and `hold` become `press` and `wait` steps with the same frames. At each `shot`, it first runs a `waitPicture` on the pixel check's own picture of that frame (`compare\p1-<frame>-game.png`, 240x160), limited to A's box `[96, 40, 48, 64]` — A is always drawn in the middle of their own screen, and the box leaves out player B beside them — at 2% tolerance (a scene's `anchor-tolerance`) for up to 900 frames. Shots named `-walking` or `-riding` aren't waited on: one exact frame of a step rarely comes back, and the standing shots around them keep A in step. The wait is optional: if it never matches, the script logs `no picture matched` and carries on, and the runner reports that as a failure naming the shot. After the wait, the screenshot is taken. A shot late in a scene therefore waits for the server's game instead of catching the wrong moment.
- **Player B** presses through the title exactly as A does, then screenshots every 10 frames (`wait 10`, `screenshot b-000001`, `b-000002`, ...) until 300 frames past the scene's last frame, instead of one screenshot per shot. It cannot wait on A's state, so its pictures are spread through the scene.

After the run, the runner matches each of A's shots to B's picture whose file was written closest in time to A's shot file (`LastWriteTimeUtc`; both bots run on this PC), and uses that picture for the watcher check and the report. It writes the chosen picture and the time gap in milliseconds into the report row; a gap over 500 ms fails the shot with `Player B has no picture near shot '<name>'`. The chosen picture is copied to `pc-b-<shot>.png` in the scene's run folder so the report links stay short; the rest of B's pictures stay where the bot wrote them.

The runner waits for both bots, reports a non-zero exit that wrote no `result.json`, reports the script's failure when `result.json` does not say `Passed`, and reports any `no picture matched` line from A's log against the shot it belongs to.

## How to Run

1. Copy `tests\server\paths.example.psd1` to `tests\server\paths.local.psd1` once and fill in the local paths for your machine (`paths.local.psd1` is gitignored).
2. From the repository root in PowerShell 7, run:

```powershell
pwsh -File tests/server/Run-ServerTest.ps1
```

Common options:

- `-Scene <name>`: run only a single scene (for example `-Scene looks` or `-Scene looks.scene`).
- `-SkipPc`: run only the single-process pixel check and skip the networked two-PC run.
- `-Out <dir>`: write build outputs, saves, logs, and reports to a custom directory (defaults to `<temp>/character-items-server-test/<UTC yyyyMMdd-HHmmss>`, or `Out` in `paths.local.psd1`).
- `-Timeline <file>`: use an existing timeline JSONL file instead of the generated header-only timeline.
- Path overrides: `-Server`, `-Bot`, `-Viewer`, `-FrameCompare`, `-Rom`, `-GameAssembly`, `-GameId`, `-BaseSave`, `-ServerMods`, `-ClientMods`.
  - `-Bot` is the playtest bot the player PCs run (configured via `Bot` in `paths.local.psd1`).
  - `-Viewer` is `ADMG101.ScreenViewer.exe` (configured via `Viewer` in `paths.local.psd1`), used to make the start saves (`saves\*.json` scenario mode).

The script exits `0` only if every selected scene passes.

## Machine Prerequisites

- **PowerShell 7** (`pwsh`) and **.NET SDK** (`dotnet build` for `-p:CharacterItemsTest=true`).
- **Tools**: `ADMG101.GameServer.exe`, `ADMG101.ClaudePlay.Bot.exe`, `frame-compare.exe`, and `ADMG101.ScreenViewer.exe` (start saves only).
- **Game assets**: `.admgrom` ROM, `EmeraldExpansion.GameFunctions.dll` game assembly, and `base.admgsave` start save.
- **Mods**: carried server mods (`-ServerMods`) and client mods (`-ClientMods`, defaulting to `server-mods` beside `-Server`).

Paths for all tools and game files are read from `tests\server\paths.local.psd1` (copied from `tests\server\paths.example.psd1`) and can be overridden on the command line.

## Reading the Report

Results are written to `<Out>`:

- **`results.txt`**: one line per scene (`<scene>: PASS` or `<scene>: FAIL <reasons>`).
- **`report.html`**:
  - Overall pass/fail summary per scene and any failure lines (differing frames, a script that did not pass or wrote no `result.json`, a shot where player A's wait logged `no picture matched`, missing files, or PC log errors matching `can't make`, `doesn't have`, `made a picture`, `[error]`, or `exception`).
  - Per-shot table showing the shot name, differing pixel count from `frame-compare.exe` (`list.csv`), side-by-side images, and which B picture was matched:
    1. Pixel check comparison PNG (`original | rebuilt | difference map`).
    2. Player A's PC screenshot, found by the shot's name under A's bot user data (the player executing the scene).
    3. Player B's PC screenshot: the picture B wrote closest in time to A's shot, copied to `pc-b-<shot>.png`.
    4. **B Picture (gap)**: which of B's periodic screenshots was chosen and how many milliseconds its file's write time was from A's shot file.
  - For scenes with a `watcher-offset`, two more columns: **Watcher Diff** (the watcher check's differing pixel count, `not compared` for walking and riding shots, or `missing picture` when a PC saved no picture) and **B Sees A** (`pc-compare-<shot>.png`: A's box beside B's box, differing pixels in magenta).
