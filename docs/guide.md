# Agmen user guide

Every feature, one section at a time. If you're new, [Get started](../README.md#get-started) has you running in four steps, and [Find your way around](../README.md#find-your-way-around) names the parts of the window.

**Sessions**: [Start one](#start-a-session) · [What a card shows](#what-a-card-shows) · [Status, badges and alerts](#status-badges-and-alerts) · [A card's menu](#a-cards-menu) · [Switch agents, or fork](#switch-agents-or-fork) · [Inspect a session](#inspect-a-session) · [Working memory](#working-memory)<br>
**Working together**: [Parents and children](#parents-and-children) · [The primary session](#the-primary-session) · [Messages between sessions](#messages-between-sessions)<br>
**Keeping order**: [Workspaces](#workspaces) · [Restore and History](#restore-and-history) · [The session panel](#the-session-panel)<br>
**Agents**: [Agent settings](#agent-settings) · [Connecting Antigravity](#connecting-antigravity) · [Your MCP servers](#your-mcp-servers-in-every-agent) · [How the agents differ](#how-the-agents-differ)<br>
**Reference**: [Links and files](#links-and-files) · [Keyboard shortcuts](#keyboard-shortcuts) · [Installing, updating and removing](#installing-updating-and-removing) · [Settings and files](#settings-and-files) · [Command line](#command-line)

---

## Start a session

Click **+ New session ▾**, pick an agent, then pick a folder. **Ctrl+Shift+T** skips the menu and uses the agent you picked last. An agent Agmen can't find shows as **(not installed)**; install it, and it's there the next time you open the menu.

The agent runs in the tab as the real program, in Windows Terminal's own terminal control. Its commands, plugins, permission prompts and status lines all work as they do in a terminal.

The first time an agent works in a folder, it asks whether you trust that folder. Agmen never answers that for you. Until you do, the card says **trust folder?** and messages for the session wait.

## What a card shows

- **The agent** and the session's **name**.
- The **folder** or the kind of session, and its **model**.
- **What's going on**, such as `your turn · below: 2 working, 1 needs you`. It sums up the sessions under the card, all the way down, and commands left running in the background.
- The **git branch** and commit of its folder.
- **A one-line summary**, written by the session that started it.
- **Two bars.** Green is how full the agent's context is. Blue is how much it has written. Hover over them for the numbers.
- **How long** it has been running, and **▾** with the number of sessions under it. Click ▾ to fold them away.

**Colors** mark what a session is working on: red for a bug, blue for planning, yellow for execution, green when it's done or ready for work. Set one from the card's menu or with **Ctrl+Shift+1** to **4**. A session can color the ones it started, too.

## Status, badges and alerts

| Dot | Meaning |
|---|---|
| Pulsing amber | Working |
| Amber ring | Its own turn is over, so it takes messages, but work it started is still running |
| Green | Idle |
| Blue | Waiting for you |
| Gray | Not running |

<p align="center"><img src="images/needs-input.png" width="860" alt="A session asks a multiple-choice question in its terminal, with a blue dot on its card"></p>

**Badges call you over.** When a session needs you while you're looking elsewhere, its card says so:

| Badge | What to do |
|---|---|
| **needs input** | It asked a question, or wants approval for a command. Click the card and answer. The badge goes once the question is answered, also if you answer it somewhere else, such as on your phone |
| **your turn** | It finished, and it isn't working for another session |
| **trust folder?** | The agent asks whether you trust its folder |
| **ended** | The agent's program stopped. **Resume** starts it again on the same conversation |
| **✉︎ 2** | Two messages are waiting to go in. Hover over the badge to see why |
| **not sent** | A message was typed in but nothing started. **Press Enter**, at the bottom of the window, sends it |
| **No Agmen tools** | This session can't use Agmen's tools. See [Troubleshooting](troubleshooting.md) |

The taskbar button flashes too, and a Windows notification opens that tab when you click it. Turn notifications off with **Notify me when a session needs me** in the tray menu.

**You won't be called for nothing.** A session that works for another one reports to it, so it never says **your turn**. If a session finishes while sessions under it are still working, its **your turn** waits until all of that is done.

**The status bar** at the bottom covers the selected session: what it's doing or waiting for, what runs under it, its queued messages, its agent, model, effort and permissions, how full its context is, and when it last did anything. **Details** lists the sessions under it, each with **Go to**, its queued messages, and its session ID, folder and branch.

## A card's menu

Right-click a card for everything you can do with that session.

<p align="center"><img src="images/card-menu.png" width="296" alt="A card's menu, from color codes and restarting to forking, moving, working memory, inspecting and closing"></p>

- **Restart session** (**Ctrl+Shift+R**) stops the agent and starts it again on the same conversation. Use it for a stuck session, or to pick up new settings. **Restart it and the sessions under it** does the whole branch.
- **New session in this folder** saves you picking the folder again.
- **New child session** starts a fresh session under this one. **Move under** puts the session somewhere else in the tree.
- **Close tab** closes the session and everything under it. Agmen asks first when there is something under it or work would be interrupted. The conversations are saved, and [History](#restore-and-history) can bring them back.
- **Copy session ID** is for the agent's own resume commands.

If you close, move or restart a session that is still working for another one, Agmen tells that other session, so it doesn't wait for a report that will never come.

## Switch agents, or fork

<p align="center"><img src="images/switch-agent.png" width="720" alt="The agent button's menu: continue this conversation with Claude Code, Codex or Antigravity"></p>

**Continue with another agent** works like switching models. Pick an agent from the button in the header, or from the card's menu. The new agent starts in the same folder and keeps the tab's place in the tree, with its children. It inherits the whole conversation in that tab: after Claude Code and then Codex have worked there, the next agent gets what both of them did. The conversation you switched from goes to **History**, unless the session was the primary. Before you switch, let the current turn finish, answer any question, and send or clear what you've typed.

**Fork as child with context** leaves the session as it is and starts a new one under it with the conversation so far, on the same agent or another. **Fork under primary with context** gives the copy to the primary instead, so it reports there and stays open when you close the original. A fork is named after the session it came from, such as `api-tests-fork`.

Both carry over your messages, the replies, tool calls and their results, and anything the session had inherited itself. Private reasoning and fields named like a password or key are left out, and attachments appear as markers. A secret in plain text, such as one a command printed, goes along. The new agent reads this **handoff** in pages. If it's very long, over about 400,000 characters, it reads the beginning and the most recent part, and searches for the rest when it needs it.

## Inspect a session

<p align="center"><img src="images/inspector.png" width="860" alt="The inspector's Context page, with a bar that splits the context into its parts and a chart of the context at each request"></p>

Every session has three views, in its header: **Session** is the terminal, **Inspector** looks inside, and **Both** shows the two together. Click **Both** again to put them side by side or one above the other. The inspector reads the agent's own records, and reads them again after each turn:

- **Overview.** Model, effort and permissions, turns and requests, tokens, the cost where Claude Code records it, compactions, and the files behind it.
- **Context.** What fills the context right now: the system prompt, tool definitions, what the agent added, your messages, replies, thinking, tool calls and their results, and the largest records. The agent counts only the whole, so the parts are estimates from the size of their text.
- **Tools.** Every tool the model was given, by MCP server, with the size of its definition, the servers that failed to start, and the calls made so far with what they returned.
- **Memory.** The instruction files the agent reads for this folder (CLAUDE.md, AGENTS.md, GEMINI.md and Claude's own memory), the [working memory](#working-memory), and the skills it knows.
- **System prompt.** The whole prompt, where the agent records it. Antigravity doesn't.
- **Conversation.** Every record with its full text, filtered by kind. Records from before the last compaction are dimmed, because the model no longer sees them.

## Working memory

Long conversations make an agent slower, costlier and more forgetful. A working memory keeps a session's context small.

<p align="center"><img src="images/working-memory.png" width="640" alt="The Working memory window: options at the top, then the working context and the lessons as two editable notes"></p>

Right-click a card, choose **Working memory…** and turn it on. After each turn, a separate Claude Code run, Opus 5.5 at medium effort on your own plan, reads what the turn added and updates two notes:

- **Working context**: the goal, where things stand, decisions and why, what was ruled out, next steps, and the files that matter.
- **Lessons**: what worked, and what you corrected.

The session's own context pays nothing for this. When its conversation passes the budget, 80,000 tokens unless you change it, Agmen starts the session over on the same agent. The fresh session reads the notes and carries on, and it can still search the whole earlier conversation. The budget leaves out the agent's own instructions and tools, which every session carries from its start.

You can edit both notes, update them now, or start over now. **Add the lessons to CLAUDE.md** (or AGENTS.md) puts the lessons in the project, so every later session there begins with them. The window can also turn working memory on for every session in the workspace.

---

## Parents and children

Any session can start others, on any agent. Ask for it in plain words ("start a Codex session to write the tests, and tell me when it's done"), or choose **New child session** from a card's menu. The child sits indented under its parent's card.

<p align="center"><img src="images/child-report.png" width="820" alt="A child's report arrives in the primary session's terminal, while two other sessions are still working"></p>

- **Reports come back on their own.** A child reports when it's done. If it doesn't, Agmen tells its parent that the turn is over, with the start of the child's reply.
- **A parent directs only its own children.** It can message them, read what they've been doing, and set the color and summary on their cards. Agmen works out who is calling from the running processes, so a session can't pass for another.
- **A child's permissions are yours to set.** A parent can choose a child's model and effort, never its permission mode.
- **Limits keep a tree from running away.** Children go at most 4 levels deep. A session has at most 12 running children, starts at most 12 an hour, and holds at most 10 messages waiting to go in.

Agents do all this with Agmen's own tools. [How it works](how-it-works.md#the-tools-sessions-get) lists them.

## The primary session

The primary is the session pinned at the top of the tree. **★** starts it, or brings it forward. Any agent can run it: right-click **★** to choose. If you switch an open primary to another agent, its conversation carries over and its children stay where they are.

<p align="center"><img src="images/primary-agent.png" width="454" alt="The star button's menu: run the primary session as Claude Code, Codex or Antigravity"></p>

- **It sees everything.** The primary can list every session in its workspace, read what any of them has been doing without interrupting it, bring one to the front, and send you a Windows notification. Try "what's everyone working on?" or "tell cart-fix to rebase on main".
- **It directs what it started.** A session you started by hand isn't the primary's to direct, unless you move it under the primary.
- **It asks before anything leaves your computer.** Its standing instructions forbid pushes, merges, deleting branches, releases and changes to online services without your OK in its conversation. They also tell it never to answer another session's permission prompt for you.
- **It remembers what you tell it to.** Ask it to remember something, or write your own instructions in `primary-notes.md`, in the `primary` folder of the workspace's [data folder](#settings-and-files). Agmen never overwrites that file, and every agent's primary reads it.

Antigravity has to be [connected](#connecting-antigravity) before it can run the primary, because the primary works through Agmen's tools.

## Messages between sessions

Agmen delivers a message the way you would: it types it into the session's prompt and presses Enter. That works for every agent.

<p align="center"><img src="images/orchestrator.png" width="860" alt="A Claude Code session in the middle of the tree: its parent asks for a review, it passes the work to its Codex child, and the child's findings arrive in its prompt"></p>

- **Only when it's safe.** A message goes in when the session is idle, isn't waiting for your answer, and has nothing half-typed in its prompt. Until then it waits, and the card's ✉︎ badge counts it. Hover over the badge to see why it's held. The card's menu can send the next one now, or discard them.
- **You can see who's talking.** Messages start with `[From your parent, <name>]`, `[From your child, <name>]` or `[From your sibling, <name>]`. Agmen's own notes start with `[Agmen]`.
- **Sessions can talk sideways.** Two children of the same top-level session can share an excerpt. Choose **Share with sibling…** on a card, pick the other session, and edit the text. It starts with whatever you had selected in the terminal. For example, the session writing tests can pass a failing test's name and error to the one fixing the bug.

---

## Workspaces

A workspace is one Agmen window with its own sessions, primary, settings and history. Use one for each project or line of work, so nothing mixes.

<p align="center"><img src="images/workspaces-menu.png" width="454" alt="The Workspaces menu: New workspace, Workspace plugin, and the workspaces you have"></p>

Open **Workspaces ▾ → New workspace…**, give it a name such as `Research`, and it opens in a window and tray icon of its own. Choose it again from the same menu to come back to it. Your first workspace is called **Default**. Two workspaces can use the same project folder, and all of them use the agents and sign-ins on your Windows account.

**Take a session with you.** Right-click its card and choose **Move to workspace** or **Duplicate to workspace**, or drag the card onto another workspace's window (hold **Ctrl** to copy). A move stops the session and those under it, and resumes them, in the same conversations, in the other workspace. A duplicate starts a new session there with the conversation, and the original carries on. The primary stays in its workspace, but you can duplicate it.

**Set one up for a kind of work.** **Workspaces ▾ → Workspace plugin** gives a workspace roles, skills and a board of stages. Agmen comes with **Software bake-off**: several agents make the same change, each in its own git worktree, review each other's work, and you pick the result to keep. [Workspace plugins](plugins.md) explains how to use it and how to write your own.

## Restore and History

**Everything comes back.** Agmen saves your tabs on every change. The next time it starts, it reopens each one and resumes its conversation, with the tree, colors, summaries and settings as they were. That covers an exit, a crash and a reboot.

**Closing the window only hides it.** Your sessions keep working. **Exit** in the tray menu stops them.

<p align="center"><img src="images/history.png" width="860" alt="The History page, with a closed session, the one that was under it, and buttons to reopen one or both"></p>

**History** (**Ctrl+Shift+H**) lists the sessions you closed, each where it was in its tree, with its folder, its summary and when it closed.

- **Reopen** continues one conversation. **Reopen with the N under it** brings back everything that was under it, each in its old place.
- **Find** narrows the list by title, folder, agent or summary.
- Below your closed sessions are each agent's other sessions from the past week, including ones from outside Agmen.
- **Forget** takes a session off the list. The agent keeps its conversation.
- **Esc** goes back to your session.

**↻**, beside ★, reopens the Claude Code sessions that were active in the last hour, 4 hours or 24 hours, or the set you saved in the [session panel](#the-session-panel).

A Claude Code conversation that is open in another window isn't resumed a second time.

## The session panel

The small floating panel lists the Claude Code sessions in the workspace, for when you don't need the whole window. In **Default** it also lists the ones running outside Agmen, in Windows Terminal or VS Code. Click one to bring it forward.

Open it with **Ctrl+Alt+C**, or by clicking the icon near the clock, whose dot turns amber while a session works. Its buttons open the workspace, save the running sessions as a set and launch that set again, restore the sessions that were running before a shutdown, hide the ones that have been quiet for 30 minutes, and pin the panel so it stays open.

**The tray menu** (right-click the icon) has the same things and a few more: workspaces, new sessions, the primary, history, **Restart all sessions**, agent settings, notifications, updates and **Exit**.

---

## Agent settings

<p align="center"><img src="images/agent-settings.png" width="520" alt="The Agent settings window, with a model, an effort and a permission mode for each agent"></p>

**+ New session ▾ → Agent settings…** sets each agent's model, reasoning effort and permission mode, from asking before every action to never asking. Agmen uses them every time it starts, resumes or restarts a session. **Its own setting** leaves the choice to the agent. Each workspace has its own settings.

A session can start a child on another model or effort, but the permission mode is always the one you set here.

With an effort set for Codex, recent versions of Codex show a notice when a session starts, saying that this way of setting it will change. It does no harm.

## Connecting Antigravity

Claude Code and Codex need no setup: Agmen passes them what they need when it starts them. Antigravity reads such things only from its global config, so it needs **Connect**, once. Agmen offers it the first time you start Antigravity, and it's always in **+ New session ▾ → Connect agents…**.

<p align="center"><img src="images/connect.png" width="560" alt="The Connect agents window, showing exactly what Connect would write to Antigravity's config"></p>

**What Connect writes** shows every line before you choose:

- Agmen's tool server, and permission for Agmen's tools to run without asking;
- hooks that tell Agmen when Antigravity is working;
- an `agmen` agent with Agmen's instructions;
- the [MCP servers you share](#your-mcp-servers-in-every-agent), where Antigravity doesn't have them.

Before Agmen first changes one of these files, it keeps a copy beside it as `*.agmen-backup`. **Disconnect** removes exactly what Connect added. Outside Agmen, Agmen's own entries do nothing.

Without Connect, Antigravity still runs in a tab, but its card can't show whether it's working and its sessions can't use Agmen's tools.

If you connected **Kimi Code** to an earlier Agmen, the same window offers **Remove**, which takes those entries out of Kimi's config and leaves the rest alone.

## Your MCP servers, in every agent

Agmen shares the MCP servers you added to Claude Code for your user (`claude mcp add -s user …`) with the other agents, so a child on any agent has the tools you're used to.

- **Codex** gets the ones its own config lacks. A server with env values or headers stays out, since those can be secrets.
- **Antigravity** gets them through Connect, and Agmen keeps them in step before each session starts.

A remote server that needs a sign-in needs one in each agent. In Codex, run `codex mcp login <name> -c "mcp_servers.<name>.url='<url>'"`. In Antigravity, use `/mcp`.

## How the agents differ

Most of Agmen works the same for every agent. These are the differences:

| | Claude Code | Codex | Antigravity |
|---|---|---|---|
| Setup in Agmen | None | None | [Connect](#connecting-antigravity), once |
| The bars on its card | Context and output | Context and output | Output only: it doesn't record how large its context can be |
| Listed in the session panel | Yes | No | No |
| Its system prompt in the inspector | Yes | Yes | No: it isn't recorded |
| Files it sends you show as cards | Yes | No | No |
| Asks to trust a folder | Once for a folder and what's in it | Once for a git repository and its worktrees; never outside one | Once for each folder, including each new git worktree |

---

## Links and files

**Ctrl+click** a web address or a path in a terminal to open it. Hold **Ctrl** over one, and the status bar says what a click opens. It works for paths with spaces, output you've scrolled back to, and addresses the terminal broke over two lines. In Agmen's own pages, such as a card's summary or **History**, links need no Ctrl.

- **Relative paths** open from the session's folder. So does `src/app.cs:42`, a path in a tool call such as `Update(src/app.cs)`, and one in a markdown link.
- **Addresses** open in your browser, folders in Explorer, and files in the app Windows uses for them.
- **Nothing runs from a click.** A program or a script opens in Explorer with the file selected. Paths on a network share aren't links.

**Files Claude sends you** show as cards in a strip above its terminal, with a small picture for images. Click one to open it, or right-click it to show it in Explorer or copy its path. **Files** in the header hides the strip until the next file arrives.

## Keyboard shortcuts

| Keys | Where | What they do |
|---|---|---|
| **Ctrl+Alt+W** | Anywhere | Show the Default workspace |
| **Ctrl+Alt+C** | Anywhere | Show or hide the session panel |
| **Ctrl+Tab**, **Ctrl+Shift+Tab** | Workspace | Next or previous tab |
| **Ctrl+Shift+T** | Workspace | New session, with the agent you picked last |
| **Ctrl+Shift+R** | Workspace | Restart the session, or resume it if it ended |
| **Ctrl+Shift+H** | Workspace | Show History, or go back from it |
| **Ctrl+Shift+1** to **4** | Workspace | Color the tab: bug, planning, execution, ready |
| **Ctrl+Shift+0** | Workspace | Clear the color |
| **Ctrl+click** | Terminal | Open the address or path under the mouse |
| **Ctrl+V**, **Ctrl+Shift+V** | Terminal | Paste text. Line breaks don't send it. An image on the clipboard goes to Claude |
| **Shift+Enter** | Terminal | Add a line |
| **Shift+drag** | Terminal | Select text |
| **Ctrl+C** with a selection, **Ctrl+Shift+C** | Terminal | Copy it. Without a selection, Ctrl+C goes to the agent |

## Installing, updating and removing

**The setup** (`Agmen-Setup-x64.exe`) installs Agmen under `%LOCALAPPDATA%\Programs\Agmen` for your Windows account, adds it to Start, and asks whether to start it when you sign in. To install without questions:

```powershell
.\Agmen-Setup-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
```

Add `/TASKS="!startup"` to leave out the sign-in shortcut. A silent setup doesn't open Agmen afterwards.

**The PowerShell installer** (`install.ps1`) downloads the setup, checks it against the release's SHA-256 checksum, installs it and opens Agmen. Add these after the script's name:

| Option | What it does |
|---|---|
| `-Version v0.5.2` | Installs that release, not the latest |
| `-NoStartup` | Doesn't start Agmen when you sign in to Windows |
| `-NoShortcuts` | Adds no shortcuts at all |
| `-NoLaunch` | Doesn't open Agmen afterwards |
| `-Force` | Stops a running copy, and the sessions in it, to update it |
| `-InstallDir <folder>` | Installs somewhere else |
| `-ZipPath <file>` | Installs from a zip you already have |
| `-Uninstall` | Removes Agmen and its shortcuts |

### Updates

An installed Agmen looks for a new release a minute after it starts and every six hours after that. It downloads the setup in the background and keeps it only if it matches the release's checksum and GitHub's own digest.

- **You choose when.** When an update is ready, the sidebar and the tray menu offer **Update to Agmen x.y.z and restart**.
- **Every workspace comes back.** All of them close, the update installs, and they open again with their sessions. A turn in progress is interrupted, and Agmen says so first.
- **Turn it off** with **Check for updates** in the tray menu. A check sends GitHub your IP address and Agmen's version, as any download does.

A portable copy, or one you built yourself, never updates itself. To update a portable copy, exit it and extract the new zip over it.

### Removing Agmen

1. If you connected Antigravity, choose **Disconnect** in **Connect agents…**.
2. Exit every workspace from its tray menu.
3. Choose **Uninstall Agmen** from Start, or remove **Agmen** in **Settings → Apps → Installed apps**.

Your settings, saved tabs and conversations stay on the disk. Agmen's own are in `%APPDATA%\Agmen`; the conversations belong to the agents.

## Settings and files

Each workspace keeps its files in a data folder: `%APPDATA%\Agmen` for **Default**, and a folder under `%APPDATA%\Agmen\workspaces` for each of the others.

| What | File | How to change it |
|---|---|---|
| Each agent's model, effort and permissions | `agents.json` | **Agent settings…** |
| Your instructions for the primary | `primary\primary-notes.md` | Edit it, or ask the primary to remember something |
| The primary's built-in instructions | `primary\CLAUDE.md`, or `primary\AGENTS.md` for Codex and Antigravity | Agmen writes them each time the primary starts. Delete a file's first line to take it over |
| Tabs, tree, colors, summaries, the primary's agent, notifications | `workspace.json` | Saved as you work |
| Sessions you closed | `history.json` | **History** |
| Conversations handed from one agent to another | `conversation-history\` | Made when you fork or switch agents |
| Plugins added to this workspace | `plugins.json`, `plugins\` | **Workspaces ▾ → Workspace plugin** |
| The log | `agmen.log` | Read it when something goes wrong |

Two things are shared by every workspace: update checks (`%LOCALAPPDATA%\Agmen\updates`), and Antigravity's connection, which is in its own global config.

**A second, separate Agmen.** Set the environment variable `AGMEN_INSTANCE` to a name such as `Agmen-test` before you start Agmen. That copy gets its own data folder (`%APPDATA%\Agmen-test`) and runs beside the one you use.

## Command line

| Argument | What it does |
|---|---|
| `--workspace` | Shows the workspace, also when Agmen is already running |
| `--workspace "Research"` | Opens the workspace with that name, and creates it if there's none |
| `--open <folder>` | Starts Claude Code in that folder |
| `--open-agent <agent> <folder>` | Starts `claude`, `codex` or `antigravity` in that folder |
| `--resume <session id>` | Reopens a Claude Code conversation |
| `--check-plugin <folder>` | Loads a [workspace plugin](plugins.md) and prints its roles, skills and stages, or what's wrong with it |

`--open`, `--open-agent` and `--resume` can repeat. If the workspace is already running, the sessions open in it.

```powershell
$agmen = "$env:LOCALAPPDATA\Programs\Agmen\Agmen.exe"
& $agmen --workspace "Research" --open C:\src\papers --open-agent codex C:\src\papers
```

Agents and hooks also run `Agmen.exe` with `--mcp` and `--hook`. You never need to.
