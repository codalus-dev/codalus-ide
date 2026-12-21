# 0143. Kubernetes tooling

- **Status:** accepted (2026-12-21; the maintainer's answers, D72: the cluster explorer, manifest editing and debugging in a pod, in three pull requests; attaching in the pod; deploying stays the user's; bundled and cluster schemas; Helm and Kustomize rendered and checked; full changes with guards; agents read, and their changes are approved)
- **Date:** 2026-12-21
- **Deciders:** maintainer
- **Builds on:** ADR 0042 (containers: the user's CLI, one process per operation), ADR 0052 (remote targets and attach), ADR 0079 (external agents and the IDE's tools), ADR 0121 (database connections into a cluster through `kubectl port-forward`)

## Context

The roadmap's Unscheduled candidate "Kubernetes tooling: manifests, cluster explorer, debugging in a pod" was the maintainer's pick of 2026-12-21. Codalus runs and debugs containers on this machine (M17, M63) and reaches databases in a cluster through `kubectl port-forward` (1.4, ADR 0121), but it shows nothing of a cluster itself: a .NET developer whose app runs in Kubernetes switches to a terminal, a dashboard or another tool to see why a pod restarts, read its log or change a replica count.

The tools developers use for this (the classic IDE's former Kubernetes Tools, the editors' Kubernetes extensions, Lens, k9s) all drive the user's `kubectl` and kubeconfig, never a Kubernetes client library with credentials of its own: the kubeconfig's exec plugins (`kubelogin`, `aws eks get-token`, `gke-gcloud-auth-plugin`) sign the user in, and only `kubectl` runs them as the cluster expects.

A cluster is shared and often production. A change to it can't be undone by the IDE, and an AI agent that can delete a deployment is a risk the IDE's other tools don't carry.

## Decision

**kubectl is the user's** (as git and docker are, the architecture rules). Every operation is one `kubectl` process with `-o json`, its arguments in an argument list, cancellable (the tree ended with `ProcessTree.Kill`). The setting `kubernetes.kubectl` names it (with arguments, as `containers.engine` does; empty: `kubectl` on the search path). The IDE reads `kubectl config view -o json` for the contexts, and **every command names its context and namespace** (`--context`, `--namespace`): the window's context is its own, and kubectl's current context is never switched. The IDE never stores a credential: kubectl signs in with its own.

**The Kubernetes window (M79a)** is a tool window on the View menu (Other Windows is full) with a context and a namespace box (and *All namespaces*), the resource kinds by category (Workloads, Network, Config, Storage, Cluster, and the cluster's custom resources from its CRDs), the kind's resources with a health dot and an age, and the selected one's *Describe* (`kubectl describe`), *YAML* (the object without `managedFields` and the last-applied annotation, written by the IDE's own YAML writer from the JSON) and *Logs* (a pod's, followed, per container, with the previous run's). A namespace list the user may not read falls back to the context's own namespace. A context that doesn't answer says why (kubectl's own words).

**Changes, with guards** (D72's question 6). *Edit YAML* opens a resource's YAML in the editor; *Apply to Cluster* (the editor's context menu, and the window's toolbar) sends a manifest to the context and namespace it came from (or the window's): first `kubectl apply --dry-run=server -o json`, whose result is the cluster's own (defaults, admission webhooks, validation), compared with the live objects in a diff document; then a confirmation listing what is created and changed; then the apply. *Delete*, *Scale*, *Restart* (`rollout restart`) and *Cordon* ask first, a delete and a scale to zero with D38's danger dialog (Cancel the default). A context the user marks as **production** (`kubernetes.productionContexts`, a user setting; the toolbar's shield toggles it) shows a red banner, and every change to it asks for the context's name to be typed: the action stays off until it matches. Secrets' values are never shown (`(redacted)`), and a secret doesn't open in the editor, which would write its values to disk.

**Port forwards and shells.** *Forward a Port* runs `kubectl port-forward` for a pod, a service or a workload (its pods' port, read from the template) on the same local port when it's above 1024 and free (else one kubectl picks), listed in the window with *Open in Browser* and *Stop*; a forward that ends says why, and all end with the IDE. *Open Shell* runs `kubectl exec -it … -- sh -c "command -v bash … || exec sh"` in the terminal.

**Agents** (D72's question 7). The IDE's tools gain `kubernetes_contexts`, `kubernetes_list`, `kubernetes_describe`, `kubernetes_get` (a secret's values redacted) and `kubernetes_logs`, which read without asking, and `kubernetes_apply`, `kubernetes_delete`, `kubernetes_scale` and `kubernetes_restart`, a new kind of tool (`ClusterChange`) that **asks every time, whatever `ai.agent.ideActions` says**, with what it changes (an apply's dry run, line by line). "Allow for This Chat" covers one context's changes for the rest of the chat; "Always Allow in This Workspace" isn't offered. A production context asks every time, for its name, with no chat grant. The headless IDE (`codalus mcp --folder`) refuses them: nobody can approve.

**Manifests (M79b).** One recent Kubernetes version's JSON schemas are bundled (Apache-2.0); a connected context adds its own (`kubectl get --raw /openapi/v3`) and its CRDs', so a manifest is checked and completed against the cluster it goes to. Helm templates and Kustomize overlays aren't schema-checked as written: *Render* (`helm template`, `kubectl kustomize`) opens the rendered manifests, checked, with each error linked back to its template; `values.yaml` is checked against the chart's `values.schema.json`, and `Chart.yaml` and `kustomization.yaml` have schemas.

**Debugging in a pod (M79c).** *Attach to Process* lists a pod's .NET processes and attaches in the pod: the Codalus debugger is copied into the container (`kubectl cp`), or, for an image without a shell (distroless), runs in an ephemeral debug container that shares the pod's process namespace (`kubectl debug --target`), and is driven over `kubectl exec`. Deploying stays the user's (Helm, Skaffold, their CI, or an Apply from the window): the IDE doesn't build images or roll out on F5 (D72's question 3).

## Consequences

- No Kubernetes client library and no credentials in the IDE: any cluster kubectl reaches (managed, local, behind a VPN, signed in by an exec plugin) works, and nothing else does.
- Every list is a process (a second or so on a remote cluster): the window lists on demand and on Refresh, not by watching. A watch (`--watch -o json`) is a 1.x improvement if lists prove too slow.
- The diff is the cluster's dry run, not a client-side merge: it needs a reachable cluster and the right to apply, and it shows what the server would really store.
- The production guard is a setting of the user's, not a property of the cluster: a context nobody marked is asked about as any other. The red banner and the typed name are the classic "type the name to delete" pattern, chosen over a second dialog that a habit clicks through.
- Tests drive a stand-in kubectl (`tests/Codalus.Kubectl.Fake`) over a cluster in a JSON file: no test reaches a real cluster.
