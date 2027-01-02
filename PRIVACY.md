# Privacy policy

**In effect from January 2, 2027.** This policy covers Codalus IDE (the desktop app, its `codalus` command line and the plugins built into it) and its website, [codalus.dev](https://codalus.dev/). Codalus IDE is a free, open-source project, run by its maintainer and contributors in the [codalus-ide repository](https://github.com/codalus-dev/codalus-ide).

## In short

- **The Codalus IDE project doesn't collect your data.** The app has no telemetry, no advertising and no Codalus account, and the project runs no server that receives your code, your files or anything about how you use the app.
- **What the app saves stays on your computer**, in folders you can open and delete.
- **The app goes online only for what's listed below**, straight to the service named there. Services that need your account, a key or your code are contacted only after you set them up.
- **AI assistance is off** until you turn it on and choose who answers.

## What the app keeps on your computer

| What | Why | How long |
|---|---|---|
| Your settings, keyboard shortcuts, snippets, profiles and window layouts | to start the way you left it | until you change or delete them |
| Recent solutions, the folders you trust, open files, breakpoints and bookmarks | to reopen your work | until you remove or replace them |
| **AutoRecover**: copies of files with unsaved changes | to restore them after a crash | until you save or discard the changes |
| **Local History**: earlier versions of the files you save | to go back to one | the last 50 versions of each file |
| Database connections without their passwords, and the text of the queries you ran | to connect and run them again | connections until you delete them, the last 200 queries |
| The names and servers of the Git hosting accounts you signed in to | to show who is signed in | until you sign out |
| **Agent History**, when you use coding agents: your prompts, the agent's steps, and the text of the files it changed | to show which prompt wrote a line | 90 days (a setting), or as long as a commit has the changes; you can turn it off |
| **Agent Changes**, when you use coding agents: copies of the changed files before and after each prompt | to review and undo what an agent did | 30 days (a setting), or until you clear them; you can turn it off |
| The profiles of the browsers the app opens to debug web pages or for an agent | so that a page you signed in to stays signed in | until you delete it |
| Logs, caches and downloaded components | to find problems and to start faster | until you delete them; older debug logs are replaced |
| **Crash reports**, only if you turn them on | to attach to a problem report if you choose to | until you delete them |

They're in your user profile. None of it is sent to the project.

- **Windows**: `%APPDATA%\Codalus` and `%LOCALAPPDATA%\Codalus`. If you installed to another folder, the caches, downloads and logs are there.
- **macOS**: `Codalus` in `~/Library/Application Support`, `~/Library/Caches` and `~/Library/Logs`.
- **Linux**: `codalus` in `~/.config`, `~/.local/share`, `~/.local/state` and `~/.cache`.

A solution's own settings and state are in the `.codalus` folder next to it.

**Passwords, tokens and API keys** that you give the app to keep go to your operating system's credential store: Windows Credential Manager, the macOS Keychain, or the Secret Service on Linux. The app doesn't write them to its own files. Where there's no credential store, they last until the app closes. Keys that you write into a settings file yourself stay in that file. Signing out, or removing a key or a saved password, deletes it.

## When the app goes online

Every service you connect to sees your IP address and the usual technical details of a request, such as the app's name. What it does with them is in its own privacy policy. The project gets none of it.

**By itself**

- **Updates**: the app asks GitHub for new releases after it starts and every 4 hours, and downloads them. It sends nothing about you or your projects. `update.mode` set to `off` stops it.
- **Plugins you installed from the gallery**: once a day, the app asks the plugin sources (nuget.org by default) for new versions of them.

**When you use the feature that needs it**

- **NuGet feeds** (nuget.org by default), to search for, check and restore packages: the names and versions of the packages.
- **Downloads of tools**: Node.js and the web language servers, debuggers, .NET SDKs and their release information, agents' command-line tools, and JSON schemas, from their publishers, GitHub or npm.
- **Help on a keyword** (F1) opens Microsoft Learn in your browser.
- **Symbol servers and Source Link**, off until you turn them on: the names and build IDs of the modules, or the address of the source file.

**When you connect it to a service**

- **Git remotes, and GitHub, GitLab and Azure DevOps**: your commits, pull requests, comments and work items, when you push or send them. Nothing goes to a hosting service's API until you sign in to it. The sign-in's token goes from the service to your computer, not to the project.
- **Databases, cloud accounts, Kubernetes clusters, containers and remote machines** that you add: what you ask the app to run there.
- **Settings Sync**: your settings, shortcuts, snippets and layouts, to the folder or Git repository you choose.
- **Public tunnels** (Cloudflare or ngrok): the traffic of the app you expose, while the tunnel is open.
- **AI assistance**: see below.

The [network access table](docs/user-guide/settings.md#updates-and-network-access) in the user guide lists the addresses and how to turn each one off.

The tools the app runs, such as the .NET SDK, have telemetry of their own, and the app turns it off for the builds and tools it starts. Programs you run yourself, in the terminal or as your own app, send what they're made to send.

## AI assistance

AI assistance is **off by default**. It sends something only when you turn it on and choose a provider with your own key, a model on your own computer, or a coding agent with its own account.

- **What is sent**: your question or the action you asked for, with the context it needs, such as the selected code, files, errors or a diff. In agent mode, and with a coding agent, also what the agent reads to do its task. Suggestions while you type send the code around the caret, if you turn them on.
- **To whom**: only the provider or agent you chose (for example Anthropic, OpenAI, Google, GitHub or xAI), under your agreement with it and its privacy policy. It never passes through the project.
- **What the app leaves out**: files that Git ignores, files you exclude (`.codalusignore`, `ai.exclude`), and files known to hold secrets. Secrets it recognizes in the text are replaced. It recognizes them by patterns, so it can miss one. A coding agent's own command-line tool also reads files by itself, and the app can't filter those. The same goes for an agent outside the app that you let use its MCP server, which is off until you turn it on.
- **Seeing it**: the **AI Requests** window shows what an AI action sent, word for word.
- **Stopping it**: turn AI assistance off, remove the key or disconnect the agent, at any time.

More is in the user guide, under [What is never sent](docs/user-guide/ai.md#what-is-never-sent).

## When you contact the project

**Help → Report a Problem** sends nothing by itself. It fills in a GitHub issue in your browser with your text, the app's version, your operating system, and the end of the app's log with recognized secrets removed. You see all of it first, and can leave the log out. What you then submit is **public** on GitHub, under [GitHub's privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

## The website

codalus.dev sets no cookies and has no analytics, advertising or third-party scripts. GitHub Pages hosts it and [logs visitors' IP addresses for security](https://docs.github.com/en/pages/getting-started-with-github-pages/what-is-github-pages#data-collection). Downloads come from GitHub, which shows the project how many times each file was downloaded, not by whom.

## Plugins from others

A plugin you install runs with your rights and can have its own data practices. The gallery shows who publishes it and the permissions it declares before you install it. Its publisher's policy applies, not this one.

## Sharing, and your choices

The project sells and shares no personal information, because it receives none from the app. To see, copy or delete what the app keeps, use the folders above. Uninstalling may leave some of them, so delete them to remove everything. For data that a service you connected to holds, ask that service.

## Changes and questions

Changes to this policy are made in this file, and its [history](https://github.com/codalus-dev/codalus-ide/commits/HEAD/PRIVACY.md) shows each one. If the app ever starts to collect anything, this policy will say so first.

Ask questions in [a GitHub issue](https://github.com/codalus-dev/codalus-ide/issues), which is public. For something that should stay private, use [a private report](https://github.com/codalus-dev/codalus-ide/security/advisories/new).
