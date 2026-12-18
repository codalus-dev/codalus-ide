# HeadlessTests

An Avalonia.Headless.XUnit test project (xUnit v3, Microsoft.Testing.Platform) that references
`Codalus.Testing.Avalonia` (M74b). `Shows_the_total` fails on purpose, with its window open: the package attaches the
window's picture to its result, and the Test Explorer shows it in the test's details. `Shows_the_title` passes.

The package comes from `feed/`, which the tests fill (`dotnet pack src/Codalus.Testing.Avalonia`) with a version of
their own, set as `CodalusTestingAvaloniaVersion`; the rest restores from nuget.org.
