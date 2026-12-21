# Kubernetes

Codalus IDE shows your Kubernetes clusters, reads a pod's log, opens a shell in it, forwards its ports and applies your manifests, with **your own `kubectl`** and kubeconfig. The IDE never signs in to a cluster or stores a credential: `kubectl` signs in as it always does (including exec plugins such as `kubelogin`, `aws eks get-token` and `gke-gcloud-auth-plugin`).

## Setting up

- Install `kubectl` and make sure it is on your `PATH`, or set **Kubernetes → kubectl** (`kubernetes.kubectl`) to its path or a command line such as `wsl -d Ubuntu --exec kubectl`.
- Add your clusters to your kubeconfig as you usually do: `az aks get-credentials`, `aws eks update-kubeconfig`, `gcloud container clusters get-credentials`, or a local cluster (kind, minikube, Docker Desktop, k3d). `KUBECONFIG` is honored, as `kubectl` honors it.

## The Kubernetes window

**View → Kubernetes** (or *Kubernetes* in the Command Palette). The window has:

- **Context** and **Namespace** boxes. The context starts as `kubectl`'s current one; picking another changes only the window's: every command the IDE runs names its context and namespace (`--context`, `--namespace`), and `kubectl`'s own current context is never switched. **All namespaces** lists every namespace's resources, each with its namespace. When you may not list a cluster's namespaces, the window shows the context's own namespace.
- **The resource kinds**, by category: Workloads (deployments, stateful sets, daemon sets, replica sets, jobs, cron jobs, pods), Network (services, ingresses, network policies), Config (config maps, secrets, service accounts), Storage, Cluster (nodes, namespaces, events), and **Custom Resources**, read from the cluster's CRDs.
- **The resources** of the kind, with a dot for their health (green running, amber pending, red failing), what is wrong in a few words (`CrashLoopBackOff · 0/1`, `2/2 ready`, `ClusterIP 10.96.12.40`, `Ready, SchedulingDisabled`) and their age. Type in the filter box to narrow the list by name; `Down` moves to the list and `Escape` clears the filter.
- **The selected resource**: **Describe** (`kubectl describe`, with its events), **YAML** (the object as the cluster has it, without `managedFields` and the last-applied annotation) and **Logs** (a pod's last 500 lines, then each new line as it comes; pick the container of a pod that has several, and tick **Previous run** for the log from before its last restart).

A secret's values are never shown: the YAML says `(redacted)`. **Refresh** reads the kubeconfig and the list again. A context that doesn't answer says why, in `kubectl`'s words (for example `Unable to connect to the server: dial tcp …: i/o timeout`).

## Changing a cluster

Every change asks first. The toolbar and the resource's context menu have:

| Action | What it does |
|---|---|
| **Edit YAML** (`Enter` or a double-click) | Opens the resource's YAML in the editor. Change it, then **Apply to Cluster** sends it back to the context and namespace it came from. Secrets don't open in the editor, as their values would be written to disk: use `kubectl edit secret` in the terminal. |
| **Scale…** | Asks for the number of replicas of a deployment, stateful set or replica set. Scaling to 0 asks as a delete does. |
| **Restart** | `kubectl rollout restart` of a deployment, stateful set or daemon set: its pods are replaced one by one. |
| **Cordon or Uncordon** | Stops (or starts again) scheduling pods on a node. |
| **Delete** (`Delete`) | Deletes the resource. The dialog's default button is **Cancel**. |
| **Open Shell** | Opens a terminal in the selected pod's container (`kubectl exec -it`), with `bash` when the image has it, else `sh`. |
| **Forward a Port…** | Forwards a port of a pod, a service, a deployment or a stateful set (the port its pods listen on) to this machine. |
| **Copy Name** | Copies the resource's name. |

### Apply to Cluster

Right-click a `.yaml` file in the editor → **Apply to Cluster** (also on the window's toolbar and in the Command Palette). A manifest you opened with **Edit YAML** goes to its own context and namespace; any other goes to the window's.

1. The cluster checks the manifest first, without changing anything (`kubectl apply --dry-run=server`): its defaults, admission webhooks and validation all run. A manifest the cluster refuses says why, and nothing changes.
2. A diff opens, of what the cluster has now and what it would have after the apply.
3. A dialog names the object that is created or changed (several are listed). **Apply** applies it; the window lists the kind again.

When the cluster already has what the manifest says, the status bar says so and nothing is asked.

### Production contexts

Click the shield on the toolbar to mark the window's context as **production**. It is kept in your user settings (**Kubernetes → Production Contexts**, `kubernetes.productionContexts`), never in a repository. For a production context:

- a red banner across the window says so;
- every change (apply, delete, scale, restart, cordon, from the window or from an AI agent) asks you to **type the context's name**: the action's button stays off until the name is right, so `Enter` alone can't change production.

Click the shield again to unmark it.

## Port forwards

**Forward a Port…** asks for the port to reach (the resource's first port, or its pods'). The forward uses the same port on this machine when it is above 1024 and free, else a free one, and is listed at the top of the window (`localhost:8080 → services/web:80 (shop)`) with **Open in Browser** and **Stop Forwarding**. A forward that ends by itself (the pod was replaced, the connection was lost) says why in a notification. Every forward ends with the IDE.

A database in a cluster connects from the [Database Explorer](data.md#through-an-ssh-host-or-a-kubernetes-cluster) through its own port forward.

## AI agents

[AI agents](ai.md#the-ides-tools) get the IDE's Kubernetes tools:

- **Reading**, without asking: `kubernetes_contexts` (with which are production), `kubernetes_list`, `kubernetes_describe`, `kubernetes_get` (a resource's YAML; a secret's values redacted) and `kubernetes_logs`. Everything a tool returns goes through the same redaction as the IDE's other tools.
- **Changing**: `kubernetes_apply` (a manifest, or a file of the workspace), `kubernetes_delete`, `kubernetes_scale` and `kubernetes_restart` **ask you every time, whatever Agent IDE Actions (`ai.agent.ideActions`) says**. The dialog shows what changes (an apply's dry run, line by line), with **Allow**, **Allow for This Chat** (that context's changes, until **New Chat**) and **Reject**, the default. **Always Allow in This Workspace** isn't offered. A production context asks every time, for its name, with no **Allow for This Chat**.
- `codalus mcp --folder`, which has nobody to ask, refuses every change to a cluster.

## Settings

| Setting | Default | What it does |
|---|---|---|
| `kubernetes.kubectl` | empty (`kubectl` on the `PATH`) | The `kubectl` the IDE runs, with its arguments if it needs any |
| `kubernetes.productionContexts` | `[]` | Contexts marked as production: a red banner, and every change asks for the context's name |

## Not available yet

- Manifests aren't checked or completed against Kubernetes' schemas yet, and Helm charts and Kustomize overlays aren't rendered: that is [M79b](https://github.com/codalus-dev/codalus-ide/blob/develop/docs/roadmap.md#m79--kubernetes-tooling).
- Debugging a .NET process in a pod is [M79c](https://github.com/codalus-dev/codalus-ide/blob/develop/docs/roadmap.md#m79--kubernetes-tooling); until then, debug the app in a container on this machine ([Containers](containers.md)).
- The window lists on demand and on **Refresh**; it doesn't watch the cluster for changes.
- Deploying (building images and rolling them out on F5) stays with your own tools: Helm, Skaffold, your CI, or **Apply to Cluster**.
