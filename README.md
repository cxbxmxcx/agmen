<p align="center"><img src="docs/images/icon.png" width="88" height="88" alt=""></p>

<h1 align="center">Agmen</h1>

<p align="center"><strong>Run Claude Code, Codex and Antigravity side by side in one Windows app, and let them work as a team.</strong></p>

<p align="center">
  <a href="https://github.com/cxbxmxcx/agmen/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/cxbxmxcx/agmen?label=release"></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-blue"></a>
  <img alt="Windows 10 and 11, 64-bit" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4">
  <a href="https://github.com/cxbxmxcx/agmen/actions/workflows/build.yml"><img alt="Build" src="https://github.com/cxbxmxcx/agmen/actions/workflows/build.yml/badge.svg"></a>
</p>

<p align="center">
  <a href="#get-started"><strong>Get started</strong></a> &nbsp;·&nbsp;
  <a href="#find-your-way-around">Tour</a> &nbsp;·&nbsp;
  <a href="#what-you-can-do">What you can do</a> &nbsp;·&nbsp;
  <a href="docs/guide.md">User guide</a> &nbsp;·&nbsp;
  <a href="docs/troubleshooting.md">Troubleshooting</a> &nbsp;·&nbsp;
  <a href="https://github.com/cxbxmxcx/agmen/releases/latest">Download</a>
</p>

<p align="center"><img src="docs/images/workspace.png" width="920" alt="The Agmen window. On the left, a tree of seven sessions run by Claude Code, Codex and Antigravity, each with its branch and status. On the right, the primary session's terminal, where a report from one of them has just arrived"></p>

Coding agents such as Claude Code and Codex are AI programs that read, write and run code from a terminal. One of them is easy to look after. With five, in five terminals, you lose track of which one finished, you miss the one that's waiting for an answer, and you copy text from one to another by hand.

Agmen puts them in one window and connects them:

- **See them all at once.** Every session is a card that shows its agent, its folder and git branch, and whether it's working, idle or waiting for you.
- **Let them help each other.** Any session can start others, give them work and get their answers back. Claude Code can fix a bug, have Codex review the fix, and tell you when both are done.
- **Keep your place.** Close the app, crash or reboot, and every tab comes back with its conversation.

Agmen is free and open source. It runs the agents you already have, signed in as you, so there are no API keys to enter and no new account to make.

## See it work

One prompt, three sessions, about a minute of work:

<p align="center"><img src="docs/images/tree.gif" width="920" alt="A recording in five steps. You ask the primary session for three things. It starts a session for each. They work at the same time. Each reports back when it's done, and its card turns green. The primary sums it up and says what is left for you to decide"></p>

You talk to the **primary session**, the one pinned at the top. It starts a **child session** for each piece of work, in the right folder, on the agent you asked for. Children can start children of their own: below, a Claude Code session has Codex review its fix. Reports travel back up until they reach you.

```mermaid
flowchart TD
    You(["You"]) -->|"Fix the cache, add tests,<br>update the docs"| P["★ Primary<br>Claude Code"]
    P -->|task| A["api-tests<br>Codex"]
    P -->|task| C["cache-fix<br>Claude Code"]
    P -->|task| D["site-docs<br>Claude Code"]
    C -->|"Review this"| R["diff-review<br>Codex"]
    A -.->|report| P
    C -.->|report| P
    D -.->|report| P
    R -.->|findings| C
    classDef you fill:#b18cff,stroke:#7c53d6,color:#15131f
    classDef claude fill:#e8946a,stroke:#b5623b,color:#15131f
    classDef codex fill:#d6d6e2,stroke:#8d8da3,color:#15131f
    class You you
    class P,C,D claude
    class A,R codex
```

## Get started

You need 64-bit Windows 10 or 11.

### 1. Install an agent

Agmen runs the agents you install. One is enough, and you can add others whenever you like.

| Agent | Install it | Then sign in |
|---|---|---|
| **Claude Code**, from Anthropic | [Setup guide](https://code.claude.com/docs/en/setup) | Run `claude`. You need a paid Claude plan or a Claude Console account |
| **Codex**, from OpenAI | [Setup guide](https://github.com/openai/codex#readme) | Run `codex`. You need a ChatGPT account or an OpenAI API key |
| **Antigravity CLI**, from Google | [Setup guide](https://antigravity.google/docs/getting-started/) | Run `agy`. You need a Google account |

If you already use one of them in a terminal, go straight to step 2.

### 2. Install Agmen

Download **[Agmen-Setup-x64.exe](https://github.com/cxbxmxcx/agmen/releases/latest/download/Agmen-Setup-x64.exe)** and run it. It installs for your Windows account only, needs no administrator rights, and includes everything it uses.

> [!NOTE]
> Agmen isn't code-signed, so Windows SmartScreen may stop the setup the first time. Choose **More info**, then **Run anyway**. If you'd like the download checked first, use the PowerShell installer below.

<details>
<summary><strong>Other ways to install</strong>: PowerShell, or a portable copy</summary>

<br>

**PowerShell.** This downloads the setup, checks it against the SHA-256 checksum published with the release, installs it and opens Agmen:

```powershell
irm https://github.com/cxbxmxcx/agmen/releases/latest/download/install.ps1 -OutFile "$env:TEMP\agmen-install.ps1"
powershell -NoProfile -ExecutionPolicy Bypass -File "$env:TEMP\agmen-install.ps1"
```

**Portable.** Extract all of [Agmen-win-x64.zip](https://github.com/cxbxmxcx/agmen/releases/latest/download/Agmen-win-x64.zip) into a folder of its own and run `Agmen.exe`.

[Installing, updating and removing](docs/guide.md#installing-updating-and-removing) has the installer's options, and how to install without questions.

</details>

### 3. Start your first session

Agmen opens its workspace. Click **+ New session ▾**, pick an agent, then pick a project folder.

<p align="center"><img src="docs/images/new-session-menu.png" width="454" alt="The New session menu: Claude Code, Codex and Antigravity, then Agent settings, Connect agents and Run the primary session as"></p>

The agent opens in a tab and works exactly as it does in a terminal, so type to it as you always do. The first time an agent works in a folder, it asks whether you trust that folder. Answer it in the tab.

### 4. Hand some work to a primary session

Click **★** and pick the agent that should run it. Then ask for something that takes more than one agent, with a folder of your own:

```text
In C:\src\shop, start a Codex session named api-tests to add tests for the cart API,
and a Claude Code session named cart-fix to find out why the total is wrong.
Tell me when they report back.
```

Two cards appear under the primary, and the work begins. Watch the dots: **amber** is working, **green** is idle, and **blue** is waiting for you. When a card says **needs input**, click it and answer. When the work is done, the primary tells you what came of it.

That's all you need to start. The rest of this page shows what else is there.

## Find your way around

<p align="center"><img src="docs/images/tour.png" width="920" alt="The Agmen window with numbered markers, explained in the list below"></p>

1. **New session** starts an agent in a folder. Its menu also has **Agent settings** (model, effort, permissions) and **Connect agents**.
2. **★** opens the primary session. Right-click it to choose which agent runs it. **↻** beside it reopens recent sessions.
3. **Workspaces** opens separate windows for separate projects.
4. **History** keeps the sessions you closed, ready to reopen.
5. **The primary session.** The line in amber says what's going on below it. The ✉︎ badge counts messages waiting to go in.
6. **Cards** are your tabs. Each shows the agent, model, git branch, a one-line summary, and how full its context is. Sessions started by another session sit indented under it. Right-click a card for everything you can do with it.
7. **Session, Inspector, Both** switch between the agent's terminal and a look inside the session.
8. **The agent button** hands this conversation to another agent.
9. **The terminal** is the real agent, with its own commands, plugins and permission prompts.
10. **The status bar** says what the session is doing and what it's waiting for. **Details** opens the full story.

## What you can do

### See who needs you

<p align="center"><img src="docs/images/needs-input.png" width="860" alt="A session asks a multiple-choice question in its terminal. Its card has a blue dot, and the primary's card says that one session below needs you"></p>

When a session has a question or finishes while you're looking elsewhere, its card says so, the taskbar button flashes, and a notification takes you to it. Messages between sessions wait until the receiver is free and you have nothing half-typed there, so they never land in the middle of your sentence. See [Status, badges and alerts](docs/guide.md#status-badges-and-alerts).

### Switch agents in the middle of a conversation

<p align="center"><img src="docs/images/switch-agent.png" width="720" alt="The agent button's menu: continue this conversation with Claude Code, Codex or Antigravity"></p>

Pick another agent the way you'd switch models. It takes over in the same tab, with the whole conversation so far. You can also **fork** a session: the copy gets the conversation and tries another idea while the original carries on. See [Switch agents, or fork](docs/guide.md#switch-agents-or-fork).

### Look inside a session

<p align="center"><img src="docs/images/inspector.png" width="860" alt="The inspector's Context page: a bar that splits the context into system prompt, tool definitions, messages, tool calls and results, and a chart of the context at each request"></p>

The **Inspector** shows what the agent sees: what fills its context and how close it is to full, the tools it was given, the instruction files it read, its system prompt, and every message. See [Inspect a session](docs/guide.md#inspect-a-session).

### Pick up where you left off

<p align="center"><img src="docs/images/history.png" width="860" alt="The History page: a closed session with the one that was under it, each with a Reopen button, and a button that reopens them together"></p>

Closing the window hides it, and your sessions keep working. After an exit, a crash or a reboot they come back with their conversations, in the same tree. Sessions you closed wait in **History**, where one click brings back a single session or everything that was under it. See [Restore and History](docs/guide.md#restore-and-history).

### Run a repeatable process

<p align="center"><img src="docs/images/bakeoff.png" width="860" alt="The Software bake-off board: a column for each session and a row for each stage, from Scope to Land, waiting for you to pick whose result to keep"></p>

A **plugin** sets a workspace up for work you do often, with roles, skills and a board of stages. One comes with Agmen: in the **Software bake-off**, several agents make the same change, each in its own git worktree, and review each other's work. You pick the result to keep. See [The Software bake-off](docs/plugins.md#the-software-bake-off).

### And more

- **[Separate workspaces](docs/guide.md#workspaces)** for separate projects, each in its own window with its own sessions, settings and history. Drag a session from one to another.
- **[Working memory](docs/guide.md#working-memory)** for long sessions. Agmen keeps notes on the goal, the decisions and what was learned, and starts the session fresh from them when its conversation gets long.
- **[Agent settings](docs/guide.md#agent-settings)** for each agent's model, effort and permissions, in one place.
- **[Your MCP servers, in every agent](docs/guide.md#your-mcp-servers-in-every-agent).** The ones you added to Claude Code reach Codex and Antigravity too.
- **[Links and files](docs/guide.md#links-and-files).** Ctrl+click a path or an address in a terminal to open it. Files Claude sends you show up as cards.
- **[Updates](docs/guide.md#updates)** that download quietly and install only when you choose.

## Words you'll see

| Word | What it means |
|---|---|
| **Agent** | The AI program itself: Claude Code, Codex or Antigravity |
| **Session** | One conversation with an agent, in a tab of its own |
| **Card** | A session's entry in the list on the left |
| **Parent** and **child** | A session that started another, and the one it started. Together they make the **tree** |
| **Primary** | The session pinned at the top. It sees all the others, and it's the one to talk to when you want several things done |
| **Workspace** | One Agmen window with its own sessions and settings. The first one is called **Default** |
| **Context** | What the agent can see right now. It has a limit, and the green bar on a card shows how full it is |
| **Handoff** | The conversation a session inherits when you fork it or switch its agent |

## Is it safe?

Agents can read, change and run things in the folders you start them in, with or without Agmen. Here's what Agmen adds, and what it leaves alone:

- **Your code and conversations stay between you and your agents.** Agmen has no telemetry. The only requests it makes itself go to GitHub, to look for updates and download them, and [you can turn that off](docs/guide.md#updates).
- **You set the permissions.** A session that starts a child can choose its model, but never its permission mode. Only Agmen's own tools, such as "start a child" and "report back", run without asking.
- **The primary asks first.** Its instructions forbid it to push, merge, delete a branch, publish or change anything online without your OK, or to answer another session's permission prompt for you.
- **Trees can't run away.** They go at most 4 levels deep, with at most 12 children for each session and 12 new ones an hour.
- **Your agents' settings stay yours.** Agmen never changes Claude Code's or Codex's config files. Antigravity needs a one-time [Connect](docs/guide.md#connecting-antigravity), which shows you exactly what it writes, and **Disconnect** takes it out again.

[SECURITY.md](SECURITY.md) has the details, and how to report a problem privately.

## Questions

<details>
<summary><strong>What does it cost?</strong></summary>
<br>

Agmen is free, under the MIT license. Each session uses its agent's own plan, exactly as it would in a terminal, and the primary is one more session. Working memory, which is off until you turn it on, adds one Claude Code run after each turn.
</details>

<details>
<summary><strong>Do I need all three agents?</strong></summary>
<br>

No. Sessions, the tree and the primary work with any one of them. Two extras need Claude Code: working memory, and the floating session panel, which lists Claude Code sessions.
</details>

<details>
<summary><strong>Can agents start sessions without asking me?</strong></summary>
<br>

They start children when you, or the session above them, ask for it. Each one appears as a card, runs with the permissions you set for its agent, and counts toward the limits above.
</details>

<details>
<summary><strong>What happens to my sessions when I close the window?</strong></summary>
<br>

They keep running. **Exit**, in the menu of the icon near the clock, stops them. The next time you start Agmen, each one resumes its conversation.
</details>

<details>
<summary><strong>Will it run on a Mac, or on Linux?</strong></summary>
<br>

No. The window and the terminals are built on Windows' own parts.
</details>

<details>
<summary><strong>Will it run another agent?</strong></summary>
<br>

Others may follow, and interest decides which comes first. [Ask for the one you'd use](https://github.com/cxbxmxcx/agmen/issues/new/choose). Kimi Code ran in Agmen through version 0.5.2 and is no longer supported.
</details>

<details>
<summary><strong>How do I remove it?</strong></summary>
<br>

If you connected Antigravity, choose **Disconnect** in **Connect agents…** first. Then exit Agmen and choose **Uninstall Agmen** from Start, or remove it in **Settings → Apps → Installed apps**. Your conversations belong to the agents, and they stay.
</details>

<details>
<summary><strong>What does the name mean?</strong></summary>
<br>

*Agmen* is Latin for an army column on the march. It comes from *agere*, "to drive, to act", which is also the root of "agent".
</details>

## Learn more

| Page | What's in it |
|---|---|
| [User guide](docs/guide.md) | Every feature, the keyboard shortcuts, the settings and the command line |
| [Troubleshooting](docs/troubleshooting.md) | What to do when something doesn't work, and the limits that may surprise you |
| [Workspace plugins](docs/plugins.md) | Using the Software bake-off, and writing a plugin of your own |
| [How it works](docs/how-it-works.md) | What happens between you, Agmen and the agents |
| [Release notes](https://github.com/cxbxmxcx/agmen/releases) | What changed in each version |
| [Contributing](CONTRIBUTING.md) | Building Agmen, a map of the code, and how to send a change |

## Known limitations

- **Windows only**, and only for the sessions on this computer.
- **Agents change often.** Agmen was last tested with Claude Code 2.1.358, Codex 0.180.0 and Antigravity CLI 1.6.7. If an update breaks something, [tell me](https://github.com/cxbxmxcx/agmen/issues/new/choose).
- **Exiting Agmen interrupts work in progress.** The sessions resume their conversations the next time.

[Troubleshooting](docs/troubleshooting.md#limits-worth-knowing) lists the smaller ones.

## Contributing

Bug reports with a log, fixes for an agent that changed its behavior, and small focused pull requests are all welcome. [CONTRIBUTING.md](CONTRIBUTING.md) tells you how to build Agmen beside the copy you use. If Agmen helps you, a star helps other people find it.

## License

[MIT](LICENSE). A released build also contains the Windows Terminal control, Microsoft's ConPTY, EasyWindowsTerminalControl and the .NET runtime, all MIT licensed: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Agmen is not affiliated with Anthropic, OpenAI or Google. Claude Code, Codex and Antigravity are their products.
