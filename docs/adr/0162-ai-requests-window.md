# 0162. The AI Requests window

- **Status:** accepted (2026-12-28; the maintainer's request, and the choice of a window of its own)
- **Date:** 2026-12-28
- **Deciders:** maintainer
- **Builds on:** ADR 0062 (`AiService`, the one gate, and the request log), ADR 0097 (the agent picked in AI Chat answers the IDE's AI features), ADR 0157 (AI review before commit)

## Context

An AI action (a commit message, a pull request's text, Fix with AI, a review) shows only its result. When the result is odd, nothing says what the model was asked or what it answered: the *AI* Output channel lists names and sizes, never content, on purpose (ADR 0062), as an Output channel is copied into bug reports as a whole. AI Chat has shown its own conversation from the start.

## Decision

**A tool window, AI Requests**, at the bottom, opened from **Tools > AI** or the palette: a row for each request of an action (what for, when, who answers, how it stands), and for the selected one its **Prompt** and its **Reply** as they went and came, word for word. The reply fills in while it streams.

| Question | Choices | Decision |
|---|---|---|
| Where | The *AI* Output channel; a document; a window of its own | **A window of its own**, the maintainer's choice. The Output channel stays names only |
| What is shown | The feature's own text; what `AiService` sends | **What is sent**: after exclusions, redaction and cutting, so the window also answers "what left my computer" |
| Which requests | All; the actions | **The actions** (`AiRoute.Action`). AI Chat shows its own conversation, and suggestions while typing would push everything else out within minutes |
| How long | On disk; in memory | **In memory, until the IDE closes**: a prompt holds code, and the setting that says how long to keep it isn't needed until someone asks for it. The newest 100 requests, and at most 10 million characters of them |

**Recorded in `AiService`**, where both ways to an answer meet, so an action added later is listed without doing anything. An external agent's session adds what a provider doesn't have: its thinking, and each tool it asked for and was refused.

**Cancelled isn't failed.** A request the user stops ends as cancelled; a failure shows its message in the reply.

## Consequences

- The window shows source code and diffs. **Clear** forgets the requests that have ended, and **Copy** takes the prompt and the reply for a bug report, when the user chooses to.
- A review of a large change is up to 8 requests, each with a row.
- Up to about 20 MB of memory when every request is large.

## Alternatives

- **The content in the *AI* Output channel**, at a verbose level: one stream for requests that run side by side, and code in a log that so far is safe to share.
- **A link from each action to its own request**: several places to build and to find. The window follows the newest request, so opening it after an action shows that action.
