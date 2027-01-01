# Security

## Report a vulnerability

Please report it privately: open a [security advisory](https://github.com/cxbxmxcx/agmen/security/advisories/new) instead of a public issue. Say what you found, how to reproduce it, and which version of Agmen you used. You'll get an answer within a week.

Agmen is maintained by one person in their own time. There is no bug bounty.

## What Agmen can do on your computer

Agmen runs coding agents that can read, change and run things in the folders you start them in, with the permissions you give them. Here's what Agmen adds on top.

### Sessions and permissions

- **It starts agents and types into them.** A session can start child sessions and send them messages through Agmen's tools. Each session directs only its own children, and limits apply: 4 levels deep, 12 children for each session, and 12 new ones for each session in an hour.
- **Agmen's own tools run without an approval prompt.** That covers only the `agmen` tools, such as `spawn_child` and `message_parent`. Everything else an agent does follows the permission mode you set for it.
- **A child's permissions are yours to set.** A parent can choose a child's model and effort, never its permission mode.
- **Only your Windows account can reach the tools.** Tool calls arrive over a named pipe that no other account can open. Agmen finds the calling tab from the caller's process, so a session can't act as another one.
- **Messages between siblings carry what the sender chose.** Children of the same top-level session can share an excerpt. Agmen checks both against the current tree, and the message names the sender.

### Your conversations

- **Forking a session, or switching its agent, shares its conversation with the new agent.** That includes prompts, replies, and what tools were given and returned, which can hold sensitive project data. Private reasoning is left out, and so are fields named like a password, key, token or cookie. A secret in plain text, such as one a command printed, goes along. The new agent can send all of this to its provider as part of its normal work.
- **Handoffs are files on your disk**, in `conversation-history` in the workspace's data folder. A session can read only the one it inherited through Agmen's tools. Like your other files, they're open to any program that runs as you.
- **Working memory sends a session's new turns to Claude.** It's off until you turn it on for a session or a workspace. After each turn, Agmen runs Claude Code on your plan to update the notes, also when the session itself runs on another agent.
- **Named workspaces keep sessions and handoffs apart, not secret.** They run under the same Windows account, with the same agents and sign-ins.

### Other programs' settings

- **Connect changes Antigravity's global config.** It adds Agmen's tool server, permission for Agmen's tools, an `agmen` agent, status hooks and the MCP servers you share. It shows exactly what it writes before you choose, keeps a `*.agmen-backup` copy of each file it first changes, and **Disconnect** removes what it added. Claude Code's and Codex's config files are never changed.
- **Your MCP servers reach every agent.** Agmen shares the ones you added to Claude Code for your user. A server with env values or headers isn't put on Codex's command line, because those can be secrets.

### The network

- **Agmen has no telemetry.** An installed copy asks GitHub for the latest release, a minute after it starts and every six hours, and downloads it when it's newer. That sends GitHub your IP address and Agmen's version. **Check for updates** in the tray menu turns it off. Copies you run from the zip or build yourself never check.
- **The agents talk to their own services**, as they do outside Agmen.

## Checking a download

Releases aren't code-signed. Each one lists the SHA-256 of its setup and its zip. `install.ps1` checks the download against it, and so does Agmen before it installs an update. To check one yourself:

```powershell
Get-FileHash .\Agmen-Setup-x64.exe
```

Compare the result with `Agmen-Setup-x64.exe.sha256` on the [release page](https://github.com/cxbxmxcx/agmen/releases/latest).
