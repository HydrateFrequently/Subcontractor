# Subcontractor 0.5.1

Subcontractor brings agentic interaction to Cities: Skylines II. Your imagination and the AI's capabilities are the limit.

A Cities: Skylines II mod that runs an MCP server inside the game, plus one in-game chat window.
**Early version.** Use a city you can afford to lose; the mod makes a backup save before the agent's first change.
- Tested in the game (Linux): the Subcontracting Office (its unlock, its pedestrian paths, its own roof boards and round sign), the protesters with signs in their hands at the office and the data centre, the protest chirps, the token and plan-limit bar, moving road nodes and segments (also beside houses, with traffic), moving and undoing a tree and a prop, pipes and cables that no longer raise the ground (also under water), lane changes with Traffic, speed limits with Traffic Manager, protecting an object with Anarchy, and saving during a protest (the protesters stay out of the save).
- Tested in the game in 0.4.0: the Pick button, a cloverleaf interchange built by the agent at picked highway segments, zoning in the city's own style, asking before demolishing roads, Sonnet at Medium as the default, the resizable window and its buttons.
- Tested in the game during 0.5.0: big builds in areas with Haiku helpers, points on the map with their markers and **Clear markers**, map pictures for the agent, the standard test with its highways, ramps and even slopes, and interchanges from Instachange.
- Not tested in the game yet: everything new in 0.5.1 (the two planning guides and how agents get them, interchanges on two-way highways, in place of a crossing or junction, or mirrored, taking away needless traffic lights, and work together with Parametric Interchanges 0.2.0), the message when it is missing, the Subcontractor page in the game's Options (switching off the office requirement), the choice between interchange types with `dry_run`, the fix that keeps an open Pick or area tool from holding up the agent's builds, waving protest signs, rows of single trees (`row_to`), the parallel road option, points measured from an existing road (`rel`), a save loaded without the mod, standing instructions (for all cities and per city), the Agent choices, joining an open Claude Code or Codex session, OpenAI's real service (Codex sign-in or API key), local models, and the game on a real Windows PC. The rest is tested outside the game.

**Needs the mod Parametric Interchanges**, called Instachange before its version 0.2.0 and in these texts. It works out the interchanges. Without it Subcontractor loads, but no prompt starts and no tool works; the window says what is missing.

Built for game version 1.7.0f1. Its files and folders are still named `CityMcp`.

## Use
1. Subscribe to **Subcontractor** (id 173110) and **Parametric Interchanges** (id 174177) on Paradox Mods, start the game and load a city. The mod puts its companion app in `ModsData/CityMcp/app` in the game's user data.
   Developers: build `CityMcp.csproj` with the game's modding toolchain (see below), then copy `dist/CityMcp` to the local `Mods` folder; do not use that together with the subscribed mod, or the game loads two copies.
2. Choose how the agent connects:
   - **API key:** nothing to install. Make a key for the Claude API in the Claude Console, in a workspace of its own with a monthly spend limit. In the game, click **Agent**, then **Use API key**, and paste it. You pay for the use. The window shows the cost, and the agent stops at 2 dollars per game start until you allow more (`spendLimitUsd` in `ModsData/CityMcp/config.json`, 0 is no limit). An answer that is already running is finished, so the cost can go a little over. The shown cost is calculated from list prices; the Claude Console has the real one. The mod knows the prices of the models in its list.
     An OpenAI key works too (**experimental**, see [Other AIs than Claude](#other-ais-than-claude)).
   - **A model on your own computer:** free, and nothing leaves your computer. See [Other AIs than Claude](#other-ais-than-claude).
   - **Subcontractor app:** uses your Claude plan through Claude Code, or your ChatGPT plan through Codex (**experimental**). Go on with step 3.
3. Linux: in that `app` folder, run `python3 citymcp_bridge.py --install` once. With Steam's Proton, the game's user data is usually in `~/.local/share/Steam/steamapps/compatdata/949230/pfx/drive_c/users/steamuser/AppData/LocalLow/Colossal Order/Cities Skylines II`. It puts a **Subcontractor** icon in your application menu; add `--autostart` to start it at every login. Open the icon.
   Windows: install Python from python.org, then double-click `Subcontractor.pyw` in that folder. Tested with Python for Windows in Wine, not yet on a real Windows PC.
4. In the game, click **Agent**, then **Connect app**. The game and the Subcontractor app show the same six digits. Compare them and click **Allow**. You do this once per game start. On Windows, confirm the digits in the app too.
   The app uses your own Claude Code or Codex. The agent gets only the city tools: no shell, no files.
   The app is a small window with its status, the digits, the current prompt and **Stop**. Closing it leaves the app running in the tray.
   To end the app, right-click the tray icon and choose **Exit**, or run the bridge with `--quit`. On a desktop without tray icons, the window has an **Exit** button and closing only minimizes it.
   The app needs Python 3.10 or newer. The window needs Tkinter (on some Linux systems a separate package; the one from python.org has it), the tray icon on Linux needs PyGObject. Without Tkinter you get notifications only. `--uninstall` removes the icon.
5. The button under the text box that names the model and effort opens a panel where you switch between Fable, Opus, Sonnet and Haiku, also in the middle of a chat. A change counts from the next prompt, and the first prompt after it costs more because the new model reads the whole chat again. The API key and the app each remember their own choice. Until you choose, Claude uses **Sonnet** at **Medium** effort, with the API key and with the app alike; **Effort** in the same panel sets how much the agent thinks and checks. Which models work depends on your plan or key. With OpenAI or a local model the panel shows those models instead.
6. To use the city tools in normal Claude Code (Linux), run `python3 citymcp_bridge.py --terminal` in the `app` folder instead. Read [SECURITY.md](SECURITY.md) first.
7. With the app, the line under the window's title says who answers. Click it to choose:
   - **New agent**, the default. When OpenAI's Codex is installed too, you choose between Claude Code and Codex.
   - **A copy of an earlier Claude Code or Codex conversation** on this computer. It knows what was said there, but has only the city tools. The original stays unchanged and does not learn what happened in the game. The list shows your last 40 conversations, and with both programs each has a place in it; the app reads it only when you open it. A long conversation uses more of your plan, and it needs a model that can hold it. From Codex the copy gets only what you and Codex wrote, not its commands and their results, and of a very long one only the newest part.
   - **A Claude Code or Codex session that is open now** (Linux). Click **How** for the steps: exit the app, send the agent the line that is shown, then **Connect app** and **Allow**. That agent keeps its knowledge, files and tools. Each message takes a little longer to start, text appears in whole pieces, **Stop** ends its city work but cannot interrupt its thinking, and the choice of model, tokens and plan limits do not apply. It ends when that session closes. Codex asks you to let the join commands run outside its sandbox, because the sandbox blocks the connection to the game. Read [SECURITY.md](SECURITY.md) first.

Login details are in [SECURITY.md](SECURITY.md).

## Other AIs than Claude
### OpenAI (experimental)
**Never tested with OpenAI's real service**: only with the real Codex program, a stand-in for OpenAI, and a local model. If something does not work, please [report it](https://github.com/HydrateFrequently/Subcontractor/issues) with the message from the chat window.
- **ChatGPT plan:** install OpenAI's Codex, run `codex login` in a terminal, and open the Subcontractor app. If Claude Code is installed too, choose Codex after a click on the agent's name under the title. The app finds `codex` by itself, or give its path with `--codex`.
- **OpenAI API key:** paste it under **Use API key**. You pay OpenAI for the use. The cost and the spending limit work as with a Claude key. The panel offers the models that your key can use and whose price the mod knows. It starts with GPT-6.2 Sol.

With a ChatGPT plan you get what Claude subscribers get: the city tools only, the choice of model in the middle of a chat, tokens, plan limits, **Stop**, standing instructions, and a chat that goes on. These things are different:
- Codex forgets its side of the chat when the app closes. The chat then goes on from its text, without the old tool results.
- Plan limits are shown only for windows of 5 hours and 7 days.
- Codex reports no cost, so hardmode uses OpenAI's price list.
- `--terminal` works with Claude Code only. In place of it, a Codex session that is open can join the game (Linux, step 7 above).

### A model on your own computer
Start one of these servers with a model that can use tools, then click **Local model** in the game. Leave the address empty to search this computer, or enter one.
- **[Colibri](https://github.com/JustVugg/colibri):** `./coli serve --model <folder>`
- **llama.cpp:** `llama-server -m <file.gguf> -c 65536`, with `--mmproj <file>` for a model that can see
- **Ollama:** set its context length to 64000 (`OLLAMA_CONTEXT_LENGTH=64000`). The default is often too small for the city tools; the mod says so.

All three were tested with Qwen4 35B, outside the game. The tools and rules alone take about 7,000 tokens, so use a context of 32,000 or more. A small model makes more mistakes: keep **Stay inside** on. The chat shows no thinking, and hardmode takes no fee.

## Subcontracting Office
A prompt is a contract, and only a **Subcontracting Office** signs new ones. Build one before the first prompt. It is a plain grey office block that the mod makes from one of the game's own buildings, in the Police & Administration menu, Administration tab, next to the City Hall. It unlocks with that tab (milestone 3 in the current game). Until then there are no AI contracts: prompts wait, and the agent can only look. Cheap to build, with an upkeep and power use that a small town notices. One per city.
- **Require a Subcontracting Office** in the game's Options, on the Subcontractor page, switches this rule off: then prompts need no office, also before milestone 3. It is on by default and counts at once, for every city (`officeRequired` in `ModsData/CityMcp/config.json`). You can still build an office, and one that works still gets its protest.
- It must have electricity and must not be switched off. Without a working office new prompts wait in the queue and start when it works again; a prompt that is already running finishes.
- Claude Code in a terminal (`--terminal`) can look at the city without an office, and try dry runs, but not change it.
- Only you can build, move or remove it: the agent's tools refuse.
- Protesters: the protest against AI planning is part of the mod. Protesters stand in front of a working office (a tight block at its entrance, then on the pavement in front) and at every data centre of the game (ServerFarm01, on the paved plaza at its entrance, then along the front), each holding up a protest sign in one raised hand, while the agent works and for a game hour after (at least 5 real minutes). They look like the city's own cims (the game's own bodies, clothes and hair), but they are not citizens: they are added for the protest only, have no home, trip or needs, count in no statistics, cannot be clicked, and stand still where the mod puts them. How many: 8 after the first prompt, 8 more for each prompt after it, at most 96 at each place, counted per city. `fakeProtestersMax` in config.json lowers that limit (0 to 96), and `"fakeProtesters": false` turns them off; both are read when the game starts. They are never saved: the game's save leaves them out, and the mod also takes them away before every save and puts them back after it. The buildings themselves are not changed, so an office or data centre that stood before works as it is. The city's own citizens chirp about it on Chirper now and then (when it starts, at 48 and 96, and when it ends; at most one every 4 minutes and never two in a row without one of the game's in between); those chirps are not saved either, so they are gone from the feed after a save. If the held sign cannot be made, protesters still raise their arm and get a plain sign at the hand instead. When a city is loaded, the mod makes one, checks it and takes it away again; if any check fails there are no protesters until the next start, and the log (CityMcp.log) says why.
- Outside a city, with the rule switched off, and when the mod could not make the building or find the Administration tab (for example after a game update), no office is needed. The game's log then says why.
- A save with the office loads without the mod too: the game keeps it as an unknown building that can be bulldozed, and it comes back when the mod is installed again.

## Tokens and plan limits
Above the status line the chat window shows the tokens since your last message (a plan's helpers included, as a plan is built after one message) and of the whole game session, for example "Since your message 12.3k in · 1.1k out · session 240k". Input counts cache reads and writes too, so it is larger than the new text you send.
- With your Claude plan (through Claude Code) a thin bar follows for each limit Claude Code reports, such as the 5-hour session and the weekly limit, with the percentage used and when it resets, in your own time. Claude Code reports them by itself during a prompt; when it has not, no bar is shown.
- With a ChatGPT plan (through Codex) it works the same.
- With your own API key or a local model there are no plan limits: only the tokens are shown, next to the money spent.

## Selecting an area
The chat window has Box, Circle, Freeform, District and Pick. Drag on the map (click for a district); right-click cancels.
While one of them is open, its button reads **Done**, a line in the window and a hint beside the mouse say so, and **Esc** or **Done** closes it. Sending a prompt closes it too and keeps what you selected.
**Pick** lets you click the roads and junctions the agent should work on; click one again to drop it. The window says how many are picked, and the cross beside them clears them.
The agent's builds do not wait for an open area tool or Pick, only while you draw. They do wait while you use one of the game's own tools other than roads, placing, zoning and bulldozing; the window then says "Waiting: …" until you close it with Esc.
The area stays outlined and is sent with every prompt until you choose Remove.
**Stay inside** is on for every new area: the mod then refuses to build, move, zone or demolish outside it, for every connected program. Click it to allow work outside, for example to connect a road.
It looks at the middle line of roads, the lot of buildings and the centre of zone cells, with 1 m of tolerance. Trees that the game clears beside a new road or building may be up to 8 m outside. For transit lines it looks at the stops, for districts and work areas at the whole outline, and for terrain and water sources at the circle. Taxes, budgets, policies, names, line settings and saves have no place on the map, so it does not cover them.

## Road services
The agent can add and remove crosswalks, traffic lights, stop signs, turn bans, wide sidewalks, grass, trees, sound barriers, lighting and similar, on a segment, one side, one end or a junction. It can place a roundabout on a junction.
They need the same unlocks and cost the same as for you. For a roundabout, Stay inside looks at its centre.

## Moving roads, trees and props
The agent can change existing roads in place, without demolishing and rebuilding them:
- `move_node` moves a junction or road end. The segments at it follow, and straight ones stay straight.
- `move_segment` bends a segment through a point, makes it straight, or shifts it together with its nodes.

Road moves are free, like with the Move It mod. Roads that belong to a building and fixed pieces such as bridge spans cannot be moved. Tested in the game, also beside houses and with traffic.

As in the game itself, moving a road lays out its zoning again, and zoned buildings beside it can be taken away. The tool says beforehand how many zoned cells and buildings the moved roads carry, so the agent can tell you. Undo puts back only the road, not those buildings or the zoning.

`move_object` moves a tree or prop that stands on its own, and can turn it. It works like the game's own Move button: the same things can be moved, a tree keeps its age, and it costs the game's moving fee. Trees and props that belong to a building or road move with it instead. Tested in the game with a tree, also its undo.

Pipes and power cables that only go underground stay at their depth, so building them no longer raises the ground.

Stay inside applies to all moves, and the agent can undo them.

## Roads that continue yours
The game normally joins a new road with the straight one it continues. For the agent's roads the mod switches that off, so that undo never touches your part. The same goes for places where it removed a side road. You can see an extra joint there. It goes away when you change the road yourself.

## Districts, work areas, transit
- Districts: make, reshape, name, remove, and set their policies.
- Work areas: the agent places farms, mines, landfills and similar, and draws their area. The game's own distance limit applies.
- Transit: it places stops beside roads and makes lines through stops and platforms, with colour, schedule, ticket price and number of vehicles. A line can only use stops; points on the way are not supported. Vehicle models are chosen by the game.

## Highways and interchanges
- `build_network` builds a whole highway network in one call. The agent names the places and says which joins which; the mod lays the highways round water and hills, makes the interchanges to measure with Instachange, and works out bends, heights and bridges. A preview shows a picture, the price and what does not fit, with an offer where there is one. One undo takes all of it back.
- `save_blueprint` keeps an interchange that you built yourself, so that the agent can place it again elsewhere.
- `check_traffic` says which open ends reach each other, which directions are missing, and where traffic is slow.
- `place_interchange` puts an interchange on an existing highway: Instachange makes one to measure for the lanes and the land, and Subcontractor replaces that stretch and joins both sides. Where Instachange finds none, or the game refuses it, the mod takes a ready-made one that fits. Its answer names other types that fit, so the agent can look first with `dry_run` and then build the one it chooses. Undoing a placed interchange gives no money back.
- `solve_interchange` does the same with every size and angle open to the agent, also for two new highways that cross.
- `build_highway` builds both carriageways through a few rough points: straight lines with wide bends, as level as the land allows, with bridges over water and roads. It can start and end at open ends, such as those of an interchange, named by a place near them. When the line does not fit, it builds the nearest one that does and says what is different.
- `road_calculator` says, without building, whether a highway or ramp fits between two places or from partway on a highway, with its price, bends, slope and the roads it crosses. When it does not fit, it gives one way that does, or how far an interchange has to move.
- `survey_site` sums up a place for planning highways: heights, land and water, open highway ends, existing highways, the narrowest water crossings, and what stands in the way.
- `even_slope` gives a stretch of ordinary road segments one even slope.

## Terrain and water
The game has no checks for these, so the mod has its own:
- Terrain: circles of up to 250 m radius, at most 100 m up or down per request, also for slopes, only on your own tiles. It is refused near roads and buildings unless you ask for it. It cannot be undone, except with the backup.
- Water sources: up to 100 m radius and 30 m of height. The mod estimates the lake first, and refuses it when it would reach roads or buildings or run away. The estimate can be wrong.

## Big builds in areas
For a big build, such as a suburb, the agent can propose a plan instead of building at once: main roads, and up to twelve numbered areas with one purpose each. The map shows their outlines, and the chat window lists them with their estimated cost and anything to be demolished. A plan needs an estimate for each area and for the main roads, and that total is what you approve. A new plan does not replace one that is partly built: press End or Close first.
A box, circle, freeform area or district of more than about 600 m is split into numbered parts of 400 to 800 m while you drag it out, and the agent's plan uses those parts and numbers. A small job in a big selection is still built directly. An area too big for twelve parts of 400 m is not split, and the chat says so.
**Build all** or **Build next** starts it. The mod builds the main roads, then fresh helper conversations build the areas, several at once (three unless you choose otherwise). Areas side by side, or closer than 40 m, never build at the same time: the ones apart go first, and the rest fill in beside finished neighbours. The game still makes the changes one at a time. A helper sees only its area, its brief and a 50 m margin around it, with a list of the open road ends and junctions there to join. The mod refuses its changes outside the area, except a road that crosses the edge to end on an existing junction, road or road end up to 50 m past it. It also refuses demolitions not listed in the plan, and helpers do not demolish the plan's main roads. Everything the plan builds, the main roads and mending included, counts against the approved cost. When it is used up the plan pauses, unfinished areas wait, and **Continue** says how much more it approves.
After each area the mod checks, without AI, that the roads are joined, no street stops short of a road ahead (up to 50 m, on either side of the border), main roads do not end in the middle of the plan, the zoning is there, and new buildings have power and water. A failed check goes once to the planner's model, then to you. A helper that changes nothing has failed too: its area gets one new helper, then needs you. The mod builds every main road it can; those in the way go to the planner's model with their plan and reason, and the game then looks whether they are there. No area starts without its main roads: after two tries the plan pauses and says which are missing. The agent can read the open plan back with its coordinates (get_plan), also in a later conversation. **Stop** also ends the main roads between two roads, and they have a time limit of 10 minutes.
**Helpers**, in the same panel as the model, chooses the helpers' model, Haiku, Sonnet (the default) or Opus, and how many work at once, 1 to 4. **Off** turns plans off: areas are not split and the agent builds everything itself. A plan that is already running goes on. Only with Claude Code through the app; each helper is a Claude Code of its own on your computer, so several at once use your plan's limits faster. When the AI service is busy, fewer work at once and the area tries again later. When your Claude plan's limit is reached, the plan pauses at once with the time it resets, and the unfinished areas wait for **Continue**.
When all areas have run, their outlines leave the map, except those that need you; pointing at an area in the list shows it again. The list shows each area as waiting, working (with what its helper does), checking, done or needs you, in the same colours as on the map. **Stop** beside an area stops that helper only; the chat's Stop stops them all and pauses the plan, and **Continue** goes on. A helper that fails, makes no progress for 5 minutes or fails its check does not stop the others: its area waits for you at the end. **Undo** beside a finished area takes back that area's own changes, also when its neighbours were built at the same time; when a later neighbour joined its roads, the chat says where to look. The whole plan counts as one contract, and its approved cost is shared by all helpers.

## Undo
The agent can take back its own latest changes, newest first, up to 100 since the city was loaded. Ask it to.
What you changed after the agent stays as you made it. When one of the agent's roads was joined with another one, or its type was changed since, that road stays and undo says so; the rest of the same change is still taken back, and a road it replaced is then not built again on top.
A removed district or line comes back with a new id, its name, policies and services. A line starts again with new vehicles and no waiting passengers.
Demolished things, roads included, terrain and money do not come back, and refunds follow the game's rules. That is why the agent asks before it demolishes roads that were there before its work.
**Backup** with its time, at the bottom of the chat window, loads the latest backup. After 30 idle minutes a new backup takes its place, and that one contains the agent's earlier work; the older ones are in the game's Load menu. Everything since the backup is lost, so it asks twice. Only you can press it.

## Points on the map
While the cursor is in the text box, hold **Shift** and click the map: the prompt gets a line with that place, such as `Point A 120, -340` (x to the east, z to the north, in metres). The next clicks become Point B, Point C and so on, and each new prompt starts at A again. Then write what to do with them, for example "Build a highway from A through B to C". The game's own tool does not react to these clicks.
Each point is marked on the map with a ring and its name: blue while it is in the text box, yellow once it is sent. Delete the point from the text and its marker goes too. The markers of a sent prompt stay until the agent has finished it, and with a plan until the plan is built or ended; when the agent asks you something first, they stay for your answer. **Clear markers** in the window removes them all at once, and takes the points out of the text box; prompts that you already sent stay as they are.

## Chat window
- **Enter** sends, **Shift+Enter** starts a new line, **arrow up** brings back earlier prompts.
- While the agent works you can type up to five more prompts. They run in order, each with the area that is selected when it starts. **Edit** takes one back into the text field. After **Stop** or an error they wait until you click **Continue**.
- Each finished tool call is one grey line.
- The compass in the title turns with your camera: the letter in the middle is where you look, the ones around it where each direction is on your screen. Its north is the agent's north, so "the western ramp" is on the side of the W.
- **Text size** is in **Settings** (the sliders at the top right), from 10 to 20; 12 is the usual size. Buttons and icons follow it, and the window grows if it has to. **Disconnect** and **Connect another** are there too.
- The trash can at the top clears the chat. **Stop** is beside Send while the agent works.
- When many cards are open at once, they scroll between the chat and the text box.
- Drag the window by its title bar to move it, and resize it by its bottom-right corner. A double click on the title puts it back in its own place, and on the corner back to its usual size.

## Standing instructions
Click the page at the top right of the chat window (**Instructions**, also in **Settings**), then **New file**, to write a `CLAUDE.md` or other `.md` files with what the agent should always do, such as "Use roundabouts, not traffic lights".
- There is one set for all cities, and each city can have its own. The agent gets both, and the city's own files count more. This works with the app and with an API key.
- A city is known by the id that the game keeps in its saves, so its files stay with it when you rename it, and two cities with one name stay apart. All saves of one city share them, also when you play on from an old one.
- A change counts from the next prompt. Your prompt counts more than the files.
- **Guides from the mod**: `How to build.md` (the agent's building style: ready-made layouts, street grids, utilities), `City planning.md` (roads, zoning, industry, utilities), `Interchanges.md`, `City layout.md` and `Road design.md` come with the mod and are on from the start, for people who write no instructions. Your own files count more. **Turn off** switches one off; **Edit** makes your own copy, which updates never change, and the list says when the mod has a newer text. The interchange guide is sent only when the agent looks for ready-made interchanges, or when none fits and it may build one by hand. `City layout.md` (centres, districts, blocks, parks, edges) and `Road design.md` (spacing of main roads, junctions, lanes, highways through a city) cost nothing in small jobs: the agent reads them before it plans a district, a town or several main roads, and a plan made without them is sent back once. Each helper gets the short part of `City layout.md` about filling one area.
- **Fixed parts**, at the end of the list, show the rest of what the agents are told: their role, how the tools work, and what protects your city, such as asking before demolishing roads. You can read these but not change them.
- They are plain files in `ModsData/CityMcp/instructions`, so you can also edit them there. The files of a city are in `cities`, in a folder with its name and id: rename that folder if you like, but keep the id at the end. Other folders are not read. A guide is a file there only when you made your own copy.
- At most 20 files, 8,000 characters each and 24,000 together; when there is too much, the city's own files are kept first. The list says when a file is not used. Claude reads them once per chat, so long files cost tokens.
- **Remove** renames a file to `.md.old`, which the agent does not read.
- They cannot lift the game's checks or give the agent more tools. `--terminal` does not use them: there your own Claude Code reads its own `CLAUDE.md`.

## Chat log
Every chat is written to `ModsData/CityMcp/chats` while it happens, so it survives a crash. After a game start or **Clear**, **Load** brings back the last chat.
The agent then continues it. When the Subcontractor app was restarted too, the agent gets only the end of the chat as text (up to 12,000 characters), without the old tool results, which costs fewer tokens. Without **Load**, the agent starts fresh.
The newest 50 chats are kept. **Clear** does not delete the log; delete the files yourself. Set `"chatLogs": false` in `ModsData/CityMcp/config.json` and restart the game to switch it off.

## Job log
Off by default. Set `"jobLogs": true` in `ModsData/CityMcp/config.json` and restart the game.
Each prompt then gets a folder in `ModsData/CityMcp/jobs`, with the prompt, the area, the tool calls made while it ran (long arguments and results are cut), the answer, the city's money, and pictures of your screen and of the map before and after.
Calls from `--terminal` outside a chat prompt are not logged. Nothing is sent anywhere. One log holds up to 20 MB of text, and the oldest folders are deleted when the log is larger than 500 MB.

## Diagnostics
Off by default. Set `"diagnostics": true` in `ModsData/CityMcp/config.json` and restart the game when you want to report a frame-rate drop.
`Logs/CityMcp.log` then gets a line for every slow frame (at most one every 10 s) with what was going on: whether the agent was working, how many protesters stood, the game speed, the camera position and the garbage collector. Once a minute it also notes the average frame rate. Nothing is sent anywhere. It also shows the **Standard test** button in **Settings**, a fixed set of builds for finding faults, and adds lines about the protest places, the signs and the agent's plans.
Without diagnostics, `Logs/CityMcp.log` holds one line each for the start (version, the app's files, the server's port), the office and the protesters' start-up checks, a program connecting or disconnecting, a protest chirp sent, and every warning and error. No prompts, answers, keys or digits.

## Overlaps and Anarchy
The agent always follows the game's costs, unlocks and placement checks. With the Anarchy mod turned on, it can also build with overlap, like you can.
Anarchy lifts more checks for your own tools, such as city limits and steep slopes. Subcontractor keeps those on for the agent.
The agent can also use Anarchy to protect objects from being hidden, or to lock them in place.

## Traffic and Traffic Manager
The agent can look at the lanes of a junction: where each lane leads, who gives way, the light phases and the speed limits. This works without any other mod.
With the Traffic mod, it can also choose which lane leads where, including connections that the mod marks as unsafe, and set who gives way.
With the Traffic Manager mod, it can set light phases, link the lights of several junctions, set speed limits and vehicle rules per lane, and let several buses board at once. That last setting counts for all your cities.
These changes are free and can be undone. If an update of one of these mods changes how it works, Subcontractor leaves it alone and says so.

## Hardmode
The AI's cost is paid from the city's money. Set `"hardmode": true` in `ModsData/CityMcp/config.json` and restart the game.
- Flat rate: `hardmodeRate` is the city money per US cent, 10000 by default. The cost is the one Claude Code reports, also when you have a subscription.
- The fee is taken after each prompt, also after a stopped one, and shown in the chat. With no money left, new prompts are refused.
- If Claude Code has to be killed, its last prompt may be free. Cities with unlimited money pay nothing.
- It covers the in-game chat with the app or an API key, not `--terminal` and not `--join`: an open session does not report what a message cost.

## Safety
- The server listens on 127.0.0.1 only, needs a paired session and refuses browser requests.
- A backup save named `Subcontractor backup <date>` is made before the first change after a city is loaded, and again after 30 idle minutes.
  Backups are never deleted automatically.
- Building uses the game's own validation and costs. A rejected step changes nothing. An unknown or wrongly written argument, such as a misspelt `dry_run`, is refused. A road of several segments is checked in full first, and when one still fails, the others are removed again.
- Roads and placed buildings that were there before the agent's work (everything, after a save is loaded) are demolished or changed to another road type only when the agent says you agreed. That is checked in the mod, not only asked of the agent, and it is told to ask you first. Pieces of an older road that a new road splits stay older. Helpers of a plan have a stricter rule: only what the plan built or lists.
- With **Stay inside** on, renaming something or a district outside the selected area is refused too.
- **Stop** and **Disconnect** end running work before its next step.
- The agent can make 20 saves per game start, at least 30 seconds apart.
- The agent never moves your camera, mouse or keyboard focus. It reads the game's live data directly, and can ask for a map image drawn from that data when layout matters.
- Building needs the game's single tool slot. With a road, placement, zoning or bulldoze tool open, the agent borrows it for a few frames at a time while you are between two jobs, and then your tool goes on with the same settings.
  It waits while you have a point placed, are dragging, moving something or have any other tool open. The chat says what it waits for. Work waits until you press **Stop** or the prompt ends.
- Your own preview can flicker for a moment while it builds. A click in exactly those frames can be lost; it picks moments when clicks are unlikely.

## Performance
- Idle: one integer check per frame, plus a chat check 10 times per second.
- Requests run inside a 2 ms budget per frame (`frameBudgetMs`). One large query can exceed it; `get_mod_stats` shows the worst frame.
- JSON, JPEG and network work run off the main thread.

## Not supported yet
Points on the way of a transit line, choice of vehicle models, painting of natural resources, and the map editor.

## Build and test
`CityMcp.csproj` compiles with no Unity editor (`dotnet build -c Release`, with the game's managed DLLs found through the toolchain's environment variables); the build and publish scripts stay on the author's computer. `tests/run.sh` runs the server, login, attacks, bridge and map maths outside the game, with a stand-in for Instachange. `tests/test_windows.sh` runs the app with Python for Windows in Wine. `tests/test_ui.py` tests the chat window in headless Chromium with the game's own UI library. `tests/test_window.py` tests the app's window and tray icon on a Linux desktop.

## License
GPL-3.0, see [LICENSE](LICENSE). The font `ui/CityMcpMono.ttf` is DejaVu Sans Mono under its own license, see `ui/CityMcpMono-LICENSE.txt`. The protest signs are lettered in Permanent Marker by Font Diner, under the Apache License 2.0, see `art/fonts/LICENSE.txt`.
