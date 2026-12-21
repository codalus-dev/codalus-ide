using System.Reflection;
using Codalus.LanguageServices.Client;
using Codalus.LanguageServices.Protocol;
using Codalus.Rpc;
using Codalus.Workbench.Languages;
using Codalus.Workbench.Projects;

namespace Codalus.Workbench.Tests;

/// <summary>The markup language server (ADR 0016) through the workbench: JSON, MSBuild, XML, YAML and .editorconfig.</summary>
public sealed class MarkupHostTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "codalus-markup-" + Guid.NewGuid().ToString("N"));
    private readonly LanguageRegistry _languages = new();
    private readonly LanguageServiceRegistry _servers = new();
    private readonly SolutionService _solutions = new(() => null);
    private LanguageService _service = null!;
    private int _version;

    private static string Metadata(string key) =>
        typeof(MarkupHostTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    private static string HostPath => Path.Combine(Metadata("CodalusRepoRoot"), "src", "Codalus.Markup.Host", "bin", Metadata("CodalusConfiguration"), Codalus.Tests.RepoBuild.TargetFramework, "codalus-markuphost.dll");

    private static CancellationToken Timeout() =>
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken, new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token).Token;

    public ValueTask InitializeAsync()
    {
        Assert.True(File.Exists(HostPath), $"Markup host not built: {HostPath}");
        Directory.CreateDirectory(_root);
        foreach (var (id, extensions, names) in new (string, string[], string[])[]
        {
            ("json", [".json"], []), ("jsonc", [".jsonc"], ["launchSettings.json"]), ("xml", [".xml", ".book", ".config"], []), ("msbuild", [".csproj", ".props"], []),
            ("yaml", [".yml", ".yaml"], []), ("editorconfig", [], [".editorconfig"]),
        })
        {
            _languages.Register(new LanguageDefinition(id, id) { Extensions = extensions, FileNames = names });
        }

        _servers.Register(new LanguageServiceDescriptor("markup", "Markup", [], null, () => ProcessLaunchInfo.FromPath(HostPath))
        {
            Languages = MarkupHostLaunch.Languages,
            InitializationOptions = System.Text.Json.JsonElement.Parse("""{ "schemaDownload": false }"""),
        });
        _service = new LanguageService(_servers, _solutions, languages: _languages)
        {
            PropertyEvaluator = (project, name, _) => Task.FromResult<(string?, string?)?>(name == "TargetFramework" ? ("net10.0", "set in App.csproj:3") : null),
        };
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private async Task<(string Path, string Uri, LanguageHostClient Client)> OpenAsync(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text, TestContext.Current.CancellationToken);
        var language = _service.LanguageIdOf(path)!;
        var version = ++_version;
        Assert.True(await _service.OpenAsync(new LanguageDocument(path, language, () => (text, version))), language);
        return (path, DocumentUris.FromPath(path), (await _service.ClientAsync(language))!);
    }

    private async Task<IReadOnlyList<Diagnostic>> DiagnosticsAsync(string path, Func<IReadOnlyList<Diagnostic>, bool> until, CancellationToken ct)
    {
        while (!until(_service.Diagnostics.For(path)))
        {
            await Task.Delay(20, ct);
        }

        return _service.Diagnostics.For(path);
    }

    private static Position At(string text, string marker)
    {
        var offset = text.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var line = text[..offset].Count(c => c == '\n');
        return new Position(line, offset - (text.LastIndexOf('\n', Math.Max(0, offset - 1)) + 1));
    }

    [Fact]
    public async Task Json_files_get_syntax_errors_schema_validation_completion_and_hover()
    {
        var ct = Timeout();

        // A syntax error, positioned.
        var (broken, _, _) = await OpenAsync("broken.json", "{\n  \"a\": 1,,\n}\n");
        var syntax = Assert.Single(await DiagnosticsAsync(broken, d => d.Count > 0, ct));
        Assert.Equal("json.syntax", syntax.Code);
        Assert.Equal(1, syntax.Range.Start.Line);

        // global.json: the bundled schema validates, completes and describes.
        var text = "{\n  \"sdk\": {\n    \n    \"rollForward\": \"sideways\"\n  }\n}\n";
        var (global, uri, client) = await OpenAsync("global.json", text);
        var problem = Assert.Single(await DiagnosticsAsync(global, d => d.Count > 0, ct));
        Assert.Equal("json.schema", problem.Code);
        Assert.Contains("latestFeature", problem.Message, StringComparison.Ordinal);

        var keys = await client.CompletionAsync(uri, new Position(2, 4), null, ct);
        Assert.Contains(keys.Items, i => i.Label == "version");
        Assert.Contains(keys.Items, i => i.Label == "allowPrerelease");
        Assert.DoesNotContain(keys.Items, i => i.Label == "rollForward"); // already there
        var values = await client.CompletionAsync(uri, At(text, "\"rollForward\": \""), null, ct);
        Assert.Contains(values.Items, i => i.Label == "latestMinor");

        var hover = await client.HoverAsync(uri, At(text, "\"rollFor"), ct);
        Assert.Contains("roll forward", hover!.Contents.Value, StringComparison.Ordinal);

        // appsettings.Development.json: log levels.
        var settings = "{\n  \"Logging\": { \"LogLevel\": { \"Default\": \"\" } }\n}\n";
        var (_, settingsUri, _) = await OpenAsync("appsettings.Development.json", settings);
        var levels = await client.CompletionAsync(settingsUri, At(settings, "\"Default\": \""), null, ct);
        Assert.Contains(levels.Items, i => i.Label == "Warning");

        // A $schema next to the file.
        await File.WriteAllTextAsync(Path.Combine(_root, "my.schema.json"), """{ "type": "object", "properties": { "port": { "type": "integer", "maximum": 65535 } } }""", ct);
        var (custom, _, _) = await OpenAsync("custom.json", "{ \"$schema\": \"my.schema.json\", \"port\": 70000 }");
        Assert.Contains((await DiagnosticsAsync(custom, d => d.Count > 0, ct)), d => d.Message.Contains("65535", StringComparison.Ordinal));

        // Alternatives: none reported when one fits, else the closest one's problems (the fewest, the first of a tie).
        await File.WriteAllTextAsync(Path.Combine(_root, "alternatives.schema.json"), """
            { "type": "object", "properties": {
              "mode": { "oneOf": [ { "enum": ["a", "b"] }, { "type": "object", "required": ["x", "y"] }, { "type": "object", "required": ["z"] } ] },
              "nested": { "anyOf": [ { "oneOf": [ { "type": "string" }, { "type": "boolean" } ] }, { "type": "integer" } ] } } }
            """, ct);
        var (fits, _, _) = await OpenAsync("fits.json", "{ \"$schema\": \"alternatives.schema.json\", \"mode\": { \"z\": 1 }, \"nested\": true }");
        var (closest, _, _) = await OpenAsync("closest.json", "{ \"$schema\": \"alternatives.schema.json\", \"mode\": { \"x\": 1 }, \"nested\": [1] }");
        var problems = await DiagnosticsAsync(closest, d => d.Count > 1, ct);
        Assert.Contains(problems, d => d.Message.Contains('y', StringComparison.Ordinal) && !d.Message.Contains('z', StringComparison.Ordinal));
        Assert.DoesNotContain(problems, d => d.Message.Contains("\"z\"", StringComparison.Ordinal));
        Assert.Empty(_service.Diagnostics.For(fits));
    }

    [Fact]
    public async Task Msbuild_files_complete_elements_and_values_and_hover_shows_the_evaluated_value()
    {
        var ct = Timeout();
        var text = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <OutputType>Ex</OutputType>\n    <\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"X\" PrivateAssets=\"\" />\n  </ItemGroup>\n</Project>\n";

        // Not yet well-formed (the bare '<'): one XML error. Completion still works.
        var (project, uri, client) = await OpenAsync("App.csproj", text);
        Assert.Contains(await DiagnosticsAsync(project, d => d.Count > 0, ct), d => d.Code == "xml.syntax");

        var properties = await client.CompletionAsync(uri, At(text, "</OutputType>\n    <"), null, ct);
        Assert.Contains(properties.Items, i => i.Label == "Nullable");
        Assert.Contains(properties.Items, i => i.Label == "ImplicitUsings");

        var outputTypes = await client.CompletionAsync(uri, At(text, "<OutputType>"), null, ct);
        Assert.Contains(outputTypes.Items, i => i.Label == "Exe");
        var frameworks = await client.CompletionAsync(uri, At(text, "<TargetFramework>"), null, ct);
        Assert.Contains(frameworks.Items, i => i.Label == "net11.0"); // M30
        var assets = await client.CompletionAsync(uri, At(text, "PrivateAssets=\""), null, ct);
        Assert.Contains(assets.Items, i => i.Label == "all");
        var attributes = await client.CompletionAsync(uri, At(text, "<PackageReference ") with { Character = At(text, "<PackageReference ").Character }, null, ct);
        Assert.Contains(attributes.Items, i => i.Label == "Version");

        var hover = await client.HoverAsync(uri, At(text, "<TargetFram"), ct);
        Assert.Contains("Evaluated: `net10.0`", hover!.Contents.Value, StringComparison.Ordinal);
        Assert.Contains("set in App.csproj:3", hover.Contents.Value, StringComparison.Ordinal);

        // Once well-formed, a value a property doesn't take is a warning.
        var fixedText = text.Replace("    <\n", string.Empty, StringComparison.Ordinal);
        await _service.ChangeAsync(project, ++_version, [new TextDocumentContentChangeEvent(null, fixedText)]);
        var warning = Assert.Single(await DiagnosticsAsync(project, d => d.Count == 1 && d[0].Code == "msbuild.value", ct));
        Assert.Contains("Exe", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Msbuild_list_properties_check_and_complete_each_entry()
    {
        // #573: TargetFrameworks and RuntimeIdentifiers are ';'-separated lists, not one value.
        var ct = Timeout();
        var text = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFrameworks>net11.0;net10.0; netstandard2.0;</TargetFrameworks>\n    <RuntimeIdentifiers>win-x64;linux-x64</RuntimeIdentifiers>\n    <OutputType>Ex</OutputType>\n  </PropertyGroup>\n</Project>\n";
        var (project, uri, client) = await OpenAsync("Lib.csproj", text);

        // Only OutputType's value is wrong: the lists of known values aren't.
        var warning = Assert.Single(await DiagnosticsAsync(project, d => d.Count > 0, ct));
        Assert.Equal("msbuild.value", warning.Code);
        Assert.Equal(4, warning.Range.Start.Line);

        // A framework that isn't one is flagged on its own, not the list.
        var typo = text.Replace("net10.0;", "ne10.0;", StringComparison.Ordinal).Replace(">Ex<", ">Exe<", StringComparison.Ordinal);
        await _service.ChangeAsync(project, ++_version, [new TextDocumentContentChangeEvent(null, typo)]);
        var tfm = Assert.Single(await DiagnosticsAsync(project, d => d.Count == 1 && d[0].Code == "msbuild.tfm", ct));
        Assert.Contains("'ne10.0'", tfm.Message, StringComparison.Ordinal);
        Assert.Equal(At(typo, "<TargetFrameworks>net11.0;"), tfm.Range.Start);
        Assert.Equal(At(typo, "net11.0;ne10.0"), tfm.Range.End);

        // Completion replaces the entry at the caret, keeping the others.
        await _service.ChangeAsync(project, ++_version, [new TextDocumentContentChangeEvent(null, text)]);
        var frameworks = await client.CompletionAsync(uri, At(text, "net11.0;net1"), null, ct);
        var net9 = Assert.Single(frameworks.Items, i => i.Label == "net9.0");
        Assert.Equal(At(text, "net11.0;"), net9.TextEdit!.Range.Start);
        Assert.Equal(At(text, "net11.0;net10.0"), net9.TextEdit.Range.End);
        var standard = Assert.Single((await client.CompletionAsync(uri, At(text, "; net"), null, ct)).Items, i => i.Label == "netstandard2.1");
        Assert.Equal(At(text, "; "), standard.TextEdit!.Range.Start);
        Assert.Equal(At(text, "netstandard2.0"), standard.TextEdit.Range.End);
        var runtimes = await client.CompletionAsync(uri, At(text, "win-x64;"), null, ct);
        var arm = Assert.Single(runtimes.Items, i => i.Label == "linux-arm64");
        Assert.Equal(At(text, "win-x64;"), arm.TextEdit!.Range.Start);
        Assert.Equal(At(text, "win-x64;linux-x64"), arm.TextEdit.Range.End);
    }

    [Fact]
    public async Task Xml_yaml_and_editorconfig_files_are_checked()
    {
        var ct = Timeout();
        var (xml, _, _) = await OpenAsync("data.xml", "<root><a></b></root>");
        Assert.Contains(await DiagnosticsAsync(xml, d => d.Count > 0, ct), d => d.Code == "xml.syntax");

        var (yaml, _, _) = await OpenAsync("ci.yml", "jobs:\n  build:\n    runs-on: [ubuntu\n");
        Assert.Contains(await DiagnosticsAsync(yaml, d => d.Count > 0, ct), d => d.Code == "yaml.syntax");

        var text = "root = true\n\n[*.cs]\nindent_style = tabs\nend_of_line = \n";
        var (config, uri, client) = await OpenAsync(".editorconfig", text);
        var problem = Assert.Single(await DiagnosticsAsync(config, d => d.Count > 0, ct));
        Assert.Equal("editorconfig.value", problem.Code);
        Assert.Equal(3, problem.Range.Start.Line);
        var values = await client.CompletionAsync(uri, At(text, "end_of_line = "), null, ct);
        Assert.Equal(["lf", "crlf", "cr"], values.Items.Select(i => i.Label));
        var keys = await client.CompletionAsync(uri, new Position(5, 0), null, ct);
        Assert.Contains(keys.Items, i => i.Label == "csharp_style_namespace_declarations");
        var hover = await client.HoverAsync(uri, new Position(0, 1), ct);
        Assert.Contains("Stop looking", hover!.Contents.Value, StringComparison.Ordinal);
    }

    /// <summary>The host's own text in <paramref name="locale"/>, from its catalogue.</summary>
    private static string Catalogue(string locale, string key) =>
        System.Text.Json.JsonElement.Parse(File.ReadAllText(Path.Combine(Metadata("CodalusRepoRoot"), "src", "Codalus.Markup.Host", "Localization", locale + ".json"))).GetProperty(key).GetString()!;

    [Fact]
    public async Task Its_messages_come_in_the_language_the_shell_names_and_follow_a_change()
    {
        // #688: the shell sends messagesLanguage; the open documents' diagnostics come again in it, hovers answer in it.
        var ct = Timeout();
        var text = "root = true\n\n[*.cs]\nindent_style = tabs\n";
        var (config, uri, client) = await OpenAsync(".editorconfig", text);
        var english = Assert.Single(await DiagnosticsAsync(config, d => d.Count > 0, ct)).Message;
        Assert.Contains("isn't a value of", english, StringComparison.Ordinal);
        Assert.Equal(Invalid("en"), english);
        Assert.Contains(Catalogue("en", "editorconfig.key.indent_style"), (await client.HoverAsync(uri, At(text, "indent_st"), ct))!.Contents.Value, StringComparison.Ordinal);

        await _service.ConfigureAsync(System.Text.Json.JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["schemaDownload"] = false, ["messagesLanguage"] = "it" }));
        Assert.Single(await DiagnosticsAsync(config, d => d.Count > 0 && d[0].Message == Invalid("it"), ct));
        Assert.Contains(Catalogue("it", "editorconfig.key.indent_style"), (await client.HoverAsync(uri, At(text, "indent_st"), ct))!.Contents.Value, StringComparison.Ordinal);

        await _service.ConfigureAsync(System.Text.Json.JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["schemaDownload"] = false, ["messagesLanguage"] = "en" }));
        Assert.Single(await DiagnosticsAsync(config, d => d.Count > 0 && d[0].Message == english, ct));

        static string Invalid(string locale) => Catalogue(locale, "editorconfig.diagnostic.invalidValue")
            .Replace("{0}", "tabs", StringComparison.Ordinal).Replace("{1}", "indent_style", StringComparison.Ordinal)
            .Replace("{2}", "space, tab", StringComparison.Ordinal).Replace("{3}", string.Empty, StringComparison.Ordinal);
    }

    private const string BookSchema = """
        <?xml version="1.0" encoding="utf-8"?>
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" elementFormDefault="qualified">
          <xs:element name="book">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="title" type="xs:string" />
                <xs:element name="pages" type="xs:positiveInteger" />
              </xs:sequence>
              <xs:attribute name="isbn" type="xs:string" use="required" />
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    [Fact]
    public async Task Xml_files_are_validated_against_local_schemas_they_name_or_settings_associate()
    {
        var ct = Timeout();
        await File.WriteAllTextAsync(Path.Combine(_root, "book.xsd"), BookSchema, ct);

        // xsi:noNamespaceSchemaLocation, relative to the file: a missing attribute and a bad value are reported.
        var (book, _, _) = await OpenAsync("book.xml", """
            <book xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:noNamespaceSchemaLocation="book.xsd">
              <title>Codalus</title>
              <pages>many</pages>
            </book>
            """);
        var diagnostics = await DiagnosticsAsync(book, d => d.Count(x => x.Code == "xml.schema") >= 2, ct);
        Assert.Contains(diagnostics, d => d.Code == "xml.schema" && d.Message.Contains("isbn", StringComparison.Ordinal));
        Assert.Contains(diagnostics, d => d.Code == "xml.schema" && d.Range.Start.Line == 2 && d.Message.Contains("pages", StringComparison.Ordinal));

        // A valid file has none; a schema on the web is never fetched (so nothing is checked).
        var (valid, _, _) = await OpenAsync("valid.xml", "<book xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:noNamespaceSchemaLocation=\"book.xsd\" isbn=\"1\"><title>A</title><pages>3</pages></book>");
        var (remote, _, _) = await OpenAsync("remote.xml", "<book xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:noNamespaceSchemaLocation=\"https://example.invalid/book.xsd\"><nonsense /></book>");
        await Task.Delay(1500, ct);
        Assert.DoesNotContain(_service.Diagnostics.For(valid), d => d.Code == "xml.schema");
        Assert.DoesNotContain(_service.Diagnostics.For(remote), d => d.Code is "xml.schema" or "xml.schemaLoad");

        // The xml.schemas association: a file that names no schema is validated by its path.
        var (catalog, _, client) = await OpenAsync(Path.Combine("data", "catalog.book"), "<book><title>B</title></book>");
        await client.ConfigureAsync(System.Text.Json.JsonElement.Parse($$"""{ "xmlSchemas": [ { "pattern": "**/*.book", "schema": {{System.Text.Json.JsonSerializer.Serialize(Path.Combine(_root, "book.xsd"))}} } ] }"""), ct);
        diagnostics = await DiagnosticsAsync(catalog, d => d.Any(x => x.Code == "xml.schema"), ct);
        Assert.Contains(diagnostics, d => d.Message.Contains("pages", StringComparison.Ordinal) || d.Message.Contains("isbn", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Compose_files_are_checked_against_the_bundled_compose_schema()
    {
        var ct = Timeout();
        var text = "services:\n  web:\n    build:\n      context: .\n    environment:\n      ASPNETCORE_HTTP_PORTS: 8080\n    ports: 8080\n";
        var (compose, uri, client) = await OpenAsync("compose.yaml", text);
        var problem = Assert.Single(await DiagnosticsAsync(compose, d => d.Count > 0, ct));
        Assert.Equal("yaml.schema", problem.Code);
        Assert.Equal(6, problem.Range.Start.Line);
        var hover = await client.HoverAsync(uri, new Position(0, 2), ct);
        Assert.Contains("The services that will be used", hover!.Contents.Value, StringComparison.Ordinal);

        await _service.ChangeAsync(compose, ++_version, [new TextDocumentContentChangeEvent(null, text.Replace("ports: 8080", "ports:\n      - \"8080:8080\"", StringComparison.Ordinal))]);
        Assert.Empty(await DiagnosticsAsync(compose, d => d.Count == 0, ct));
    }

    [Fact]
    public async Task Kubernetes_manifests_are_checked_against_their_kinds_schema_document_by_document()
    {
        var ct = Timeout();
        var text = """
            apiVersion: apps/v1
            kind: Deployment
            metadata:
              name: web
            spec:
              replicas: two
              selector:
                matchLabels:
                  app: web
              template:
                metadata:
                  labels:
                    app: web
                spec:
                  containers:
                    - name: web
                      image: contoso/web:1.0
                      ports:
                        - containerPort: 8080
                      resources:
                        limits:
                          cpu: 1
                          memory: 256Mi
                      imagePullPolice: Always
            ---
            apiVersion: v1
            kind: Service
            metadata:
              name: web
            spec:
              ports:
                - port: 80
                  targetPort: http
            ---
            apiVersion: apps/v1
            kind: Deploymant
            metadata:
              name: typo
            ---
            apiVersion: contoso.example/v1
            kind: Widget
            spec:
              anything: goes
            """;
        var (manifest, uri, client) = await OpenAsync(Path.Combine("deploy", "web.yaml"), text);
        var problems = await DiagnosticsAsync(manifest, d => d.Count >= 3, ct);
        var lines = text.Split('\n');

        // A number for replicas, the unknown field kubectl's strict validation refuses, and the kind apps/v1 doesn't
        // have; the Service's int-or-string port and the quantities pass, and the custom resource isn't checked.
        Assert.Collection(
            problems.OrderBy(p => p.Range.Start.Line),
            p =>
            {
                Assert.Equal("yaml.schema", p.Code);
                Assert.Equal(5, p.Range.Start.Line);
                Assert.Contains("integer", p.Message, StringComparison.Ordinal);
            },
            p =>
            {
                Assert.Equal(DiagnosticSeverity.Warning, p.Severity);
                Assert.Contains("imagePullPolice", p.Message, StringComparison.Ordinal);
                Assert.Equal(Array.FindIndex(lines, l => l.Contains("imagePullPolice", StringComparison.Ordinal)), p.Range.Start.Line);
            },
            p =>
            {
                Assert.Equal("yaml.kubernetes", p.Code);
                Assert.Contains("Deploymant", p.Message, StringComparison.Ordinal);
                Assert.Contains("Kubernetes 1.38", p.Message, StringComparison.Ordinal);
                Assert.Equal(Array.FindIndex(lines, l => l.Contains("Deploymant", StringComparison.Ordinal)), p.Range.Start.Line);
            });

        var hover = await client.HoverAsync(uri, At(text, "    targetP"), ct);
        Assert.Contains("integer | string", hover!.Contents.Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Kubernetes_manifests_complete_keys_values_kinds_and_new_manifests()
    {
        var ct = Timeout();
        var text = """
            apiVersion: apps/v1
            kind: Deployment
            metadata:
              name: web
            spec:
              template:
                spec:
                  containers:
                    - name: web
                      image: contoso/web:1.0
                      imagePullPolicy: 
                      
            """;
        var (manifest, uri, client) = await OpenAsync("web.yaml", text);

        // Keys of the item the caret is in, without the ones it has, with their descriptions.
        var keys = await client.CompletionAsync(uri, new Position(11, 10), null, ct);
        Assert.Contains(keys.Items, i => i.Label == "ports" && i.TextEdit!.NewText == "ports:\n            - " && i.Documentation is not null);
        Assert.Contains(keys.Items, i => i.Label == "env");
        Assert.DoesNotContain(keys.Items, i => i.Label is "name" or "image" or "imagePullPolicy");

        // A field's values.
        var values = await client.CompletionAsync(uri, new Position(10, 27), null, ct);
        Assert.Equal(["Always", "IfNotPresent", "Never"], values.Items.Select(i => i.Label).Order(StringComparer.Ordinal));

        // spec's keys, at its indentation.
        var spec = await client.CompletionAsync(uri, At(text, "spec:\n  template:\n    spec:\n      containers:\n        - name: web\n          image: contoso/web:1.0\n          imagePullPolicy: \n"), null, ct);
        Assert.NotNull(spec);

        // The kinds of apps/v1.
        var kinds = await client.CompletionAsync(uri, At(text, "kind: "), null, ct);
        Assert.Contains(kinds.Items, i => i.Label == "StatefulSet");
        Assert.DoesNotContain(kinds.Items, i => i.Label is "Service" or "DeploymentList");

        // An empty file: new manifests.
        var (_, emptyUri, _) = await OpenAsync("service.yaml", string.Empty);
        var snippets = await client.CompletionAsync(emptyUri, new Position(0, 0), null, ct);
        var service = Assert.Single(snippets.Items, i => i.Label == "Service");
        Assert.Equal(InsertTextFormat.Snippet, service.InsertTextFormat);
        Assert.StartsWith("apiVersion: v1\nkind: Service\n", service.TextEdit!.NewText, StringComparison.Ordinal);

        // With nothing typed the list offers the most common one, softly, not the shortest name (Job, found by hand).
        var preselected = Assert.Single(snippets.Items, i => i.Preselect == true);
        Assert.Equal("Deployment", preselected.Label);
        Assert.True(preselected.SoftSelection);
        _ = manifest;
    }

    [Fact]
    public async Task Helm_charts_check_Chart_yaml_and_values_and_leave_templates_alone()
    {
        var ct = Timeout();
        await File.WriteAllTextAsync(Path.Combine(_root, "values.schema.json"), "{}", ct); // not a chart: no effect
        var (chart, _, _) = await OpenAsync(Path.Combine("charts", "web", "Chart.yaml"), "apiVersion: v2\nname: web\nversion: 0.1.0\nicon: 3\nhome2: x\n");
        Assert.Contains(await DiagnosticsAsync(chart, d => d.Count >= 2, ct), d => d.Message.Contains("home2", StringComparison.Ordinal));
        await File.WriteAllTextAsync(Path.Combine(_root, "charts", "web", "values.schema.json"), """{ "type": "object", "properties": { "replicaCount": { "type": "integer" } } }""", ct);
        var (values, _, _) = await OpenAsync(Path.Combine("charts", "web", "values.yaml"), "replicaCount: many\n");
        Assert.Contains(await DiagnosticsAsync(values, d => d.Count > 0, ct), d => d.Range.Start.Line == 0 && d.Message.Contains("integer", StringComparison.Ordinal));

        // A template is Go text until Helm renders it: neither its syntax nor its schema is checked.
        var (template, _, _) = await OpenAsync(Path.Combine("charts", "web", "templates", "deployment.yaml"), "apiVersion: apps/v1\nkind: Deployment\nspec:\n  replicas: {{ .Values.replicaCount }}\n  {{- with .Values.x }}\n");
        var (plain, _, _) = await OpenAsync(Path.Combine("other", "templates", "broken.yaml"), "a: [1\n");
        Assert.NotEmpty(await DiagnosticsAsync(plain, d => d.Count > 0, ct));
        Assert.Empty(_service.Diagnostics.For(template));

        var (kustomization, _, _) = await OpenAsync(Path.Combine("deploy", "kustomization.yaml"), "resources:\n  - web.yaml\nnamePrefx: dev-\n");
        Assert.Contains(await DiagnosticsAsync(kustomization, d => d.Count > 0, ct), d => d.Message.Contains("namePrefx", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_clusters_own_schemas_replace_the_bundled_ones_for_its_files()
    {
        var ct = Timeout();
        var schemas = Path.Combine(_root, "cluster-schemas");
        Directory.CreateDirectory(schemas);
        await File.WriteAllTextAsync(Path.Combine(schemas, "apis__contoso.example__v1.json"), """
            { "components": { "schemas": {
              "com.example.contoso.v1.Widget": {
                "type": "object",
                "x-kubernetes-group-version-kind": [{ "group": "contoso.example", "version": "v1", "kind": "Widget" }],
                "properties": {
                  "apiVersion": { "type": "string" }, "kind": { "type": "string" },
                  "metadata": { "allOf": [{ "$ref": "#/components/schemas/io.k8s.apimachinery.pkg.apis.meta.v1.ObjectMeta" }] },
                  "spec": { "type": "object", "properties": { "size": { "type": "integer", "x-kubernetes-int-or-string": true }, "color": { "type": "string" } } }
                } },
              "io.k8s.apimachinery.pkg.apis.meta.v1.ObjectMeta": { "type": "object", "properties": { "name": { "type": "string" } } }
            } } }
            """, ct);
        var text = "apiVersion: contoso.example/v1\nkind: Widget\nmetadata:\n  name: w\nspec:\n  size: large\n  colour: red\n";
        var (widget, _, _) = await OpenAsync(Path.Combine("cluster", "widget.yaml"), text);
        var (elsewhere, _, _) = await OpenAsync(Path.Combine("other", "widget.yaml"), text);
        await _service.ConfigureAsync(System.Text.Json.JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["schemaDownload"] = false,
            ["kubernetesSchemas"] = new[] { new Dictionary<string, string> { ["under"] = Path.Combine(_root, "cluster"), ["folder"] = schemas } },
        }));

        // int-or-string takes "large"; the unknown field is flagged. Files elsewhere keep the bundled schemas, which
        // don't know the custom resource.
        var problem = Assert.Single(await DiagnosticsAsync(widget, d => d.Count > 0, ct));
        Assert.Contains("colour", problem.Message, StringComparison.Ordinal);
        await Task.Delay(500, ct);
        Assert.Empty(_service.Diagnostics.For(elsewhere));
    }

    [Fact]
    public async Task A_value_kubernetes_names_only_in_prose_is_a_warning_unless_the_set_is_open()
    {
        // imagePullPolicy's choices are in its description, not an enum: "Sometimes" went unflagged (QA, M79b). A
        // secret's type is open (custom types are fine).
        var ct = Timeout();
        var text = "apiVersion: v1\nkind: Pod\nmetadata:\n  name: p\nspec:\n  containers:\n    - name: web\n      image: contoso/web\n      imagePullPolicy: Sometimes\n---\napiVersion: v1\nkind: Secret\nmetadata:\n  name: s\ntype: contoso.example/token\n";
        var (path, _, _) = await OpenAsync(Path.Combine("k8s", "pod.yaml"), text);
        var problem = Assert.Single(await DiagnosticsAsync(path, d => d.Count > 0, ct));
        Assert.Equal(DiagnosticSeverity.Warning, problem.Severity);
        Assert.Equal("Kubernetes doesn't take 'Sometimes' here: use one of Always, IfNotPresent, Never.", problem.Message);
        Assert.Equal(8, problem.Range.Start.Line);
    }

    [Fact]
    public async Task What_kubectl_reads_from_a_cluster_is_what_the_host_checks_its_custom_resources_against()
    {
        var ct = Timeout();
        using var fake = new Codalus.Tests.FakeKubectl();
        var kubectl = new Codalus.Workbench.Kubernetes.Kubectl(fake.Tool);
        foreach (var (name, value) in fake.Environment)
        {
            kubectl.Environment[name] = value;
        }

        var cache = Path.Combine(_root, "cache");
        await Codalus.Workbench.Kubernetes.KubeOpenApi.FetchAsync(kubectl, cache, "kind-dev", ct);
        var (widget, uri, client) = await OpenAsync("widget.yaml", "apiVersion: contoso.example/v1\nkind: Widget\nmetadata:\n  name: w\nspec:\n  size: 3\n  colour: red\n");
        await _service.ConfigureAsync(System.Text.Json.JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["schemaDownload"] = false,
            ["kubernetesSchemas"] = new[] { new Dictionary<string, string> { ["folder"] = Codalus.Workbench.Kubernetes.KubeOpenApi.FolderFor(cache, "kind-dev"), ["name"] = "kind-dev" } },
        }));

        var problem = Assert.Single(await DiagnosticsAsync(widget, d => d.Count > 0, ct));
        Assert.Contains("colour", problem.Message, StringComparison.Ordinal);
        var hover = await client.HoverAsync(uri, new Position(5, 3), ct); // size: int-or-string, as the cluster says
        Assert.NotNull(hover);
        Assert.Contains("integer | string", hover.Contents.Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Config_files_know_the_system_serviceModel_section()
    {
        var ct = Timeout();
        var text = """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <appSettings>
                <add key="anything" value="not checked" />
              </appSettings>
              <system.serviceModel>
                <bindings>
                  <basicHttpBinding>
                    <binding name="Large" maxReceivedMessageSize="lots">
                      <security mode="Transport" />
                    </binding>
                  </basicHttpBinding>
                </bindings>
                <client>
                  <endpoint address="http://localhost:5280/CalculatorService.svc" binding="basicHttpBinding" bindingConfiguration="" contract="ICalculatorService" colour="blue" />
                  <endpont />
                </client>
              </system.serviceModel>
            </configuration>
            """.ReplaceLineEndings("\n");
        var (config, uri, client) = await OpenAsync("App.config", text);

        // The section is checked (a bad number, an unknown attribute, a misspelt element); the rest of the file isn't.
        var diagnostics = await DiagnosticsAsync(config, d => d.Count(x => x.Code == "xml.serviceModel") >= 3, ct);
        var problems = diagnostics.Where(d => d.Code == "xml.serviceModel").ToList();
        Assert.All(problems, p => Assert.Equal(DiagnosticSeverity.Warning, p.Severity));
        Assert.Contains(problems, p => p.Range.Start.Line == 8 && p.Message.Contains("maxReceivedMessageSize", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Range.Start.Line == 14 && p.Message.Contains("colour", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Range.Start.Line == 15 && p.Message.Contains("endpont", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Range.Start.Line < 5);

        // Completion: elements, attributes, values from the schema, and the document's own binding names.
        var children = await client.CompletionAsync(uri, At(text, "<client>\n      <"), null, ct);
        Assert.Equal(["clear", "endpoint", "metadata", "remove"], children.Items.Select(i => i.Label));
        var attributes = await client.CompletionAsync(uri, At(text, "<endpoint "), null, ct);
        Assert.Contains(attributes.Items, i => i.Label == "behaviorConfiguration");
        Assert.Contains(attributes.Items, i => i.Label == "contract" && i.Documentation!.Value.Contains("[ServiceContract]", StringComparison.Ordinal));
        var bindings = await client.CompletionAsync(uri, At(text, "binding=\""), null, ct);
        Assert.Contains(bindings.Items, i => i.Label == "wsHttpBinding");
        Assert.Contains(bindings.Items, i => i.Label == "netTcpBinding");
        var configurations = await client.CompletionAsync(uri, At(text, "bindingConfiguration=\""), null, ct);
        Assert.Equal(["Large"], configurations.Items.Select(i => i.Label));
        var modes = await client.CompletionAsync(uri, At(text, "<security mode=\""), null, ct);
        Assert.Equal(["None", "Transport", "Message", "TransportWithMessageCredential", "TransportCredentialOnly"], modes.Items.Select(i => i.Label));
        var section = await client.CompletionAsync(uri, At(text, "</appSettings>\n  <"), null, ct);
        Assert.Equal(["system.serviceModel"], section.Items.Select(i => i.Label));

        // Hover: the schema's documentation.
        var hover = await client.HoverAsync(uri, At(text, "<bind"), ct);
        Assert.Contains("Binding configurations", hover!.Contents.Value, StringComparison.Ordinal);

        // A plain XML file named otherwise gets none of it.
        var (_, plainUri, _) = await OpenAsync("data.xml", text);
        Assert.Empty((await client.CompletionAsync(plainUri, At(text, "<client>\n      <"), null, ct)).Items);
    }
}
