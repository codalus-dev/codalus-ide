# 0121. Databases through SSH and Kubernetes tunnels

- **Status:** accepted (2026-12-04; [#676](https://github.com/codalus-dev/codalus-ide/issues/676), and the maintainer's answers: both SSH and Kubernetes; ssh with the IDE's askpass for what it asks; a tunnel only on the user's own connections, with Copy to My Connections for the solution's; Kubernetes' resource typed or picked with Browse; after the issue's author answered (the explorer and query editor only, production databases, their own SSH config plus separate keys for some, `kubectl port-forward`; look at JetBrains' IDEs): a key file and a local port as JetBrains' data sources have them, and Reverse Engineer refused on a tunnelled connection)
- **Date:** 2026-12-04
- **Deciders:** maintainer
- **Builds on:** ADR 0037 (the data host and the Database Explorer), ADR 0031 (askpass: nothing stored), ADR 0050 (remote windows use the system OpenSSH)

## Context

The data host connects from this machine straight to the server and port of a connection string. A database that only a bastion host, or only the pods of a cluster, can reach needed a tunnel opened by hand first (`ssh -L`, `kubectl port-forward`), and its local port written into the connection string. DataGrip, DBeaver and VS Code's SQL extensions open SSH tunnels themselves; Kubernetes users port-forward for every database tool.

The constraints:
- **The user's CLIs, one process per operation** (git, docker, netcoredbg): ssh and kubectl are the user's, with their config, keys, agents, kubeconfig and sign-in plugins. The IDE never asks for or stores an SSH password or key, nor a cluster token.
- **Nothing a workspace contains starts a program.** Connections from the solution's files are read each time and never stored (ADR 0037).
- **The data host stays as it is**: it gets a connection string, and doesn't know how the server is reached.

## Options

| Question | Options | Verdict |
|---|---|---|
| Which tunnels | SSH; SSH and Kubernetes; a plugin API for tunnels | **SSH and Kubernetes**, built in. A tunnel provider API for plugins can come later (`TODO(issue)`). |
| Who opens them | The data host; the shell (workbench) | **The workbench's `DataTunnels`**, beside `DataService`: the shell has askpass for ssh, and a tunnel outlives a data host restart (its connections are registered again on the same port). |
| How ssh signs in | `BatchMode=yes` (keys and agent only, as remote windows); the askpass prompts (as SSH attach) | **Askpass**: keys, agent and `~/.ssh/config` first; a passphrase, a password or an unknown host key is asked in an IDE dialog, passed to ssh once, never stored. |
| Knowing the tunnel is ready | Polling the local port; the tool's own line | **The tool's line**: ssh's `Local forwarding listening on 127.0.0.1 port N` (with `-v`, debug lines are dropped from the log), kubectl's `Forwarding from 127.0.0.1:N`. Polling makes ssh open a channel to the database for nothing (PostgreSQL logs each). For an ssh that never prints the line, the port is tried once ssh says it signed in (`Authenticated to`). |
| The local port | The OS's pick (port 0); one below the ephemeral range | ssh: **a free port in 20,000–32,000**, below every OS's ephemeral range (an outgoing connection can take a port picked there before ssh binds it, as `TestPorts` found); ssh is run with `ExitOnForwardFailure=yes`, and a port taken meanwhile is tried again with another one (three tries). kubectl picks its own (`:port`) and says which. |
| Which connections | The user's; also the solution's | **The user's.** A tunnel is part of a connection the user adds. **Copy to My Connections** turns one of the solution's into the user's (its password kept for the session, or in the credential store if they choose). |
| Following JetBrains' data sources | Their SSH configurations (shared, with password, key pair or "OpenSSH config and authentication agent"), local port, keep-alive and host key checking; their Kubernetes port forwarding (cluster, namespace, resource, host and container port) | **What fits the user's own ssh and kubectl**: an optional **key file** (their key pair, without a stored passphrase: askpass asks) and an optional **local port** for both kinds (their "Local port" and "Host port"). Their password and "save passphrase" are left out (nothing stored, ADR 0031), keep-alive is always on, host keys follow the user's `known_hosts` with the dialog for a new one, and their shared SSH configurations are the user's `~/.ssh/config` names. |
| Pointing the connection string | Per provider's builder in the host; keywords in the workbench | **In the workbench** (`DatabaseEndpoints`, a `DbConnectionStringBuilder`): each engine's server keywords are read (SQL Server's `tcp:`, `server,port` and `server\instance,port`; Npgsql's `host:port`; MySQL's aliases), then replaced with `127.0.0.1` and the local port. |

## Decision

- **`DataConnection.Tunnel`**: `DataTunnel(Kind, SshHost, Context, Namespace, Resource, KeyFile, LocalPort)`, kept with the connection in `data-connections.json` (no secret in it).
  - **SSH**: `SshHost` is `user@host:port`, `host` or a `~/.ssh/config` name (`SshTarget.Parse`, which refuses a leading `-`). The connection string's server and port are the database's address as the SSH host sees it: `ssh -N -T -n -v -o ExitOnForwardFailure=yes -o ServerAliveInterval=15 -o ServerAliveCountMax=3 -o ConnectTimeout=30 -o ControlPath=none -L 127.0.0.1:<local>:<server>:<port> [-i <key file> -o IdentitiesOnly=yes] [-p <port>] <destination>`. `ControlPath=none`: through a shared connection the master would listen, not this process. A key file (`~` expanded, as ssh on Windows doesn't) is offered alone, so an agent with many keys doesn't use up the server's tries first; a missing one is named before ssh runs.
  - **Kubernetes**: `kubectl [--context C] [--namespace N] port-forward --address 127.0.0.1 <resource> [<local>]:<port>`; the resource is `svc/…`, `pod/…`, `deployment/…`; the connection string's port is the resource's, its server is ignored. **Browse** lists the namespace's services and pods (`kubectl get services,pods -o json`, TCP ports only).
- **Lifetime**: a connection's tunnel opens when it connects (Test Connection opens one of its own and closes it), is reused while it runs, and ends with its process tree (`ProcessTree.Kill`) on Disconnect, Edit, Remove, a failed connect, and when the IDE exits. One that ends by itself (the network dropped, the pod restarted) disconnects its connection and says why in a notification with the tool's last lines; the next use connects through a new one.
- **A local port**, when the connection has one, is used as it is for both kinds (no free port picked, no retry on another): one that's taken fails with a message that says so. It lets other tools on this machine reach the database while the connection is connected.
- **Reverse Engineer** on a tunnelled connection says why it doesn't start: `dotnet ef` connects by itself, and the tunnel's local port lives only while the connection is connected (the generated code could also keep it).
- **Refused**, with a message: SQLite; SQL Server's named instances without a port (found through the SQL Browser's UDP), LocalDB, named pipes and shared memory; Unix sockets; several hosts.
- **Certificates**: SQL Server's is still checked against the server's own name (`HostNameInCertificate`) unless the connection trusts any or names one.

## Consequences

- A database behind a bastion or in a cluster connects like any other, with the user's own sign-in, and no secret reaches the IDE's files.
- Tunnels belong to the user's connections only: a connection string in the solution's files can't make the IDE start ssh or kubectl.
- `TODO(issue)`: PostgreSQL's and MySQL's `VerifyFull` check the certificate against `127.0.0.1` and fail through a tunnel (neither driver can be told the name to expect); `Require`/`VerifyCA` work. Windows authentication to SQL Server through a tunnel isn't expected to work (Kerberos needs the server's name). A tunnel for the solution's connections without copying them, and a tunnel API for plugins (Azure Bastion, cloud SQL proxies), are later work.
- **Tests**: device-free, on every OS: connection strings read and pointed for each engine, the ssh and kubectl command lines, kubectl's JSON, and tunnels through stand-in `ssh` and `kubectl` scripts that print what the real tools print, with a PostgreSQL and a MySQL connection through the real data host reaching a stand-in database's listener (`DataTunnelTests`); the form (its key file and local port, their checks, Reverse Engineer's refusal), Browse and Copy to My Connections in the shell (`DataShellTests`).
