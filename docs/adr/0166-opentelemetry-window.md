# 0166. The OpenTelemetry window

- **Status:** accepted (D73: all three signals; runs started with the window open, and set-up offered with a preview, are the maintainer's choices; the limits are its defaults)
- **Date:** 2026-12-31
- **Deciders:** maintainer
- **Builds on:** ADR 0137 (the Requests window), ADR 0092 (the IDE's tools for agents)

## Context

An app's traces, structured logs and metrics are seen in Aspire's dashboard, and only for an Aspire app host. For any other app, a developer runs a collector and a viewer in containers. The Requests window (ADR 0137) shows a web app's requests and database commands, but not its logs, its own spans and metrics, or a call across services.

## Decision

**A receiver of our own, in the diagnostics host.** `codalus-diaghost` listens on a free port of the loopback address and takes OTLP over gRPC and over HTTP with protobuf, on the same port: a connection's first bytes say which. It reads the protobuf itself. The messages are few and their numbers are fixed by OTLP's stability rules, so generated code and its packages would add more than they save. Unknown fields are skipped, so a newer exporter works.

**It runs while the window is open.** Nothing listens, and no app is told anything, unless the user asks to see telemetry. Closing the window ends the receiver, and what it received is gone. A layout that brings the window back starts it, too.

**An app gets the address through the variables every OpenTelemetry SDK reads.** A run or debug session started while the window is open gets `OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_SERVICE_NAME` (the project's name) and send intervals of a second, instead of five seconds for spans and logs and a minute for metrics. So an app that exports already needs no change. What its launch profile or the environment sets stays: an app with an address of its own keeps it, and the window says so. An Aspire app host isn't touched, as it gives its apps its dashboard's address.

**The window says why nothing arrives, and offers what helps.** The variables are read when an app starts, so an app that was running already is offered a restart. An app without OpenTelemetry is offered *Set Up OpenTelemetry*: five packages (four for an app that isn't a web app), and the lines after the statement that creates its builder. Both are shown before anything is changed. The lines export only when the address is set, so the app sends nothing when it runs elsewhere. Without a known builder, nothing is changed and the user is told.

**The latest 10,000 spans and 10,000 logs, within 200 MB together.** The oldest trace goes whole, and the window says how many items were left out. A metric keeps its last 600 points, and there are at most 2,000 series.

**From telemetry to code.** Go to Source uses, in this order: an exception's stack trace, the `code.*` attributes, the route of a request (the Endpoints Explorer's list), and a log's category, which is a class.

**A tool for agents**, `app_telemetry`, reads the same lists. It opens the window, so the user sees that something listens.

## Consequences

- Telemetry stays on the machine. It reaches a model only through an agent's tool call, under the gates of every tool.
- Any process on the machine can send to the port while the window is open. It can add rows, and it can't read any.
- Apps that the IDE didn't start aren't seen, unless they are given the address by hand.
- Containers and remote machines don't reach the loopback address, so their apps aren't seen.
- OTLP over HTTP with JSON isn't taken; .NET's exporter doesn't send it.

## Alternatives

- **Aspire's standalone dashboard**, embedded or started in a container: a second UI with its own look, no way to the code, and a container engine or another download.
- **The runtime's diagnostic port**, as the Requests window: it reads one process at a time, so it doesn't follow a trace into another service.
- **Always giving apps the address**: they would spend time on exports that nobody reads, to a port that may be closed.
