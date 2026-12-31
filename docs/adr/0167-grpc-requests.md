# 0167. gRPC requests in .http files

- **Status:** accepted (D76: built as recommended, open to the maintainer's word on the format)
- **Date:** 2026-12-31
- **Deciders:** maintainer
- **Builds on:** `.http` files and the Endpoints Explorer (M15), the protobuf reader of ADR 0166

## Context

A `.http` file calls a REST endpoint from the editor. A gRPC service could only be called from another tool, which has to be given the `.proto` files or reflection, the metadata and the environment's variables again.

## Decision

**A request line of its own in `.http` files:** `GRPC https://host:port/package.Service/Method`. Headers are metadata, the body is protobuf's JSON, and variables, environments and named requests work as they do for HTTP. The line is what the call's URL is anyway, so there is nothing else to learn, and one file can hold a service's REST and gRPC requests. Tools that don't know `GRPC` see a method they don't support.

- **Several messages** are several JSON values, one after the other. They're sent in order, and then the request ends. Several answers are a JSON array.
- **`grpc-timeout`** is the deadline, written as gRPC writes it (`5S`, `500m`), and enforced by the IDE too.
- **A call can be stopped.** What it received stays.

**The message's shape comes from the solution's `.proto` files first, then from the server's reflection** (`v1`, then `v1alpha`). The files are what the user is editing, and work before the server runs. They're the projects' `Protobuf` items, compiled by the `protoc` of the project's own `Grpc.Tools` package, so nothing is downloaded and the files mean what they mean in the build.

**The client is ours, on `HttpClient`, in the shell's process.** The roadmap had `Grpc.Net.Client` and Google.Protobuf in a host, because their descriptors rely on reflection, which Native AOT trims. What a request needs is small: descriptors read as data, a message written from JSON and read back to it, five-byte frames, gzip, and trailers. Without generated code there is no reflection, so no host, no process to start and no package. The tests compare each kind of field with Google's own JSON of the same message.

**The Endpoints Explorer lists gRPC methods** from the code: the services given to `MapGrpcService<T>`, with the names the generated base class holds. **Generate Request** writes the whole message with each field at its default.

## Consequences

- A project that gets its `.proto` files from somewhere other than `Protobuf` items, or that hasn't restored `Grpc.Tools`, is called through reflection.
- Messages can't be typed into an open stream: a client stream's messages are all in the request.
- Protobuf groups (proto2's old nested syntax) can't be written or read.
- gRPC-Web isn't supported.
- The answers' JSON shows only the fields that are set, as protobuf's JSON does.

## Alternatives

- **A `.grpc` file format of our own**: a second place for hosts, environments and variables, for one line's difference.
- **A form window**: easy for a first call, but nothing to keep in source control or to repeat.
- **grpcurl as the user's tool**: one more thing to install, with no completion.
