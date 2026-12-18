# Codalus.Testing.Avalonia

Pictures of failed Avalonia.Headless tests. Add the package to an xUnit v3 test project that uses
[Avalonia.Headless.XUnit](https://docs.avaloniaui.net/docs/concepts/headless/headless-xunit): when a test fails, a PNG
picture of each window it left open is attached to its result. Codalus IDE's Test Explorer shows them in the test's
details; `dotnet test` saves them with the results (xUnit v3's test attachments).

The session must render for real, with Skia, for there to be a frame to take:

```csharp
[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

public class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
```

The package applies `[PicturesOfFailedTests]` to the whole test assembly. To choose the tests instead, set
`<CodalusPicturesOfFailedTests>false</CodalusPicturesOfFailedTests>` in the project and put the attribute on a class or
a method.

MIT license. Part of [Codalus IDE](https://github.com/codalus-dev/codalus-ide).
