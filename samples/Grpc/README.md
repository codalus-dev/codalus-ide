# gRPC fixture (M83)

`Catalog` is a gRPC service with each kind of call: `GetProduct` (one answer, `NOT_FOUND` for an unknown id, a header and a trailer), `ListProducts` (a stream of answers), `AddProducts` (a stream of requests), `PriceProducts` (both) and `Wait` (never ends, for deadlines). Answers are compressed. It offers server reflection, unless it's started with `--reflection false`.

`Samples` answers with Google's own JSON mapping of a message with every kind of field, for the tests to compare with.

It prints `Catalog <pid> started <url>` once it listens, and runs until stopped.
