# 0132. Cloud sign-in per connection, Cosmos DB and DynamoDB, and the clouds' databases in the explorer

- **Status:** accepted (2026-12-15; D62 and the M70c questions, the maintainer's answers)
- **Date:** 2026-12-15
- **Deciders:** maintainer
- **Builds on:** [ADR 0037](0037-data-host-and-providers.md) (the data host), [ADR 0130](0130-more-database-engines.md) (M70a's engines, the commit preview), [ADR 0131](0131-mongodb-and-redis.md) (documents beside their JSON)

## Context

M70c is M70's third pull request (D62). Cloud databases are often reached with a cloud identity rather than a password: Entra ID for Azure SQL, Azure Database for PostgreSQL and MySQL and Cosmos DB; AWS IAM for RDS, Aurora, Redshift and DynamoDB. D62 settled that the vendors' SDKs do the sign-in, reusing the accounts the user's `az` and `aws` CLIs signed in, and that secrets stay out of files. The questions: how a connection says how it signs in, which engines get it, what Cosmos DB and DynamoDB look like in the explorer and the editor, and whether the explorer lists what an account reaches.

## Decision

**Each connection picks its sign-in method** (the maintainer's choice). The connection form's **Authentication** box offers what the engine accepts: a password (or an account key, or access keys), the Azure CLI's account, Entra ID in the browser, the environment's Azure identity (a service principal's variables, a workload identity, a managed identity), an AWS CLI profile (keys, SSO, an assumed role), or the environment's AWS credentials. The method travels as `DataSignIn` on `data/connect` and `data/test` and is stored with the connection, never a secret. The host uses that method alone, not a chain that tries others, so a connection never signs in as an account the user didn't pick, and an error names the method (`CloudSignInException`).

**Every engine that has a cloud sign-in gets it** (the maintainer's choice). Entra ID: SQL Server (the token as SqlClient's `AccessToken`; SqlClient's own Entra ID modes need another package and choose the account themselves), PostgreSQL and MySQL (the token as the password, for Azure's scope), Cosmos DB (Azure.Identity's credential to the SDK). AWS: RDS and Aurora PostgreSQL and MySQL (an RDS token as the password, MySQL forced to TLS), Redshift (`GetClusterCredentialsWithIAM` or Serverless's `GetCredentials`, by the endpoint's cluster or workgroup and region), DynamoDB (the credentials to the SDK). Snowflake's browser sign-in is its connector's own `externalbrowser`.

**Tokens are fetched before each connection and kept in the host's memory only.** An Entra ID token is reused until five minutes before it expires; an RDS token is made for each physical connection; Redshift's temporary credentials are reused until five minutes before they expire, with one data source per connection whose password a provider gives when a connection opens (a source per password would never be let go). Nothing is written: a restarted host signs in again.

**Cosmos DB is its NoSQL API** (the maintainer's choice). Databases hold containers, whose columns are the fields of their first documents and whose key is `id` with the partition key's fields; pages are Cosmos SQL queries, the filter a condition on `c`; documents show in M70b's grid and JSON pane. Edits are item operations by id and partition key (a cell a patch keeping the field's JSON kind, the pane a replace, a new document a create), shown first and applied one by one: Cosmos DB has no transaction across partitions. The query editor takes Cosmos SQL, the container named by its `FROM`, and the preview's item operations; the request charge is a message, and a plan is the query run with index metrics. The SDK's native query planner (`ServiceInterop.dll`, `libQueryPlanInterop.so`) is closed, so it is excluded from the package (`ExcludeAssets="native"`, checked by a test) and the SDK asks the gateway for query plans; Cosmos DB for MongoDB and for Cassandra connect through those engines.

**DynamoDB's editor takes PartiQL** (the maintainer's choice). A connection is a region; its tables show their key, the attributes of their first items and their secondary indexes. A page is a `SELECT` through `ExecuteStatement`, read from the start (DynamoDB has no offset), with the consumed capacity as a message; a statement without an equality on the partition key of the table or the index it names gets a warning before it runs, as it reads the whole table. Edits are PartiQL `INSERT`, `UPDATE … SET … REMOVE` and `DELETE` by the item's key, with values written as literals of the stored type (a set stays a set), shown first and applied one by one: they are what DynamoDB's PutItem, UpdateItem and DeleteItem do, in the text the editor also takes. DynamoDB has no plans.

**The explorer lists what the user's accounts reach** (the maintainer's choice). An **Azure** node when the Azure CLI is set up here, an **AWS** node with a child per AWS CLI profile and the environment's credentials; `data/cloudDiscover` lists, only reading, each subscription's SQL databases, PostgreSQL and MySQL flexible servers and Cosmos DB accounts (Resource Manager), and every enabled region's RDS and Aurora databases, Redshift clusters and workgroups and DynamoDB (`ec2:DescribeRegions`, then each region's describe calls, eight regions at a time; the maintainer's choice of every region). Each is a session connection signed in with the same account; one that can't be (no IAM database authentication) says so and is copied to My Connections to get a password. What an account may not list is a line under its node, the rest still listed.

**Tests**: `CloudSignInTests` with stand-in credentials (tokens as passwords, refresh, SQL Server's access token, RDS tokens, Redshift's endpoints and data sources, errors), `CloudDiscoveryTests` against stand-ins of Resource Manager and the AWS APIs (`MockHttpServer`), `CloudEngineContainerTests` against Cosmos DB's Linux emulator and DynamoDB Local, and `CloudDataShellTests` for the form and the explorer's nodes. Real Azure and AWS accounts are checked by hand at the checkpoint (D62).

## Consequences

- The data host carries Azure.Identity, the Cosmos DB SDK and the AWS SDK's core, DynamoDB, EC2, RDS, Redshift, Redshift Serverless, STS and SSO packages, all managed and shipped as IL.
- Entra ID's scopes and the Azure node's host names are Azure's public cloud's; sovereign clouds connect with passwords or keys.
- A DynamoDB page past the first reads the items before it again; a whole-table statement warns, it doesn't ask.
- A cloud sign-in doesn't go through a tunnel: the token is for the server's own name.
- The provider API (D62 (2)) now has a fourth shape to fit: a connection's identity apart from its address.
