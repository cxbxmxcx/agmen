# How Agmen works

This page is for the curious, and for anyone about to change the code. You don't need it to use Agmen. The [user guide](guide.md) covers that.

## The short version

- **A tab is a real terminal.** Each agent's own program runs in it, as it would in Windows Terminal. Agmen doesn't talk to any model.
- **Agents reach Agmen through tools.** Every agent in a tab gets a small tool server. When an agent calls a tool such as `message_child`, Agmen checks who is asking and does it.
- **Agmen reaches agents by typing.** A message goes into the other session's prompt, followed by Enter.
- **Status comes from the agents' own records**: their session files, hooks, logs and what they announce in the terminal.

```mermaid
sequenceDiagram
    participant P as Parent session
    participant A as Agmen
    participant C as Child session
    P->>A: message_child: "Fix the cache"
    Note over A: Who is calling?<br>Is that its child?
    A->>C: Types it in, once the child is free
    Note over C: Does the work
    C->>A: message_parent: "Fixed, and the tests pass"
    A->>P: Types the report in
```

## Terminals

Each tab runs its agent on a Windows pseudo-console (ConPTY), with Microsoft's OpenConsole as the host. Windows Terminal's control draws it, through the MIT-licensed [EasyWindowsTerminalControl](https://github.com/MitchCapper/EasyWindowsTerminalControl) wrapper.

## The tools sessions get

Each agent starts `Agmen.exe --mcp` as a tool server. It speaks the [Model Context Protocol](https://modelcontextprotocol.io) over standard input and output: version 2026-07-28, and the earlier versions that begin with a handshake. It passes each call to the running Agmen over a named pipe that only your Windows account can open. Outside Agmen, the server offers no tools.

**Agmen works out who is calling.** It follows the caller's process up to the tab it runs in, and checks the live tree before it does anything. A session can't claim to be another one.

**Every session**

| Tool | What it does |
|---|---|
| `spawn_child` | Starts a child with its first task, on any agent, in any folder. `model` and `effort` are optional. `inherit_context` gives it the caller's conversation, and `resume_session_id` reopens an earlier one |
| `message_child` | Sends a child a message |
| `read_child` | Reads what a child has been doing, without interrupting it |
| `list_children` | Lists the caller's children, with their status and waiting messages |
| `update_child` | Sets a child's color and the one-line summary on its card |
| `message_parent` | Reports to the session that started this one |
| `list_siblings`, `message_sibling` | Find and message the other children of the same top-level session |
| `read_handoff`, `search_handoff` | Read the conversation this session inherited, page by page, or find text in it |
| `get_working_memory` | Reads the session's [working memory](guide.md#working-memory) |
| `list_projects` | Finds your project folders |
| `whoami` | Says where the session is in the tree |

**The primary session, as well**

| Tool | What it does |
|---|---|
| `list_sessions` | Lists every session in the workspace, with its status |
| `read_session` | Reads what any session has been doing |
| `focus_session` | Brings a session to the front |
| `notify` | Shows you a Windows notification |

A workspace that runs a plugin adds [a few more](plugins.md#what-the-sessions-get).

**When a child finishes**, Agmen tells its parent, with the start of the child's reply. If the child already reported with `message_parent`, there's no second note.

## How Agmen knows what an agent is doing

| Source | What Agmen reads from it |
|---|---|
| `~/.claude/sessions/<pid>.json` | Claude Code's running sessions: process, session ID, folder, name and status |
| `~/.claude/projects/<folder>/<session id>.jsonl` | Claude Code's conversations, with their tokens |
| What Codex announces in its terminal (`OSC 7501`: idle, working, blocked, done) | Whether Codex is working, waiting for you, or back at its prompt |
| `~/.codex/sessions/…/rollout-*.jsonl`, and Codex's `notify` command | Codex's conversations, tokens and the end of each turn |
| Antigravity's hooks, its log and its `transcript.jsonl` | Antigravity's status and conversations |
| `<folder>/.git` | Branch, commit and remotes, read from the files without running git |

If you moved an agent's folder with `CLAUDE_CONFIG_DIR` or `CODEX_HOME`, Agmen reads it there. Set the variable in Windows, not only in a shell's profile, so that Agmen has it too.

## Starting an agent

Agmen starts each agent with the environment a new terminal would have, so it finds the same commands and sign-ins.

- **Claude Code and Codex** get the tool server, Agmen's instructions and their settings on the command line. Nothing is written to their config files.
- **Antigravity** reads such things only from its global config, which is why it needs [Connect](guide.md#connecting-antigravity).

**The primary** is an ordinary session in a folder of its own, `primary` in the workspace's data folder. Agmen writes the instructions there before each start: `CLAUDE.md` for Claude Code, and `AGENTS.md` for Codex and Antigravity. The tool server offers it the extra tools because of the tab it runs in, whichever agent that is. A Claude Code primary loads only Agmen's tool server.

**First messages.** A Claude Code child gets its first task typed in once it's at its prompt. Codex and Antigravity take theirs on the command line.

## Working memory

After each turn, Agmen runs Claude Code once, without tools, on what the turn added and the notes so far. It writes the two notes back. The session itself isn't involved until Agmen starts it over, and the fresh session then reads the notes with `get_working_memory`.

## Updates

Agmen asks GitHub for the latest release, downloads the setup when it's newer, and keeps the file only if its SHA-256 matches both the checksum in the release and the digest GitHub gives for it. Installing closes every workspace, runs the setup without questions and opens the workspaces again.

## Going further

- [CONTRIBUTING.md](../CONTRIBUTING.md) has a map of the code and how to build it.
- [PLAN.md](PLAN.md) records the design decisions, what each agent's command line supports, and what testing found.
- [SECURITY.md](../SECURITY.md) says what Agmen can do on your computer, and who can talk to it.
