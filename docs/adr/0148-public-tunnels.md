# 0148. Public tunnels

- **Status:** accepted (2026-12-23; the maintainer's answers, D95: Cloudflare, then ngrok, not Microsoft's Dev Tunnels; built in; who may open a tunnel is asked each time; web projects, any local port, containers and Aspire; only the services ticked)
- **Date:** 2026-12-23
- **Deciders:** maintainer
- **Builds on:** ADR 0006 (build and run), ADR 0022 (the ASP.NET Core loop), ADR 0042 (containers), ADR 0102 (services under the debugger), ADR 0143 (the user's kubectl)

## Context

A phone, a webhook or a colleague can't reach an app on `localhost`. The classic IDE's Dev Tunnels give it a public URL while it runs.

**Microsoft's Dev Tunnels can't be used here.** Its SDK is MIT, but the relay is Microsoft's service. The [license terms](https://aka.ms/devtunnels/tos) (read 2026-12-23) allow the `devtunnel` tool only together with the classic IDE and its successor Microsoft products and services, and say they also apply to Microsoft's services for the software. Using the SDK in place of the tool doesn't change what the service's terms allow. The roadmap already lists it as a proprietary trap.

| | Cloudflare quick tunnels | ngrok |
|---|---|---|
| Tool | `cloudflared`, Apache 2.0 | `ngrok`, proprietary; its terms limit redistribution |
| Account | none | the user's (a free plan exists) |
| URL | new for each tunnel | one stable domain on the free plan |
| Restricted access | `--allowed-mail`: a one-time PIN by email | a traffic policy: sign-in with Google, then only the addresses listed; a few people a month on the free plan |
| Limits | no Server-Sent Events, 200 requests at once, no uptime guarantee | 1 GB and 20,000 requests a month, a warning page in browsers |

## Decision

**Built in, over the user's own tool.** Tunnels change what a run does (its variables, the page it opens), which the plugin API has nothing for, so this is an exception to the roadmap's rule that hosted services are opt-in plugins. The rule's purpose holds: nothing reaches a tunnel service until the user creates a tunnel and picks it. `cloudflared` and `ngrok` are the user's CLIs, one process per open tunnel, never bundled; a missing one is offered through the install plans (ADR 0061's setup).

**A tunnel is a definition and, while open, a process.** The definition (name, provider, who may open it, the services ticked) is kept with the solution's state, on this machine and not in the repository: it holds email addresses. **The active tunnel** is picked in the Start button's drop-down and is **None** again after a restart, as in the classic IDE, so opening a solution never puts it on the internet by itself.

**Who may open it is asked when it's created, with nothing preselected:** the email addresses listed, or anyone with the URL. The second says in the dialog that the app will be open to the internet. The Tunnels window and the drop-down show which one a tunnel is.

**What it exposes:** a web project that is run or debugged; a local port typed in the Tunnels window; compose services and Aspire resources. When several start together, only the ones ticked get a tunnel; the first time, the user is asked, with none ticked.

**When it opens and closes.** It opens before the program starts, because the program is told its URL. It stays up between runs, so a quick tunnel's URL survives `F5`, and ends when it's stopped, the active tunnel changes, the solution closes or the IDE exits. One that ends by itself is reported with the tool's last words; the program keeps running.

**Compose services and Aspire resources (M102b)** get theirs once they run, as their ports are often known only then: a compose service's published ports from the engine's list, an Aspire resource's web endpoint from the AppHost's resource service, a few seconds after the list stops changing. So they aren't told their URLs. Each compose file and each AppHost asks once which services, and the answer is kept with the tunnel. The Aspire dashboard is never offered. Compose Down closes its tunnels. When an AppHost or a single container ends, a tunnel to a port from 32768 up closes: the system hands those out, and the next program to get it would be on the internet. A tunnel whose service comes back on another port is replaced. A project in a container of its own knows its port before it starts, so it is told its URL.

**What the program gets:** `CODALUS_TUNNEL_URL`, and for projects written for the classic IDE `VS_TUNNEL_URL`; for each program started before it, the same names with `_<project>`.

**The browser** opens the public URL. The run's own `BrowserUrl` stays the local one, since the IDE waits for that address to listen (a tunnel answers at once, with an error page, whether the app is up or not); it is replaced only when the page is opened, and only once the name is in DNS (below). Browser debugging keeps the local address.

**cloudflared's command line:** `tunnel --no-autoupdate --config <an empty file> --output json --url <local> [--allowed-mail …]`.
- The empty configuration is deliberate: with the user's own `config.yml`, a quick tunnel would follow its ingress rules. Inherited `TUNNEL_*` variables are removed for the same reason.
- An HTTPS address is preferred when the program has one, since HTTP would be redirected to a port the visitor can't reach. The development certificate isn't one cloudflared trusts, so `--no-tls-verify` is passed, for loopback addresses only.
- The URL and the connection are read from its JSON log.

**A quick tunnel's name reaches DNS after the tunnel is connected** (2026-12-30): 2 to 3 seconds at best, 2 to 14 minutes in [cloudflared#1835](https://github.com/cloudflare/cloudflared/issues/1835), which Cloudflare says it's working on. cloudflared logs "Registered tunnel connection" either way.
- A resolver remembers for a minute that a name doesn't exist (the zone's SOA), so a browser that opens it too early keeps failing after it's there. The page waits up to 12 seconds, then opens at its local address, and a notification says when the public one works. The program itself doesn't wait to start.
- The name is looked up at Cloudflare's resolver over HTTPS, first 4 seconds after the connection and then every 5. The system's resolver isn't asked, as the question itself would make it remember. No other company learns the name: Cloudflare gave it out. When the resolver can't be reached, the tunnel counts as published once connected, as before.

**ngrok's command line (M102c):** `http <local> --log stdout --log-format json --log-level info [--traffic-policy-file <file>]`.
- The user's own configuration is used, as it holds the account's authtoken. The IDE never reads the token or asks for it; without one, the message says which command adds it.
- The policy has ngrok's `oauth` action with Google (ngrok's own application, so the user sets nothing up) and a `deny` for every address that isn't listed. Google because it is the one provider that also covers a company's own domain. An agent that doesn't know the option refuses to start, so a tunnel for listed people never opens to anyone.
- When ngrok refuses to start, it writes its help text around the reason, on another stream, so the lines come in any order. The reason is taken from its JSON log, else from the lines that start with `ERROR:`. ngrok retires old agents on free accounts (ERR_NGROK_121): the message names the copy that ran, as the IDE's search path can lead to another one than the terminal's, and offers `ngrok update`.
- No domain is named: the agent takes the account's own. The free plan has one, so a second service at the same time fails with ngrok's words.
- `TunnelProvider` is what the two have in common: the command line, its file, reading a line of the log, and what an error means. A tunnel of a provider this version doesn't know is left out rather than opened through another.

**Limits by design.** Trusted folders only. AI agents get no tool to create, pick or open a tunnel. A remote window's tunnels are left for later.

## Consequences

- A user with no account can test on a phone in one step, but the URL changes with each new tunnel; a webhook with a fixed URL needs ngrok.
- An app that uses Server-Sent Events doesn't work through a quick tunnel; the user guide says so.
- Both services can change their terms, limits and output. A tool whose output isn't understood fails with its own words, not a wait without end.
- Tests use a stand-in tool. Whether the real tools still behave as recorded is part of the QA pass.
