using System.Text.Json.Nodes;

namespace Agmen.Mcp;

/// <summary>
/// The tools the Agmen MCP server offers, with their input schemas. What a session sees depends
/// on its role, which the server learns from Agmen when it starts: every tab gets the tree
/// tools, the primary also gets its overview of every session, and a session outside Agmen
/// gets none.
/// </summary>
public static class McpTools
{
    public const string PrimaryInstructions =
        "You are the primary session in Agmen, the user's Windows workspace, at the top of their session tree. " +
        "spawn_child starts child sessions under you, of any agent: Claude Code, Codex or Antigravity. " +
        "Set inherit_context to give a new child a snapshot of your recorded conversation. " +
        "If you switched agents in this tab, read_handoff gives you the history brought over from the previous agents, and search_handoff finds text in it. " +
        "message_child, read_child and list_children direct and follow them; you direct only your own children. " +
        "list_sessions and read_session give you a read-only view of every session.";

    public const string TabInstructions =
        "Agmen runs this session in a tab of the user's session tree. spawn_child starts child sessions under you, of " +
        "any agent; message_child, read_child and list_children direct and follow them. message_parent reports to the " +
        "session that started you. Set inherit_context on spawn_child to give it a snapshot of your recorded conversation. " +
        "read_handoff pages through the snapshot you received when forking or switching agents, and search_handoff finds text in it. Children of the same top-level tab can " +
        "use list_siblings and message_sibling to share a chosen message or excerpt. whoami shows your place in the tree.";

    public const string OutsideInstructions =
        "This session isn't running inside Agmen, so Agmen's tools aren't available here.";

    public const string PluginInstructions =
        " This workspace runs a plugin with a workflow. list_skills shows the skills for your part in it and read_skill " +
        "loads one; workflow_status shows the run, and report_stage tells it how your part of the current stage is going.";

    /// <summary>Tools only the primary gets: its read-only overview of every session, notifications, and running the workflow.</summary>
    public static readonly HashSet<string> PrimaryOnly = new(StringComparer.Ordinal)
    {
        "list_sessions", "read_session", "focus_session", "notify", "start_workflow", "advance_workflow", "create_worktree",
    };

    /// <summary>Tools that exist only in a workspace with a plugin.</summary>
    public static readonly HashSet<string> PluginOnly = new(StringComparer.Ordinal)
    {
        "list_skills", "read_skill", "workflow_status", "report_stage", "start_workflow", "advance_workflow", "create_worktree",
    };

    /// <summary>Tools only a session that is a step of a workflow gets: its task, and handing work on.</summary>
    public static readonly HashSet<string> NodeOnly = new(StringComparer.Ordinal) { "get_node_task", "finish_node", "ask_node" };

    /// <summary>Tools a step doesn't get: it can't change or run the workflow that judges it.</summary>
    public static readonly HashSet<string> NotForNodes = new(StringComparer.Ordinal) { "set_workflow", "run_workflow" };

    /// <summary>
    /// What the workspace adds to the tools: a plugin, and whether it may make git worktrees. And
    /// whether the session is a step of another session's workflow, and may start children.
    /// </summary>
    public sealed record Features(bool Plugin, bool Worktrees, bool Node = false, bool Children = true)
    {
        public static readonly Features None = new(false, false);
    }

    private const string Colors = """["bug", "planning", "execution", "ready", "none"]""";
    private const string Agents = """["claude", "codex", "antigravity"]""";

    private const string Field = """
        { "type": "object", "additionalProperties": false, "properties": { "name": { "type": "string" },
          "type": { "type": "string", "enum": ["text", "number", "yesno", "list", "file"] },
          "description": { "type": "string" }, "required": { "type": "boolean" } }, "required": ["name"] }
        """;

    private static readonly string CatalogJson = """
    [
      {
        "name": "get_node_task",
        "title": "Get your step's task",
        "description": "You are a step of a workflow. Get your task: your instructions, what good looks like, the results handed to you, and the output to hand back. Call it whenever an [Agmen workflow] message tells you that you have work.",
        "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "finish_node",
        "title": "Hand back your result",
        "description": "Finish your step's pass and hand its result to the workflow, which sends it to the next step. Call it once, when the work is done. Agmen checks the output against the form get_node_task gives, and tells you what to correct.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "outcome": { "type": "string", "enum": ["done", "pass", "fail", "blocked"], "description": "done for a work step. pass or fail for a gate. blocked when something you can't solve stops you." },
            "summary": { "type": "string", "description": "What you did and what the next step needs to know; for a fail, each thing to change; for blocked, what you need." },
            "output": { "type": "object", "description": "The fields get_node_task lists, by name." }
          },
          "required": ["outcome", "summary"]
        }
      },
      {
        "name": "ask_node",
        "title": "Ask a helper step",
        "description": "Hand a piece of work, such as a review, to one of the helpers get_node_task lists. End your turn after it: the result comes back to you as a message, and then you go on with your step.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "node": { "type": "string", "description": "The helper's id." },
            "request": { "type": "string", "description": "What to do, with all the context it needs: it doesn't see your conversation." }
          },
          "required": ["node", "request"]
        }
      },
      {
        "name": "get_workflow",
        "title": "Show your session's workflow",
        "description": "Show the workflow this session holds, or is a step of: its definition in the form set_workflow takes, the run, and each step's state and latest result.",
        "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "set_workflow",
        "title": "Make or change your workflow",
        "description": "Turn this session into a workflow, or replace its workflow with a changed one. Do it only when the user asks. Each step is a child session of its own, and Agmen carries results along the links. Read get_workflow first when there is one, and pass the whole definition back with your changes. A run under way goes on with the new definition. The user sees it in this session's Workflow tab and can edit it there. Use the fewest steps that do the job, most often 2 to 5: each step is a fresh session that reads its inputs again, which costs time and tokens. Let one step do what one agent can do in one go, and add a gate or a user step only where a mistake would be costly to find later. Before you make a new workflow, show the user its steps in a few lines and ask.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "workflow": {
              "type": "object", "additionalProperties": false,
              "properties": {
                "name": { "type": "string" },
                "description": { "type": "string" },
                "nodes": {
                  "type": "array",
                  "items": {
                    "type": "object", "additionalProperties": false,
                    "properties": {
                      "id": { "type": "string", "description": "Short and stable: letters, digits, dots, dashes." },
                      "name": { "type": "string" },
                      "kind": { "type": "string", "enum": ["work", "gate", "user"], "description": "work does a task. gate judges the work before it, pass or fail. user waits for the user's decision, with no session." },
                      "agent": { "type": "string", "enum": AGENTS },
                      "model": { "type": "string" },
                      "effort": { "type": "string" },
                      "instructions": { "type": "string", "description": "The core instructions. The step doesn't see this conversation, so they stand alone." },
                      "good": { "type": "string", "description": "What good looks like. A gate measures the work against this, so make it checkable." },
                      "inputs": { "type": "array", "items": FIELD, "description": "What the step expects from the steps before it. Use the names they hand it over under." },
                      "output": { "type": "string", "description": "The final output, in words." },
                      "outputs": { "type": "array", "items": FIELD, "description": "The named parts of the output. Agmen refuses a result without them." },
                      "tools": {
                        "type": "object", "additionalProperties": false, "description": "What the step may use. Everything but children is on by default.",
                        "properties": {
                          "edit": { "type": "boolean" }, "commands": { "type": "boolean" }, "web": { "type": "boolean" },
                          "children": { "type": "boolean", "description": "Start sessions or subagents of its own." },
                          "servers": { "type": "array", "items": { "type": "string" }, "description": "Only these MCP servers; leave out for all." }
                        }
                      },
                      "helpers": { "type": "array", "items": { "type": "string" }, "description": "Ids of steps it may ask for a piece of work with ask_node." },
                      "fresh": { "type": "boolean", "description": "Start a new session on every pass, so a judge isn't swayed by its earlier verdicts." },
                      "startOnAny": { "type": "boolean", "description": "Start on the first result that arrives instead of waiting for all." },
                      "folder": { "type": "string", "description": "Default: this session's folder." },
                      "x": { "type": "number" }, "y": { "type": "number" }
                    },
                    "required": ["id", "name"]
                  }
                },
                "links": {
                  "type": "array",
                  "items": {
                    "type": "object", "additionalProperties": false,
                    "properties": {
                      "from": { "type": "string" }, "to": { "type": "string" },
                      "when": { "type": "string", "enum": ["always", "pass", "fail"], "description": "pass and fail only from a gate or user step." },
                      "maxPasses": { "type": "integer", "minimum": 1, "maximum": 20, "description": "How many times a run may take it. A link that closes a loop needs one." },
                      "atLimit": { "type": "string", "enum": ["ask", "continue", "stop"], "description": "Then: ask the user, go on as if it had passed, or stop the run." }
                    },
                    "required": ["from", "to"]
                  }
                },
                "gadgets": {
                  "type": "array", "description": "Optional: numbers the user follows above the board while it runs, such as tokens, credits spent or shots done. Add one only when the user asks for it. Leave it out to keep the present ones.",
                  "items": {
                    "type": "object", "additionalProperties": false,
                    "properties": {
                      "id": { "type": "string" }, "name": { "type": "string" }, "unit": { "type": "string" },
                      "source": { "type": "string", "enum": ["updates", "tokens", "output-tokens", "passes"], "description": "updates: the steps report it with update_gadget. The others Agmen counts by itself. Default: updates." },
                      "steps": { "type": "array", "items": { "type": "string" }, "description": "Ids of the steps that feed it; none means every step. @session is the session that holds the workflow." },
                      "instructions": { "type": "string", "description": "For updates: what to report and when. The steps see this." },
                      "combine": { "type": "string", "enum": ["sum", "latest"], "description": "sum adds up the steps' parts; latest is the last number reported." },
                      "required": { "type": "boolean", "description": "A step can't finish a pass before it has reported." },
                      "limit": { "type": "number" },
                      "atLimit": { "type": "string", "enum": ["pause", "warn", "goal"], "description": "pause stops new steps from starting until the user goes on; warn only tells the user; goal makes the limit something to reach." },
                      "show": { "type": "string", "enum": ["number", "steps", "trend"], "description": "Only the number, or with each step's part, or with its course over time." }
                    },
                    "required": ["id", "name"]
                  }
                }
              },
              "required": ["name", "nodes"]
            }
          },
          "required": ["workflow"]
        }
      },
      {
        "name": "update_gadget",
        "title": "Update a workflow gadget",
        "description": "Report a number the user follows beside the workflow, such as credits spent or shots done. A step updates the gadgets get_node_task lists for it; the session that holds the workflow updates any whose source is updates. Report each change as soon as it happens, and only what really happened. The answer says where the gadget stands and whether a limit is reached.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "gadget": { "type": "string", "description": "The gadget's id." },
            "add": { "type": "number", "description": "Add this to the number; negative corrects it." },
            "value": { "type": "number", "description": "Or set the number: for a gadget that sums, your own part of it in this run." },
            "goal": { "type": "number", "description": "Only for a gadget that counts toward a goal: the goal of this run, such as the number of shots." },
            "note": { "type": "string", "description": "What it was for, in a few words." }
          },
          "required": ["gadget"]
        }
      },
      {
        "name": "run_workflow",
        "title": "Run your workflow",
        "description": "Start this session's workflow on a task, or pause, continue or stop its run. Do it only when the user asks. A run starts a session for each step. When it ends, its result comes to you as a message, so end your turn after starting it.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "action": { "type": "string", "enum": ["start", "pause", "continue", "stop"], "description": "Default: start." },
            "task": { "type": "string", "description": "For start: what this run should do. Every step sees it, so include the context it needs." }
          }
        }
      },
      {
        "name": "whoami",
        "title": "Where am I in the tree",
        "description": "Tell you which Agmen tab you run in: your name, your agent, your folder, your parent session if you have one, and your children.",
        "inputSchema": { "type": "object", "properties": {} },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "list_children",
        "title": "List your children",
        "description": "List the child sessions you started, or that the user put under you: each one's name, agent, status (busy, idle, waiting for the user, ended), folder, its own children, and any messages still waiting to be typed into it.",
        "inputSchema": { "type": "object", "properties": {} },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "spawn_child",
        "title": "Start a child session",
        "description": "Start a new session as your child, in its own Agmen tab under yours: Claude Code, Codex or Antigravity. Give it its first task in message. It starts in your folder unless you name another, and it reports its result back to you with message_parent; Agmen also tells you when the turn your task starts is over. It runs on the model, effort and permissions the user set for that agent in Agmen, unless you give it a model or effort of its own. You can have 12 children running at once and start 12 an hour, and the tree goes 4 levels deep. Start children only when the user or your parent asks you to, or the task you were given asks for it.",
        "inputSchema": {
          "type": "object",
          "properties": {
            "agent": { "type": "string", "enum": AGENTS, "description": "The agent CLI to run: claude (Claude Code), codex (OpenAI Codex) or antigravity (Google's Antigravity CLI). Default: the same agent as you." },
            "message": { "type": "string", "description": "The child's first task. Make it self-contained: what to do, why, and what done looks like." },
            "name": { "type": "string", "description": "A short name such as api-tests: letters, digits, dots, dashes and underscores. Default: the agent and a number, such as codex-1." },
            "folder": { "type": "string", "description": "The folder to work in. Default: your own folder. list_projects finds local projects." },
            "resume_session_id": { "type": "string", "description": "Resume an earlier conversation of the chosen agent as your child, instead of starting a new one." },
            "inherit_context": { "type": "boolean", "default": false, "description": "Give a fresh child a frozen copy of your recorded conversation, including any history you inherited. The child gets a short handoff and can page through the copy with read_handoff. Choose this option only when the child needs that history. Use it without resume_session_id." },
            "color": { "type": "string", "enum": COLORS, "description": "Color code for its card: bug (red), planning (blue), execution (yellow), ready (green)." },
            "model": { "type": "string", "description": "A model for the child, such as opus or sonnet for Claude Code, gpt-6.1-sol for Codex, or gemini-4-argon-high for Antigravity. Default: the user's setting for that agent." },
            "effort": { "type": "string", "enum": ["none", "low", "medium", "high", "xhigh", "max", "ultra", "persistent"], "description": "Reasoning effort for the child. none is for Antigravity; ultra and persistent are for some Codex models. Default: the user's setting for that agent." }
          }
        }
      },
      {
        "name": "read_handoff",
        "title": "Read your inherited conversation",
        "description": "Read a page of the conversation snapshot your tab received when forking or switching agents. Pages use UTF-16 character offsets. Start at zero and use next_offset from each result until end is true.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "offset": { "type": "integer", "minimum": 0, "default": 0, "description": "Character offset in your snapshot." },
            "count": { "type": "integer", "minimum": 1, "maximum": 16384, "default": 8192, "description": "Characters to read." }
          }
        },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "get_working_memory",
        "title": "Read your working memory",
        "description": "Read the working memory Agmen keeps for this session: the working context (the goal, where things stand, decisions and why, what was ruled out, next steps, the files that matter) and the lessons learned so far. Read it first when Agmen starts your session over.",
        "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "search_handoff",
        "title": "Search your inherited conversation",
        "description": "Find text in the conversation snapshot your tab received when forking or switching agents: messages, tool calls and their results, including parts you haven't read. Returns the newest matches first, each with an excerpt and its offset; read_handoff with that offset reads on from there. The search ignores case and matches the exact wording, so try a file name, a command or a distinctive word.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "query": { "type": "string", "minLength": 2, "maxLength": 200, "description": "The text to find, on one line." },
            "limit": { "type": "integer", "minimum": 1, "maximum": 20, "default": 8, "description": "Matches to return." },
            "before": { "type": "integer", "minimum": 0, "description": "Only matches before this offset. Pass older_before from a result to see older matches." }
          },
          "required": ["query"]
        },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "list_siblings",
        "title": "List your siblings",
        "description": "List the tab ID, name, agent and status of other direct children of your top-level parent. Use a listed tab ID to select a recipient.",
        "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "message_sibling",
        "title": "Share a message with one sibling",
        "description": "Send a message or selected excerpt to one sibling from list_siblings. Supply the text you want that sibling to receive. Agmen labels it with your name and queues it until the recipient can accept it.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "sibling": { "type": "string", "description": "One exact tab ID or unique full name from list_siblings." },
            "message": { "type": "string", "minLength": 1, "description": "The text or selected excerpt to share." }
          },
          "required": ["sibling", "message"]
        }
      },
      {
        "name": "message_child",
        "title": "Message a child",
        "description": "Send one of your children a message. Agmen types it into the child's prompt, labeled '[From your parent, <your name>]', as soon as the child is idle and nobody is typing there; until then it waits in a queue of at most 10, and the result says why. By default Agmen tells you when the turn your message starts is over. A child whose session ended is started again, resuming its conversation.",
        "inputSchema": {
          "type": "object",
          "properties": {
            "child": { "type": "string", "description": "The child's name from list_children. Optional when you have only one child." },
            "message": { "type": "string", "description": "What to tell it. Make it specific and self-contained." },
            "report_back": { "type": "boolean", "description": "Tell you when the turn this message starts is over. Default true." }
          },
          "required": ["message"]
        }
      },
      {
        "name": "read_child",
        "title": "Read a child",
        "description": "Read what one of your children has been doing, from its own records, without interrupting it: its latest prompts and replies, and what it is waiting for. Prefer this to messaging a child just to ask how it is going.",
        "inputSchema": {
          "type": "object",
          "properties": {
            "child": { "type": "string", "description": "The child's name from list_children. Optional when you have only one child." },
            "messages": { "type": "integer", "description": "How many recent messages to include. Default 6, at most 20." }
          }
        },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "message_parent",
        "title": "Message your parent",
        "description": "Send your parent session a message. Agmen types it into your parent's prompt, labeled '[From your child, <your name>]', as soon as your parent is free. Use it to report your result when you finish a task your parent gave you, or to ask your parent a question when you are blocked.",
        "inputSchema": {
          "type": "object",
          "properties": {
            "message": { "type": "string", "description": "What to tell your parent: the result, what changed and where, or the question." }
          },
          "required": ["message"]
        }
      },
      {
        "name": "update_child",
        "title": "Annotate a child",
        "description": "Set one of your children's color code and a one-line summary of what it is working on, shown on its card. Only the fields you pass change.",
        "inputSchema": {
          "type": "object",
          "properties": {
            "child": { "type": "string", "description": "The child's name from list_children. Optional when you have only one child." },
            "color": { "type": "string", "enum": COLORS, "description": "Color code for its card." },
            "summary": { "type": "string", "description": "One line, under 120 characters. Empty string clears it." }
          }
        }
      },
      {
        "name": "list_projects",
        "title": "List local projects",
        "description": "List local folders where Claude Code has been used, most recent first, with each folder's git remote, repository name, and current branch. Use it to find the right folder before starting a child there.",
        "inputSchema": {
          "type": "object",
          "properties": {
            "filter": { "type": "string", "description": "Only folders whose path or repository name contains this text." },
            "limit": { "type": "integer", "description": "At most this many. Default 30." }
          }
        },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "list_sessions",
        "title": "List every session",
        "description": "List every session Agmen can see, in tree order: each tab with its agent, parent and children, and Claude Code sessions running outside Agmen. Shows each one's status, folder, git branch, summary, and queued messages. Read-only: you direct only your own children.",
        "inputSchema": {
          "type": "object",
          "properties": {
            "include_ended": { "type": "boolean", "description": "Include tabs whose session has ended. Default true." }
          }
        },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "read_session",
        "title": "Read any session",
        "description": "Read what any session has been doing, from its own records, without interrupting it. For Claude Code sessions it also shows the todo list, files changed and recent commands.",
        "inputSchema": {
          "type": "object",
          "properties": {
            "session": { "type": "string", "description": "The session's name or id from list_sessions." },
            "messages": { "type": "integer", "description": "How many recent messages to include. Default 6, at most 20." }
          },
          "required": ["session"]
        },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "focus_session",
        "title": "Show a session",
        "description": "Bring a session to the front so the user can see it: its Agmen tab, or the window it runs in.",
        "inputSchema": {
          "type": "object",
          "properties": {
            "session": { "type": "string", "description": "The session's name or id from list_sessions." }
          },
          "required": ["session"]
        }
      },
      {
        "name": "notify",
        "title": "Notify the user",
        "description": "Show the user a Windows notification from Agmen. Use it sparingly, for things that need the user soon, such as a session that has been waiting on them for a while.",
        "inputSchema": {
          "type": "object",
          "properties": {
            "message": { "type": "string", "description": "One or two short sentences." },
            "session": { "type": "string", "description": "A session to open when the user clicks the notification." }
          },
          "required": ["message"]
        }
      },
      {
        "name": "list_skills",
        "title": "List your skills",
        "description": "List the skills this workspace's plugin gives you for your part in its workflow, each with what it's for. Load one with read_skill before you use it.",
        "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "read_skill",
        "title": "Read a skill",
        "description": "Read one of your skills from list_skills: its instructions, and the other files it comes with. Pass file to read one of those files.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "name": { "type": "string", "description": "The skill's name from list_skills." },
            "file": { "type": "string", "description": "A file in the skill's folder, as read_skill lists it. Default: the skill's instructions." }
          },
          "required": ["name"]
        },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "workflow_status",
        "title": "Show the workflow",
        "description": "Show the plugin's workflow: its stages, the current stage, which stages wait for the user's approval, and what each session reported.",
        "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false },
        "annotations": { "readOnlyHint": true }
      },
      {
        "name": "report_stage",
        "title": "Report your stage",
        "description": "Tell the workflow how your part of a stage stands, for the Workflow tab and the primary: working when you start, then done, failed or blocked, with a one-line note such as what changed and whether the tests pass.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "state": { "type": "string", "enum": ["working", "done", "failed", "blocked"] },
            "note": { "type": "string", "description": "One line, under 200 characters: the result, the numbers, or what blocks you." },
            "stage": { "type": "string", "description": "The stage's id from workflow_status. Default: the current stage." }
          },
          "required": ["state"]
        }
      },
      {
        "name": "start_workflow",
        "title": "Start a workflow run",
        "description": "Start a new run of the plugin's workflow at its first stage, replacing any earlier run in the Workflow tab. Start one when the user gives you work for the workflow.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": { "title": { "type": "string", "description": "What the run is for, in a few words." } },
          "required": ["title"]
        }
      },
      {
        "name": "advance_workflow",
        "title": "Move the workflow on",
        "description": "Move the run to another stage. It can't pass a stage that waits for the user's approval (an approval stage, or a stage with a gate) until they approve in the Workflow tab; Agmen tells you when they do.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": { "stage": { "type": "string", "description": "The stage's id from workflow_status." } },
          "required": ["stage"]
        }
      },
      {
        "name": "create_worktree",
        "title": "Make a worktree",
        "description": "Make a separate git worktree of a repository for one session, on a new branch from the repository's current commit, in the repository's .agmen-worktrees folder. Start that session with spawn_child in the folder this returns, so sessions working at once never touch each other's files. A worktree is reused by name, so use the same names each run.",
        "inputSchema": {
          "type": "object", "additionalProperties": false,
          "properties": {
            "repo": { "type": "string", "description": "The repository's folder." },
            "name": { "type": "string", "description": "The worktree's name, such as claude, codex or antigravity: letters, digits, dots, dashes and underscores." }
          },
          "required": ["repo", "name"]
        }
      }
    ]
    """.Replace("COLORS", Colors).Replace("AGENTS", Agents).Replace("FIELD", Field);

    private static readonly JsonArray Parsed = (JsonArray)JsonNode.Parse(CatalogJson)!;

    public static readonly HashSet<string> Names =
        Parsed.Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether a session in this role may call the tool.</summary>
    public static bool Allowed(string role, string tool, Features? features = null)
    {
        features ??= Features.None;
        if (Flows.FlowFeature.Tools.Contains(tool) && !Flows.FlowFeature.Enabled) return false;
        if (PluginOnly.Contains(tool) && !features.Plugin) return false;
        if (tool == "create_worktree" && !features.Worktrees) return false;
        if (tool == "spawn_child" && !features.Children) return false;
        if (features.Node ? NotForNodes.Contains(tool) : NodeOnly.Contains(tool)) return false;
        return role switch
        {
            "primary" => Names.Contains(tool),
            "tab" => Names.Contains(tool) && !PrimaryOnly.Contains(tool),
            _ => false,
        };
    }

    /// <summary>Why a session can't call a tool that <see cref="Allowed"/> turned down.</summary>
    public static string Refusal(string role, string tool) =>
        !Names.Contains(tool) ? $"Agmen has no tool called '{tool}'."
        : role == "tab" && PrimaryOnly.Contains(tool) ? $"'{tool}' is only for the primary session."
        : role != "none" && tool == "spawn_child"
            ? "Your step may not start sessions of its own. The user sets that in the Workflow tab. Use ask_node if you have helpers."
        : $"'{tool}' isn't available to this session.";

    public static string InstructionsFor(string role, Features? features = null) => role switch
    {
        "primary" => PrimaryInstructions + (features?.Plugin == true ? PluginInstructions : ""),
        "tab" => TabInstructions + (features?.Plugin == true ? PluginInstructions : ""),
        _ => OutsideInstructions,
    };

    /// <summary>The tools for a role, as a fresh copy each time, because a JSON node can only belong to one parent.</summary>
    public static JsonArray Catalog(string role, Features? features = null)
    {
        var tools = Parsed.Where(t => Allowed(role, t!["name"]!.GetValue<string>(), features)).Select(t => t!.DeepClone()).ToArray();
        // In a plugin workspace a child can be started in one of the plugin's roles.
        if (features?.Plugin == true && tools.FirstOrDefault(t => t!["name"]!.GetValue<string>() == "spawn_child") is { } spawn)
            spawn["inputSchema"]!["properties"]!.AsObject()["role"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The child's role in this workspace's workflow, from workflow_status or list_skills. It gets that role's instructions and skills, and a lane in the Workflow tab.",
            };
        return new JsonArray(tools);
    }
}
