# Contributing to Agmen

Thanks for helping. Agmen is a small app with one maintainer. The most useful contributions are bug reports with a log, fixes for an agent that changed its behavior, and small focused pull requests.

- [Report a bug](#report-a-bug)
- [Build and run](#build-and-run)
- [Run the checks](#run-the-checks)
- [Where things are](#where-things-are)
- [Send a pull request](#send-a-pull-request)
- [Package and release](#package-and-release)

## Report a bug

Open an [issue](https://github.com/cxbxmxcx/agmen/issues/new/choose) and include:

- your Agmen version, from the file properties of `Agmen.exe`;
- the agent and its version, such as `claude --version`, `codex --version` or `agy --version`;
- what you did, what you expected and what happened;
- the lines of `%APPDATA%\Agmen\agmen.log` from around that time.

**Read the log before you paste it.** It records folder paths, session names and the notifications the primary sent, so it includes your Windows user name. It leaves out your conversations, the prompts sessions start with, and the addresses and arguments of your MCP servers, which can hold keys. Remove whatever else you don't want public.

For a security problem, don't open an issue. [SECURITY.md](SECURITY.md) says what to do.

## Build and run

You need 64-bit Windows 10 or 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/cxbxmxcx/agmen
cd agmen
dotnet build
.\src\bin\Debug\net10.0-windows\Agmen.exe
```

A Debug build is a separate **dev** copy. It keeps its data in `%APPDATA%\Agmen-dev`, has a purple ring on its tray icon, and leaves the global shortcut keys to your installed copy. Your real sessions keep running in the installed one while you work.

Two things to know:

- **A running copy locks its build output.** If you use the dev copy for real work, build your changes somewhere else: `dotnet build --artifacts-path ..\agmen-build`.
- **Antigravity is connected to one copy at a time.** Its global config holds the path of the Agmen that connected it. **Connect** in a second copy moves it there, and Antigravity sessions in the first copy lose Agmen's tools until you connect there again.

To test without touching your own tabs, set `AGMEN_INSTANCE` to a name of your choice, such as `Agmen-test`. That copy gets its own data folder, lock and tool pipe. `docs\launch\demo-setup.ps1` builds a complete sample workspace that way.

## Run the checks

```powershell
dotnet run --project tests/Agmen.Tests.csproj -c Release -- --native
```

- `--native` adds the checks that open real terminals. The Build workflow on GitHub runs the others. It also installs the build, updates the last release to it and removes both again, which you shouldn't do on a computer where you use Agmen.
- `--real-providers` starts Claude Code, Codex and Antigravity, which must all be installed, and checks that each takes keys and pasted text. It sends no message and trusts no folder.
- `--only <group>` runs one group, or several with commas between them, such as `--only routing,turns`. A name it doesn't know lists them all.

The checks never have an agent do any work, so also run the app and try your change in a real session. If you touch how Agmen works with an agent, say which version of it you ran.

## Where things are

The app is in `src/`:

| Folder | What's in it |
|---|---|
| `Agents/` | What Agmen knows about each agent: finding it, its command line, its status and transcripts, Connect, and the MCP servers every session shares |
| `Hosting/` | A tab: the terminal, the agent's process, the message queue, moving between workspaces, and what is saved for restore |
| `Orchestration/` | The tool calls sessions make, the primary's folder and instructions, and reading transcripts |
| `Mcp/`, `Control/`, `Hooks/` | The tool server each agent starts (`Agmen.exe --mcp`), the pipe it talks to Agmen over, and the hook command (`Agmen.exe --hook`) |
| `Inspect/`, `Memory/` | What the inspector reads, and the working memory |
| `Plugins/`, `BuiltInPlugins/` | Loading and running workspace plugins, and the Software bake-off |
| `Services/` | Claude Code's session registry, restore, git info, named workspaces, updates, the login environment and the log |
| `WorkspaceWindow.*` | The workspace window, one file for each part of it: tree, primary, history, transfer, memory and so on |
| `MainWindow.*` | The floating session panel |
| `Flows/`, `FlowView.*` | An experiment that is switched off: a workflow of steps that belongs to one session |

Beside it are `tests/`, the checks with one file for each area; `docs/`, the pages and their pictures; and `installer/`, `publish.ps1` and `install.ps1`, the packaging and the PowerShell installer.

[How it works](docs/how-it-works.md) shows how these fit together. [PLAN.md](docs/PLAN.md) has the design decisions, what each agent supports, and what testing found.

## Send a pull request

- Open an issue first for anything larger than a fix, so we agree on the approach before you write it.
- Keep a pull request to one change. Say what you tested, and with which agent versions.
- Match the code around you: file-scoped namespaces, nullable enabled, and a summary comment on each type that says why it exists. Comments explain reasons, not what the next line does.
- Update the [user guide](docs/guide.md) when something a user can see changes, and the [README](README.md) when it changes what a newcomer should know.

**Changes to another program's config need extra care.** Connect writes to Antigravity's global config. Anything it adds must be shown in the Connect preview, be removed by Disconnect, and do nothing in sessions outside Agmen.

By contributing, you agree that your contribution is licensed under the [MIT license](LICENSE).

## Package and release

`.\publish.ps1` builds what a release ships, into `out\`: the app folder, `Agmen-win-x64.zip`, `Agmen-Setup-x64.exe` and their checksums. `-NoZip` builds the folder alone, which is enough to try a release build. `-OutDir` puts it somewhere else.

To release a version:

1. Set `<Version>` in `src/Agmen.csproj`, and write its notes in `docs/releases/v<version>.md`.
2. Push to `main` and wait for the Build workflow. Besides building and checking, it installs, updates and uninstalls the setup.
3. Push a tag with the same version, such as `v0.6.0`. The Release workflow builds the packages and publishes them with those notes.
