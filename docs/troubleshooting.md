# Troubleshooting

Find what you see in the headings below. If it isn't here, [report it](https://github.com/cxbxmxcx/agmen/issues/new/choose), with the lines of Agmen's log from around that time. The log is `%APPDATA%\Agmen\agmen.log`; each named workspace has its own, in [its data folder](guide.md#settings-and-files). It holds folder paths and session names, so read it before you post it, and remove what you don't want public.

**Starting**: [SmartScreen stops the setup](#windows-smartscreen-stops-the-setup) · [Agmen couldn't start](#agmen-couldnt-start) · [An agent isn't found](#an-agent-shows-as-not-installed) · [A session waits at the start](#a-new-session-just-sits-there) · [Antigravity won't be the primary](#antigravity-wont-start-as-the-primary)<br>
**Sessions**: [A message doesn't go in](#a-message-doesnt-go-in) · [No Agmen tools](#a-card-says-no-agmen-tools) · [A session is stuck](#a-session-is-stuck) · [Agmen ran into a problem](#agmen-says-it-ran-into-a-problem) · [Codex's notices](#codex-shows-a-notice-when-it-starts) · [Antigravity won't edit](#antigravity-reads-files-but-wont-change-them)<br>
**Keys and panel**: [Shift+Enter sends](#shiftenter-sends-the-message) · [A shortcut does nothing](#a-shortcut-does-nothing) · [Unregistered sessions](#the-session-panel-says-unregistered)<br>
**[Limits worth knowing](#limits-worth-knowing)**

## Starting

### Windows SmartScreen stops the setup

Agmen isn't code-signed, so Windows doesn't know it yet. Choose **More info**, then **Run anyway**. To have the download checked against its published checksum first, install with [PowerShell](../README.md#2-install-agmen).

### Agmen couldn't start

The box says what was in the way. Usually Agmen can't use its own folder, `%APPDATA%\Agmen`: the disk is full, or something keeps Agmen from writing there. Put that right and start Agmen again. Your conversations are safe either way, because each agent keeps its own.

### An agent shows as (not installed)

Agmen looks for the same commands your terminal runs: `claude`, `codex` and `agy`. Open a new terminal and type the command. If it works there, open the **+ New session ▾** menu again, and the agent is listed. You don't need to restart Agmen. If a tab had already failed with "isn't installed, or isn't on PATH", choose **Resume** on it.

### A new session just sits there

The agent is asking you something before it starts. Open the tab and answer. Messages for the session go in afterwards.

- **Any agent** can ask whether you trust the folder. The card says **trust folder?**.
- **Codex** can ask whether to update itself, or whether to trust your hooks.

### Antigravity won't start as the primary

The primary works through Agmen's tools, and Antigravity gets those from **Connect**. Agmen opens **Connect agents…** for you. Connect it, then choose it again.

## Sessions

### A message doesn't go in

The card has a ✉︎ badge: a message is waiting. Hover over the badge to see why. Most often the session is still working, it's waiting for your answer, or you have text half-typed in it. Send your text or clear it with **Ctrl+C**, and the message goes in. You can also right-click the card and choose **Type the queued message now** or **Discard queued messages**.

### A card says "not sent"

Agmen typed a message in, but the agent took the Enter as a new line, or wasn't ready for it. Select the tab and choose **Press Enter** at the bottom of the window.

### A card says "No Agmen tools"

The session started while Antigravity wasn't connected to this copy of Agmen. Open **+ New session ▾ → Connect agents…**, choose **Connect**, or **Connect here** if Antigravity points to another copy, and restart the tab.

### A session is stuck

Press **Ctrl+Shift+R**. That stops the agent and starts it again on the same conversation.

### Agmen says it ran into a problem

Something inside Agmen failed, and it went on without it, so your sessions keep running. The log has the details. Please [report it](https://github.com/cxbxmxcx/agmen/issues/new/choose) with those lines, so it can be fixed.

### Codex shows a notice when it starts

Two are harmless:

- **About the reasoning effort.** Recent versions of Codex say that the way Agmen sets an effort will change. You see it only if you set one in **Agent settings…**. To be rid of it, choose **Its own setting** there and set the effort in Codex.
- **About an MCP server that isn't signed in.** Codex got one of the servers you added to Claude Code, and that server needs its own sign-in there. [Your MCP servers](guide.md#your-mcp-servers-in-every-agent) has the command.

### Antigravity reads files but won't change them

Agmen 0.1.0 started Antigravity with tools that could only read. Update Agmen, then restart the tab.

## Keys and the session panel

### Shift+Enter sends the message

It should add a line. The file `x64\OpenConsole.exe`, beside `Agmen.exe`, is missing. Install Agmen again, or extract the whole zip.

### A shortcut does nothing

Another app uses it. **Ctrl+Alt+W** and **Ctrl+Alt+C** work everywhere in Windows, so they're the likely ones. The tray menu does the same things.

### The session panel says "unregistered"

A Claude Code session was started from inside another Claude Code session, so it isn't saving its conversation. Exit it, and start it again from a normal terminal or an Agmen tab.

---

## Limits worth knowing

**Your work**

- **Exiting Agmen interrupts what's running.** The sessions resume their conversations the next time.
- **A waiting message isn't saved.** If Agmen exits before a message goes in, it's lost. The session that sent it has it in its own conversation.
- **Agmen knows this computer only.** Sessions can't see or message sessions on another one.

**Claude Code**

- **It asks to trust your home folder every time.** Claude Code never saves that answer for the home folder. Start sessions in a project folder.
- **It can rename a session when it resumes.** Use `/rename` inside Claude Code for a name that stays.
- **Sessions outside Agmen** are brought forward by window. Agmen can't pick the right tab in Windows Terminal.

**Codex**

- **Older versions don't say when they wait for you.** Agmen reads Codex's state from what Codex announces in its terminal, as version 0.177.1 and later ones do. With one that doesn't, the card stays amber while it waits for your approval.
- **A long message takes a few seconds to go in.** Codex takes an Enter that comes too soon after the text as a new line, so Agmen waits, up to 8 seconds, before it presses Enter.

**Antigravity**

- **Its card shows output, not how full its context is,** because it doesn't record how large its context can be.
- **Each new git worktree asks for trust once.** Antigravity remembers exact folders only.
- **If it ever drops a tool Agmen names,** new sessions start as its default agent. They keep Agmen's tools, without Agmen's instructions, until you update Agmen.

**The primary**

- **A Codex or Antigravity primary also loads the MCP servers in that agent's own config.** A Claude Code primary gets only Agmen's tools beside its own.
- **New notes reach a Codex or Antigravity primary when it restarts.** Claude Code reads `primary-notes.md` itself.

**The terminal** is Windows Terminal's own control, which Microsoft publishes only as a preview package.
