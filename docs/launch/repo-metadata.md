# Repository settings

What github.com/cxbxmxcx/agmen shows outside the README, and the commands that set it.

## Description

> Run Claude Code, Codex and Antigravity side by side in one Windows app, and let them work as a team: sessions start each other, review each other's work and report back to you.

## Website

https://github.com/cxbxmxcx/agmen/releases/latest

Change it to a demo video's address once there is one.

## Topics

```
claude-code  codex  antigravity  ai-agents  coding-agents  agent-orchestration
multi-agent  mcp  model-context-protocol  ai-coding  developer-tools  windows  wpf
dotnet  csharp  terminal  conpty
```

## Social preview

[social-preview.png](social-preview.png), 1280 × 640. It's the picture people see when they share the repository's address. GitHub has no command for it: upload it under **Settings → General → Social preview**.

## Commands

```powershell
gh repo edit cxbxmxcx/agmen `
  --description "Run Claude Code, Codex and Antigravity side by side in one Windows app, and let them work as a team: sessions start each other, review each other's work and report back to you." `
  --homepage "https://github.com/cxbxmxcx/agmen/releases/latest" `
  --add-topic claude-code,codex,antigravity,ai-agents,coding-agents,agent-orchestration,multi-agent,mcp,model-context-protocol,ai-coding,developer-tools,windows,wpf,dotnet,csharp,terminal,conpty `
  --enable-issues --enable-discussions=false --enable-wiki=false

# Kimi Code is no longer supported.
gh repo edit cxbxmxcx/agmen --remove-topic kimi-code

# SECURITY.md sends reports to private advisories, which must be switched on.
gh api -X PUT repos/cxbxmxcx/agmen/private-vulnerability-reporting
```

## Check as a visitor

In a private browser window, with no GitHub sign-in:

1. https://github.com/cxbxmxcx/agmen shows the README with its pictures, the recording and the diagram, in light and dark, with the description and topics on the right.
2. https://github.com/cxbxmxcx/agmen/releases/latest lists `Agmen-Setup-x64.exe`, `Agmen-win-x64.zip`, a `.sha256` file for each, and `install.ps1`.
3. The setup link in the README downloads the setup. The PowerShell lines under **Other ways to install** run in a new PowerShell window and end with Agmen's workspace open.
4. The repository's address, pasted into a chat app or a draft of a post, shows the social picture.
