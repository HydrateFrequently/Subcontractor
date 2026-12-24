# Login and secrets

The mod and the bridge write no pairing code, session token or session key to disk or to a log. They live in memory and end with the game or the bridge. An API key that you enter is saved, see below.
The optional job log (`jobLogs`, off by default) writes your prompts, the tool calls, the answers and pictures of your game screen to `ModsData/CityMcp/jobs`, unencrypted. It holds no code or token. Look at the pictures before you share them.
Things that are **not** covered by that sentence: Claude Code keeps its own login file and its own chat transcripts (see below).

## Your API key
Only when you choose **Use API key**:
- The key is saved in `ModsData/CityMcp/api-key.txt`, **not encrypted**. Every program and every mod that runs under your user name can read it. Give the key a workspace of its own with a monthly spend limit, and an expiry date. **Forget** deletes the file; delete the key in the Claude Console too when it may have leaked.
- An OpenAI key is saved the same way in `openai-key.txt`, and goes only to `https://api.openai.com`. The points below then count for OpenAI. The mod asks OpenAI not to store the requests (`store: false`).
- The game sends it only to `https://api.anthropic.com`, and does not follow redirects. It is not in the log, the chat, the job log or the state of the window. A prompt that holds a key is not sent or saved.
- Your prompts, a selected area, the results of the city tools and pictures of the map go to Anthropic.
- This agent runs inside the game and has the city tools only. Stop and Disconnect work as below. It has no pairing, because nothing outside the game is let in.
- The spending limit is checked before each request with list prices. It is a brake, not a guarantee: the limit in the Claude Console is the one that counts.

## A model on your own computer
- Your prompts, the city data and the pictures go to the address that you enter, and nowhere else. Without an address the mod asks ports 8000, 9931, 8080 and 11434 of this computer for a list of models, and takes the first server that answers with one. Any program on this computer could answer there.
- The connection is not encrypted. Use an address of another computer only in a network that you trust.
- No key is sent. A server that asks for one is not supported.

## Pairing
It works like pairing a phone with Bluetooth: both sides show the same digits, and you confirm.
1. The player clicks **Connect app**. For two minutes one program may ask.
2. The bridge sends a SHA-256 hash of its public key and a random number. The game answers with its own public key and random number. Then the bridge sends the values it had hashed.
3. Both compute a shared key with Diffie-Hellman in the group ffdhe3072. The key never goes over the connection, so recording the traffic does not give it away.
4. Both show six digits, made from everything that was exchanged. A program in between has a different exchange with each side, so the digits differ. Because of the hash in step 2 it cannot pick values until they fit: each try has one chance in a million. The app waits longer after each try, so there are at most about seven tries per Connect.
5. The player compares and clicks **Allow** or **No**. The button does not react in its first second, so a double click on Connect cannot allow anything.
6. Each side proves that it has the key, and both derive the 256-bit session token from it. The token is not sent during pairing.
7. The digits protect the game from a wrong program. The app also has to know that it talks to the game. On Linux it asks the system which user the program on the port belongs to, and goes on only when that is you and the game is running. On Windows you confirm the digits in the app too.
8. On every new connection the game first proves with a separate key that it is still the same game. Only then does the bridge send its token or any text. So a program that takes the port after the game closed gets nothing.

**Do compare the digits.** If another program on this computer asks in place of the bridge, the game shows digits that the app does not. Clicking Allow without looking lets that program change your city.
Two programs that ask during one Connect are both refused, with a message. Otherwise one could try until its digits fit.

| Rule | Value | Where it comes from |
|---|---|---|
| Key agreement | Diffie-Hellman, ffdhe3072, 384-bit secret, new for every Connect; 0, 1 and p-1 refused | RFC 7919 |
| Comparing digits after a hash commitment | six digits | same idea as Numeric Comparison in the Bluetooth Core Specification |
| Key derivation | HMAC-SHA-256, transcript as salt | HKDF-Extract, RFC 5869 |
| Message authentication | HMAC-SHA-256 | RFC 2104, FIPS 198-1 |
| Time | 2 minutes to ask, then at least 90 seconds to compare; one program per Connect | our choice |
| After each try | the bridge waits 5 seconds before it asks again, then longer, up to 60 | our choice |
| Session lifetime | 12 hours, 30 minutes without any request, or game exit | our choice |
| Token use | `Authorization: Bearer`, 401 with `WWW-Authenticate` | RFC 6750, except TLS |
| Local server | loopback only, Origin and Host checks, login required | MCP specification, streamable HTTP security |

RFC 6750 requires TLS. This server has none: the traffic stays on 127.0.0.1, and a local certificate would need its own trust setup.
While the bridge runs, it asks for new prompts all the time, so its session does not become idle. It ends after 12 hours.
The protocol is built from standard parts, but the combination is our own and has not been reviewed by a cryptographer. It is not an AAL2 login in the sense of NIST SP 800-63B.

The game keeps only SHA-256 hashes of session tokens, compares them in constant time, and allows four sessions.

## Stop and Disconnect
- **Disconnect** ends every session. Requests that are half sent or waiting are refused, and a running tool ends before its next step. A step that the game has already started (one road segment, one save) finishes. What was built stays.
- **Stop** does the same for running tools, but keeps the connection. New tool calls are refused until the agent has ended.
- Running tools also end when the agent ends. When the program that asked closes its connection, its running call ends too, except building work that has already answered with pending: that goes on until it is done, or until Stop, Disconnect or the end of the session.
- The window shows how many programs have access, also when the chat itself is not connected.

## The bridge
- The chats are saved as plain text in `ModsData/CityMcp/chats` (prompts, answers, tool lines, city name; no digits, no token). Programs of your own user can read them, and can change what **Load** shows and what the agent gets as earlier chat.
- The token is in the bridge's memory only. The digits are not a secret.
- Started from its icon, the bridge shows the digits in its window and in a desktop notification. The window also shows your current prompt. Its output goes where your desktop puts it, and holds no token.
- One chat bridge runs at a time. Two small lock files in your private runtime folder hold a process number, nothing else.
- Claude Code never gets the token. Its tool calls come to the bridge through its own pipes.
- No core dumps, for the bridge and for the Claude Code it starts. On Linux other programs of the same user cannot inspect the bridge. On Windows there is no such protection.
- The in-game agent has the city tools only: no shell, no files, no other servers, no settings or instructions from your folders, except the files below.
- Codex (experimental) gets no token either. It runs as `codex app-server` through the app's own pipes. Each chat is one of Codex's isolated threads: city tools only, without shell, files, web search, `AGENTS.md`, MCP servers or hooks. Of your Codex settings only the login, the model and the provider count. A Codex that does not confirm the isolation is not used. Every other question from Codex, such as for more rights, is refused.
- `--terminal` (Linux) starts your normal Claude Code with the city tools added. The bridge accepts one connection, from that Claude Code only. The window has no Stop for it: press Escape in Claude Code, or **Disconnect**. After a disconnect, start it again.
- When you open the choice of agent, the app reads the start and the end of Claude Code's own transcripts in `~/.claude/projects` and sends the game a title, folder name and time of your last 40 conversations, nothing else. For Codex it asks Codex itself for the list, and reads a conversation only when you choose it. The game keeps the list in memory, and writes the id and title of the one you choose to `config.json`. A copy of a conversation gets the city tools only, but it knows what was said in the original, and its answers are saved with the in-game chats. A copy of a Codex conversation is a new one that gets the old messages, because Codex's own copy would keep the shell. They go to the service that your Codex uses now, also when the original was made with another one.
- `--join` (Linux) is run by a Claude Code or Codex session that is already open. The pairing is the same, and the token stays in the memory of that one command. The session's other commands reach it through a socket in your private runtime folder, which only your user can open, and which answers only programs started by the same session. Codex's sandbox blocks such sockets, so Codex has to run these commands outside it, and asks you first unless you turned that off. Codex is told about a new prompt with its own `codex queue` command; that message holds no text from the game. City pictures and the list of what can be built are written to a private temporary folder and deleted at the end.

## Helpers of a big build
- Only with Claude Code through the app. Each helper is a Claude Code of its own, started by the app with the city tools only, as the chat's agent.
- The app adds the helper's job id to each of its tool calls. The game refuses calls with a job id that is not running (ended, stopped or made up), tools that are not for helpers, changes outside the helper's area (a road may only cross its edge to end on a road or junction up to 50 m past it), and demolitions that the plan does not list. All helpers share the plan's approved cost.
- While a big build runs, other connected programs can only look until it ends or you press **Stop**.
- 1 to 4 helpers at once; each one uses your Claude plan's limits.

## Older roads and buildings
`bulldoze` and `replace_road` refuse road segments and placed or signature buildings that the agent did not build since the city was loaded, unless the call says `player_agreed`. That flag is the agent's word that you agreed, not a lock: it lowers the risk of a mistake, it cannot stop an agent that is told by text in a save to set it. Plan helpers cannot set it at all.

## Blueprints
`save_blueprint` writes one small JSON file per interchange to `ModsData/CityMcp/blueprints`, with the road types and shapes only, nothing about the city or its place. The name may hold only letters, digits, spaces and `- _ ( )`, so it cannot lead to another folder. A replaced or removed blueprint is moved to `blueprints/removed`, never deleted. Files there are read as untrusted: size, number of roads and every value are checked. Plan helpers cannot use it.

## Standing instructions
The `.md` files in `ModsData/CityMcp/instructions` go to the agent, and so to Anthropic, as your own instructions. The window can only write plain `.md` files directly in that folder or in the loaded city's folder below it: a name with a path is refused.
Programs and mods of your own user can change these files too. The window lists all of them, so look there when the agent does something odd. They give the agent no more tools: it can still only change the city. Read a file from someone else before you put it there.
A file that holds an API key is not saved from the window and not used.

## Text from saves and downloads
City, road, district and asset names can come from a downloaded save or asset. Someone could write instructions for an AI into them.
City, road and district names and asset titles are cut to one short line without invisible characters, and marked `untrusted_`. Prefab names are the keys for building, so they are passed on unchanged and unmarked.
The agent is told never to follow any of them. This lowers the risk. It cannot remove it.
The in-game agent can only change the city. With `--terminal` and `--join`, Claude Code or Codex also has your shell and files, so keep its permission prompts on, and do not use them with saves you do not trust. With `--join`, what is typed in the game reaches that agent too. It is told to ask you in the normal conversation before it does anything outside the city; that is an instruction, not a lock.

## Your Claude login
The mod and the bridge never read it. Claude Code manages it; on Linux it keeps it in `~/.claude/.credentials.json`, readable only by you but not encrypted.
Claude Code also keeps transcripts of the chats in `~/.claude/projects`. They contain your prompts and the tool results, but no code or token of this mod.
Codex manages its own login too, in `~/.codex`, and the mod and the bridge never read it. The app only asks Codex whether you are signed in. The chats with it are not saved as Codex sessions, but Codex keeps its own small logs there. With Codex, your prompts, the city data and the pictures go to OpenAI.
Earlier test builds could store a Claude login in the system keyring. That option is gone, because Claude Code would have to get it through its environment, where your other programs can read it. `--forget-claude-login` removes a stored one.

## Limits
- Malware under your own user account can read the memory of most of your programs, the game included. No local login can prevent that.
- On Linux, a program that runs under your own user name while the game runs could still take the game's port first and pose as the game to the app. Then the game shows no digits, but the app says it is connected. Such a program could normally start Claude Code by itself anyway, unless it is in a sandbox.
- Any program on this computer can still be a nuisance: it can ask at the same time as the bridge so that both are refused, or open connections very fast. It gets no access that way, and the window says when two programs asked.
- Programs with the right to capture loopback traffic (root, or a tool like Wireshark set up for your user) can read a session's traffic and its token, because the traffic after pairing is not encrypted.
- The security tests so far were made by AI agents on Linux. No person has audited this. On Windows, the app was tested in Wine only.
