# 0133. A schema compare of our own, with a script per engine

- **Status:** accepted (2026-12-16; D62 (4) and the M70 plan)
- **Date:** 2026-12-16
- **Deciders:** maintainer
- **Builds on:** [ADR 0037](0037-data-host-and-providers.md) (the data host), [ADR 0038](0038-sql-language-service-and-database-projects.md) (ScriptDom), [ADR 0130](0130-more-database-engines.md) (M70a's engines)

## Context

M70d is M70's last pull request. Schema compare and publish were a gap since M27b because DacFx, which the classic IDE's schema compare uses, is under Microsoft's proprietary terms (D15). D62 settled that we write our own, that a compare across engines is a report only, and that SQLite and DuckDB are tested for real with golden scripts for every engine. The questions left to the plan: what a side can be, how a script is built so that it runs, what runs it, and what happens when it fails halfway.

## Decision

**A side is a connection's database or a SQL Server database project; a project is a source only.** The host reads a database through `data/schema` (tables, columns, keys, indexes, routines) and each engine's definitions of its views and routines. A `.sqlproj` is read with ScriptDom (MIT), already in the host: its build items (an SDK-style project's `*.sql` without `bin`, `obj`, pre- and post-deployment scripts, `None`, `Content` and `Build Remove`; an old-style project's `Build Include`), parse errors as warnings. A project as the target is a report: writing `.sql` files back is a refactoring, not a compare.

**Matching.** Objects by kind group, schema and name, case ignored, each side's default schema matching the other's. Keys by their shape (kind, columns, referenced table and columns, the referenced primary key's columns when a side leaves them out), never by name: engines name keys themselves (SQLite has no names). Indexes by name, leaving out those that back a key. Views and routines by their text, normalized (whitespace, case, SQL Server's `CREATE OR ALTER`), not by meaning.

**A script per engine, in phases.** Each difference carries its statements, each in a phase: drop routines, drop foreign keys, drop keys and indexes, drop tables, tables, keys, indexes, foreign keys, routines. The script is the checked differences' statements in phase order, then in the differences' order (tables by their foreign keys, views by what they mention), a statement two differences need written once. That order runs whatever subset is checked: a foreign key to a dropped key is dropped and added again by both. `SchemaDialect` writes each engine's DDL: SQL Server, PostgreSQL, MySQL/MariaDB, SQLite and DuckDB. The other engines have no comparable DDL and aren't offered.

**Transactions where DDL has them.** SQL Server's script sets `XACT_ABORT`, opens a transaction and checks after each `GO` batch: a failed batch rolls back and sets `NOEXEC`, so the rest compiles but doesn't run. PostgreSQL, SQLite (foreign keys off while it runs, as its `ALTER TABLE` procedure says) and DuckDB run it in one transaction. MySQL commits each DDL statement by itself: the page says so rather than pretending otherwise.

**Rebuilds keep the rows.** SQLite's `ALTER TABLE` adds a nullable or defaulted column and nothing else; DuckDB can't change a column a key or an index uses. For those the script creates `__codalus_new_<table>`, copies the columns both sides have, drops the old table, renames the new one and creates its indexes again (and, on SQLite, the views that mention it).

**Nothing runs by itself.** **Generate Script** opens the script in a query editor connected to the target; the user reads it, changes it and runs it with Execute. A tool that changes a database's schema should show what it will do first, as `data/commitPreview` does for data. The host, after any failed run, rolls back a PostgreSQL or DuckDB transaction the failure aborted and a SQLite transaction the run began, so the editor's session isn't stuck.

**Across engines, a report** (D62 (4)): tables, columns compared by type family (text, integer, decimal, float, date and time, binary, boolean, uuid, JSON) and nullability, and keys; no definitions, no script.

**Tests**: SQLite and DuckDB round trips (compare, run the script, compare again: no differences, rows kept), a failed script leaving no transaction, golden scripts for the five engines (`CODALUS_UPDATE_SCHEMA_SCRIPTS=1`), chosen subsets, keys matched by shape, a project read and its exclusions; SQL Server (a project and two databases, a forced failure rolled back), PostgreSQL and MySQL on their images in `SchemaCompareContainerTests`; the shell's page end to end on two SQLite databases.

## Consequences

- Not compared: schemas themselves, sequences, triggers, check constraints, foreign keys' actions, permissions, column order. A SQL Server identity change needs a rebuild by hand (the script says so). PostgreSQL's overloads of one name are one difference.
- Views that depend on a changed table are recreated on SQLite only; elsewhere a column change a view depends on fails and rolls back.
- DuckDB can't drop a table another table's foreign key references, even in the same transaction.
- Publishing a `.dacpac` stays a gap (D15).
- A provider API (D62 (2)) needs a dialect per provider to take part.
