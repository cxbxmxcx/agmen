# Demo video plan

A demo of about three minutes that tells the README's story, in the same order, with the same sample projects as its pictures. Any part also works on its own, as a short clip or as the closing minute of another video.

- **Goal.** In the first 15 seconds, someone who uses a coding agent sees several of them starting and answering each other. By the end they know how to install Agmen.
- **Format.** A recording of the workspace window, with a voice-over. 1080p or 1440p, 30 frames a second.
- **The one idea to land.** You talk to one session, and it gets a team to do the work.

## Before you record

### 1. Build the demo state

```powershell
# From the repository root. Builds Agmen into C:\agmen-demo\Agmen and starts it as "Agmen-demo".
.\docs\launch\demo-setup.ps1 -Build -Reset
```

The script creates two sample projects and a separate copy of Agmen:

| What | Where |
|---|---|
| `weather-cli`, a tiny Python project on the branch `feature/forecast-cache`, with a cache bug to find | `C:\agmen-demo\weather-cli` |
| `weather-site`, a one-page site with a TODO for install and usage sections | `C:\agmen-demo\weather-site` |
| The demo copy of Agmen | `C:\agmen-demo\Agmen\Agmen.exe` |
| Its data, apart from your real tabs and settings | `%APPDATA%\Agmen-demo` |

It opens with one tab, a primary run by Claude Code, in a 1400 × 880 window. Claude Code runs on `sonnet` and Codex at low effort, and each reviews its own approvals, so turns stay short and nothing stops for you by accident. `-PrimaryAgent codex`, `antigravity` or `none` starts it with another primary, or without one.

Run it with `-Reset` again to come back to this state. `-Remove` deletes the sample projects and the demo data.

### 2. Answer the one-time questions off camera

Each agent asks once whether to trust a new folder. Do a dry run first, so the recording doesn't stop on them:

1. In the primary's tab, answer Claude's trust question for its folder.
2. Start a Claude Code, a Codex and an Antigravity session in each sample folder, answer the trust question, and close the tab.
3. If Codex offers an update, skip it, or take it before you record.
4. Exit the demo copy from its tray icon, run `demo-setup.ps1 -Reset`, and repeat step 1.

### 3. Keep private things out of the picture

The demo copy shares your agents' sign-ins and your PC, so check these before you publish a recording or a picture:

| Where | What can show | What to do |
|---|---|---|
| Antigravity's banner | Your Google account's email | Never select an Antigravity tab on camera. Its card is enough |
| Claude Code's banner | Your plan's name | Fine to show, or crop it |
| A Codex tab while it runs commands | Paths under `C:\Users\<you>` | Show its card in place of its tab |
| The inspector's Memory and System prompt pages | Your own instruction files and paths | Show Overview and Context |
| History | Each agent's sessions from the past week, below the closed ones | Frame only the closed ones at the top |
| The session panel | Every Claude Code session on the PC, by name | Keep it closed |
| The primary's answer to "what's everyone working on?" | Claude Code sessions outside Agmen | Ask about "your children" |

**Connect moves Antigravity to the demo copy.** Its config points at one copy of Agmen at a time. If you choose **Connect here** in the demo copy, open your own copy afterwards and connect there again.

### 4. Recording

- Capture the workspace window only. In OBS, use **Window Capture**.
- Models answer in their own time. Record each shot in full and cut the waits; say "a few seconds later" where you cut.
- Record the voice-over after the screen. The lines below are a guide, not a script to read word for word.

## Outline

| Time | Part | In the README |
|---|---|---|
| 0:00 | Hook: one prompt, three agents at work | See it work |
| 0:15 | The problem | The opening |
| 0:30 | Install, and a first session | Get started, steps 1 to 3 |
| 0:55 | One prompt, a team | Get started, step 4 |
| 1:35 | It tells you when a session needs you | See who needs you |
| 1:50 | One agent checks another's work | See it work, the diagram |
| 2:10 | Switch agents in the middle | Switch agents in the middle of a conversation |
| 2:25 | Look inside | Look inside a session |
| 2:40 | It all comes back | Pick up where you left off |
| 2:55 | Close | Get started |

## Shots

### 1. Hook (0:00 to 0:15)

- **On screen.** The best of shot 4, sped up: the prompt, three cards appearing, amber dots, a report arriving. Record it last and place it first. `docs/images/tree.gif` shows the rhythm.
- **Say.** "I asked for three things. One session handed them out, to Claude Code and to Codex. They worked at the same time, and each one reported back."

### 2. The problem (0:15 to 0:30)

- **On screen.** Four separate terminal windows, then a cut to the workspace.
- **Say.** "If you run more than one coding agent, you know the routine. Which one finished? Which one is waiting for me? And when I want one to check another's work, I'm the one copying text between them. Agmen puts them in one window, and connects them."

### 3. Install, and a first session (0:30 to 0:55)

- **On screen.** The README's **Get started**. Click the setup link, run it, and cut to the workspace. Click **+ New session ▾**, hold on the three agents, pick **Claude Code** and `C:\agmen-demo\weather-cli`. Point at its card: dot, model, branch. Then close the tab, so the next shot starts clean.
- **Say.** "It's a normal Windows setup, with no administrator rights. Agmen runs the agents you already have, signed in as you, so there are no API keys. Every tab is the real program, with its own commands and permission prompts."

### 4. One prompt, a team (0:55 to 1:35)

- **On screen.** Select **★ Primary** and type:

  > In C:\agmen-demo\weather-cli, start a Codex session named api-tests to add pytest tests for forecast(), and a Claude Code session named cache-fix, colored bug, to find why the cache never expires and fix it. In C:\agmen-demo\weather-site, start a Claude Code session named site-docs to add install and usage sections to index.html. Put a one-line summary on each card, and tell me when they report back.

  Three cards appear under the primary. Cut to the first report arriving in its terminal: `[From your child, cache-fix] …`, then to its summary when all three are done. The whole run takes about a minute.
- **Say.** "This is the primary session. I talk to it, and it starts the others. Amber is working, green is done. I didn't open a single terminal. When a child finishes, its report goes back to the primary on its own, and the primary tells me what's left for me to decide."
- **Pictures.** `tree.gif`, `child-report.png`.

### 5. It tells you when a session needs you (1:35 to 1:50)

- **On screen.** Select another tab. In `cache-fix`, or in any Claude Code session you have open, type the following first:

  > Ask me whether this release should be 0.3.1 or 0.4.0, as a multiple-choice question. Then put the version I pick in CHANGELOG.md.

  The dot turns blue and the card says **needs input**. Click the card and answer.
- **Say.** "Blue means it's waiting for me. The card says so, and if I'm in another app, Windows does too."
- **Picture.** `needs-input.png`.

### 6. One agent checks another's work (1:50 to 2:10)

- **On screen.** In the primary, type:

  > Have cache-fix start a Codex child named diff-review to review its uncommitted change. Keep the report to a few lines, and tell me when it's back.

  `diff-review` appears under `cache-fix`, a level deeper.
- **Say.** "Children can have children. Here Claude Code made the fix, and it has Codex review it. The answer comes back up the tree: Codex to Claude, Claude to the primary, the primary to me."
- **Pictures.** `workspace.png`, `orchestrator.png`.

### 7. Switch agents in the middle (2:10 to 2:25)

- **On screen.** Select `cache-fix`, click **Claude Code ▾** in the header and choose **Codex**. Ask it "what did you change, and why?".
- **Say.** "I can switch agents the way I'd switch models. Codex takes over in the same tab, and it knows the whole conversation."
- **Picture.** `switch-agent.png`.

### 8. Look inside (2:25 to 2:40)

- **On screen.** Select a Claude Code session and click **Inspector**, then **Context**.
- **Say.** "And I can look inside any session: what fills its context, the tools it has, and every message."
- **Picture.** `inspector.png`.

### 9. It all comes back (2:40 to 2:55)

- **On screen.** Right-click the tray icon and choose **Exit**. Start the demo copy again with `.\docs\launch\demo-setup.ps1`. Every card returns, in the same tree.
- **Say.** "Exit, reboot, lose power. Every tab comes back, with its conversation and its place in the tree."

### 10. Close (2:55 to 3:05)

- **On screen.** The finished tree, then the README's **Get started**.
- **Say.** "Agmen is free and open source, for Windows 10 and 11. The link is below."

### If there's time: the Software bake-off (30 seconds)

- **On screen.** A workspace that runs the plugin, at the **Pick** stage. `docs/plugins.md` has the steps to get there.
- **Say.** "When a change really matters, I give it to all three. Each one works on its own branch, they review each other, and I keep the best."
- **Picture.** `bakeoff.png`.

## A 60-second version

For the end of another video, use shots 1, 4, 6 and 10: the hook, the prompt with the reports arriving, one agent reviewing another, and where to get it.

## How the README's pictures were made

Most come from the demo state above, with the prompts in shots 4 to 6. They show the workspace window at 150% scaling, with its frame.

| Picture | What it shows |
|---|---|
| `workspace.png`, `tour.png` | The finished tree, with an Antigravity session and a changelog session added under the primary. `tour.png` adds the numbers |
| `tree.gif` | Shot 4, cut to five captioned steps |
| `child-report.png` | Shot 4, as `cache-fix` reports while the other two still work |
| `needs-input.png` | Shot 5 |
| `orchestrator.png` | After shot 6, with `cache-fix` selected |
| `new-session-menu.png`, `primary-agent.png`, `workspaces-menu.png`, `card-menu.png`, `switch-agent.png` | The menus |
| `inspector.png`, `working-memory.png`, `history.png` | A Claude Code session's inspector, its working memory, and a closed session with the one under it |
| `agent-settings.png`, `connect.png` | The two settings windows. `connect.png` shows them as they are before anything is connected |
| `bakeoff.png` | A workspace that runs the Software bake-off, at the **Pick** stage |
| `icon.png` | Agmen's icon, from `src/Agmen.ico` |
