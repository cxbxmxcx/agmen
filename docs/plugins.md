# Workspace plugins

A workspace plugin sets an Agmen workspace up for one kind of work. This page covers [using the one that comes with Agmen](#the-software-bake-off), [running a plugin](#running-a-plugin) and [writing your own](#the-plugin-folder).

A plugin gives the workspace:

- **roles** for child sessions, each with its own instructions and skills;
- **skills** that Agmen hands to each session through its own tools, so the same plugin works with Claude Code, Codex and Antigravity and changes none of their settings;
- **a workflow**: stages the primary moves through, some of which wait for your approval. The **Workflow tab** shows the run as a board, with one column for each session and one row for each stage.

A workspace runs one plugin at a time, and each workspace has its own plugins. Adding a plugin to one workspace doesn't add it to the others.

## The Software bake-off

<p align="center"><img src="images/bakeoff.png" width="860" alt="The Software bake-off board: a column for each session and a row for each stage, from Scope to Land, waiting for you to pick whose result to keep"></p>

Give Claude Code, Codex and Antigravity the same change to make, and keep the best result. It's useful when a change matters, when you can't tell which approach is right, or when you want to see how the agents compare on your own code.

**Before you start**, have a git repository, and two or more agents installed. Antigravity takes part once it's [connected](guide.md#connecting-antigravity).

1. Make a workspace for it: **Workspaces ▾ → New workspace…**, and name it, for example, `Bake-off`.
2. There, choose **Workspaces ▾ → Workspace plugin → Software bake-off**. The **Workflow** tab appears at the top of the sidebar.
3. Open the primary with **★** and ask for the change: *"Run a bake-off in C:\src\shop: make the product search faster, with the same results."*

The primary then works through the board:

| Stage | What happens |
|---|---|
| **Scope** | The primary settles what "better" means and writes one brief for everyone |
| **Implement** | Each agent makes the change in its own git worktree and branch, and commits it there |
| **Cross-review** | Each agent reviews another one's branch |
| **Compare** | The primary scores the results side by side and recommends one |
| **Pick** | You choose, with the **Pick** button under a result in the **Workflow** tab |
| **Land** | The primary gives you the commands that merge the chosen branch. It merges only if you ask |

Your own branch stays as it was until you merge. The other branches and worktrees stay too, in `.agmen-worktrees` inside the repository, until you delete them. Antigravity asks once whether it can trust each new worktree, so look for **trust folder?** on its card. If you close one of the sessions, the run goes on without it.

It's also a complete example to copy from: its files are in `src/BuiltInPlugins/software-bakeoff`.

## Running a plugin

In the workspace, open the **Workspaces** menu, then **Workspace plugin**:

| Item | What it does |
|---|---|
| **None** or a plugin's name | Runs that plugin in this workspace, or none. Agmen offers to restart the primary so it learns the workflow; the restarted primary continues the same conversation. |
| **Add a plugin from a folder…** | Uses a plugin folder where it is, which suits a plugin you're writing. Sessions read a skill from the folder each time, so an edit to one counts at once. For a change to the manifest, a role or the primary's procedure, choose **None** and then the plugin again, or restart Agmen. The folder is listed in the workspace's `plugins.json`. |
| **Install a plugin from a .zip…** | Copies a plugin into the workspace's own `plugins` folder. The zip holds `agmen-plugin.json` at its top, or inside its one top folder. Installing the same id again replaces the copy. |
| **Remove a plugin** | Takes a plugin out of this workspace. A folder used in place stays where it is; an installed copy goes to the Recycle Bin. Agmen's own plugins can't be removed. |

A plugin you add in place or install replaces a built-in plugin with the same id, in that workspace only. If a plugin doesn't load, the menu shows it as "(can't load)", and its tooltip says why.

## The plugin folder

```
my-plugin/
  agmen-plugin.json       the manifest (required)
  primary.md              the primary's procedure: how it runs the workflow
  roles/<role>.md         one instructions file per role
  skills/<name>/SKILL.md  one folder per skill, with any files it uses beside it
```

Only `agmen-plugin.json` and the files it names have fixed places. A plugin can carry anything else (scripts, templates, docs), and its text reaches those files through the placeholders below.

### agmen-plugin.json

```json
{
  "schema": 1,
  "id": "my-plugin",
  "name": "My plugin",
  "version": "0.1.0",
  "icon": "🧪",
  "description": "One or two sentences: what a workspace running it is for.",
  "capabilities": ["worktrees"],
  "primary": {
    "instructions": "primary.md",
    "skills": ["plan"]
  },
  "roles": [
    {
      "id": "builder",
      "name": "Builder",
      "icon": "🛠️",
      "instructions": "roles/builder.md",
      "skills": ["build", "check"],
      "agents": ["claude", "codex"]
    }
  ],
  "workflow": {
    "stages": [
      { "id": "plan", "name": "Plan", "description": "The primary plans the work.", "gate": "You approve the plan." },
      { "id": "build", "name": "Build", "role": "builder", "description": "Each builder does its part and reports." },
      { "id": "pick", "name": "Pick", "approval": true, "choose": true, "description": "You choose whose result to keep." }
    ]
  }
}
```

| Field | Rules |
|---|---|
| `schema` | Always `1`. |
| `id` | Lowercase letters, digits and dashes, up to 48 characters. The workspace remembers its plugin by id. |
| `name`, `version`, `icon`, `description` | Shown in the menu, on the Workflow tab and in the primary's instructions. `icon` is one emoji. |
| `capabilities` | Optional. `worktrees` gives the primary `create_worktree`. |
| `primary.instructions` | A file in the plugin folder: the procedure the primary follows. Agmen adds it to the primary's instructions, after a summary of the plugin's tools, roles and stages. |
| `primary.skills` | Skills the primary can load with `read_skill`. (The primary can read any of the plugin's skills; these are the ones listed for it.) |
| `roles[].id` | Lowercase letters, digits and dashes; not `primary`. The primary passes it as `role` to `spawn_child`. |
| `roles[].instructions` | A file in the plugin folder. Agmen puts it at the top of the child's first message. A front matter block is dropped, so a Claude Code agent file (`agents/<name>.md`) works as it is. |
| `roles[].skills` | The skills a child in this role can list and read. |
| `roles[].agents` | Optional: the agents that suit the role (`claude`, `codex`, `antigravity`). Empty means any. `kimi`, which Agmen ran through version 0.5.2, is skipped. |
| `workflow.stages[]` | At least one, in order. A run starts at the first. |
| `stages[].role` | Optional. A stage with a role is that role's work, and Agmen tells the primary once every session in that role has reported the stage done or failed. A stage without a role is the primary's. |
| `stages[].gate` | Optional. The stage is work that ends with your approval; the text says what you approve. When the primary reports the stage done (or the last session in its role does), Agmen asks you in the Workflow tab, and the run can't move past the stage until you approve. |
| `stages[].approval` | Optional. A stage that is yours alone: it waits for you, with nothing for the sessions to do. |
| `stages[].choose` | Only with `approval`. You approve by choosing one session's result. Agmen tells the primary which. |

Text files are read as UTF-8, up to 64 KB each.

### Skills

Each skill is a folder under `skills/` whose `SKILL.md` starts with front matter:

```markdown
---
name: build
description: What the skill does and when to use it, in one or two sentences.
---

# Build

The steps…
```

- `name` must match the folder's name.
- `description` can run over several lines (YAML `>` or `|` blocks work).
- When a session reads the skill, it gets the text after the front matter, the folder the skill is in, and a list of the skill's other files. It reads those with `read_skill` and `file`, or opens them in the folder. Pictures, spreadsheets and files over 64 KB are pointed to by path, not passed through.

### Placeholders

Agmen fills these in, in the primary's and roles' instructions and in every text file a session reads through `read_skill`:

| Placeholder | Becomes |
|---|---|
| `${AGMEN_PLUGIN_ROOT}` or `${CLAUDE_PLUGIN_ROOT}` | The plugin's folder |
| `${AGMEN_SKILL_DIR}` or `${CLAUDE_SKILL_DIR}` | The skill's folder (in skill files only) |

A plugin written for Claude Code (with `.claude-plugin/`, `skills/` and `agents/`) can therefore become an Agmen plugin by adding an `agmen-plugin.json` beside them. The plugin's skills and agents work for every agent Agmen runs, without installing the plugin into each one.

## What the sessions get

In a workspace that runs a plugin, Agmen's tool server adds these tools:

| Tool | Who | What it does |
|---|---|---|
| `list_skills` | everyone | The skills for the session's role. For the primary: its own skills, the roles it can start children in, with their skills, and the stages. |
| `read_skill` | everyone | A skill's text, or one of its files. A child reads only its own role's skills. |
| `workflow_status` | everyone | The run: stages, the current one, gates and approvals, and every session's reports. |
| `report_stage` | everyone | Report your part of a stage: `working`, `done`, `failed` or `blocked`, with a short note. It shows in the session's column on the board. |
| `start_workflow` | primary | Start a run with a title. A new run replaces the last one. |
| `advance_workflow` | primary | Move the run to a stage. It can't pass a stage that waits for your approval. |
| `create_worktree` | primary, with `worktrees` | A git worktree and branch for one session: `<repo>\.agmen-worktrees\<name>` on `agmen/<name>`. |

`spawn_child` also takes a `role`. Agmen gives the child that role's instructions and skills, shows the role on its card, and adds a column for it on the board. The primary's own instructions describe the plugin and its procedure.

## Writing the primary's procedure

The procedure is where a plugin does its work. Write it as numbered steps, one per stage, and name the tools and roles in each:

1. When to call `start_workflow`, and with what title.
2. For each stage: what the primary does itself, which roles it starts with `spawn_child` (and on which agents, in which folders), and what it sends them.
3. When to report its own stages with `report_stage`, and when to `advance_workflow`.
4. At a gate: report the stage done with a note on what to look at. Agmen asks you and tells the primary when you approve.
5. What the primary must never do: spend money, push, publish.

Role instructions should say what to do first, what not to touch, and how to finish: write the result, `report_stage` with `done` and a one-line note, then `message_parent`. `src/BuiltInPlugins/software-bakeoff` shows all of this.

## Checking a plugin

```
Agmen.exe --check-plugin "C:\path\to\my-plugin"
```

The command loads the plugin the way a workspace does. It prints the roles, skills and stages, or what's wrong (a missing skill, a role for an unknown agent, a file outside the plugin folder…). It exits with 0 when the plugin loads and 1 when it doesn't. In PowerShell, pipe it to `Out-String` so the shell waits for it to finish.

To try a plugin end to end, add it to a workspace you use for testing (**Add a plugin from a folder…**), run it, and give the primary work for it. The Workflow tab shows each stage as it moves. Agmen's log (`agmen.log` in the workspace's data folder) records every workflow step on lines starting `workflow:`.

## Sharing a plugin

Zip the plugin folder, with `agmen-plugin.json` at the top of the zip or inside its one top folder. The other person installs it with **Install a plugin from a .zip…**. Don't put keys or personal paths in a plugin: use placeholders for the plugin's own files, and let each user's agents keep their own connections.
