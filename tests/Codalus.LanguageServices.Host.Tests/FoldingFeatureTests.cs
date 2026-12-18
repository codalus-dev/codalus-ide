using Codalus.LanguageServices.Host.Features;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// The C# and Visual Basic folding ranges' kinds: members are <see cref="FoldingKinds.Member"/>, which Collapse to
/// Definitions folds; namespaces, types, regions and local functions have none of the definition kinds, so they stay open.
/// </summary>
public sealed class FoldingFeatureTests
{
    private static async Task<(FoldingRange[] Ranges, SourceText Text)> FoldAsync(string language, string code)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.CurrentSolution.AddProject("Folding", "Folding", language);
        var text = SourceText.From(code);
        var document = project.AddDocument(language == LanguageNames.CSharp ? "Service.cs" : "Service.vb", text);
        return (await FoldingFeature.FoldingRangesAsync(document, TestContext.Current.CancellationToken), text);
    }

    /// <summary>The kind of the range that starts on the line holding <paramref name="marker"/> (and isn't a comment).</summary>
    private static string? KindAt((FoldingRange[] Ranges, SourceText Text) folding, string marker)
    {
        var offset = folding.Text.ToString().IndexOf(marker, StringComparison.Ordinal);
        Assert.True(offset >= 0, marker);
        var line = folding.Text.Lines.GetLineFromPosition(offset).LineNumber;
        return Assert.Single(folding.Ranges, r => r.StartLine == line && r.Kind != FoldingKinds.Comment).Kind ?? "none";
    }

    [Fact]
    public async Task Csharp_members_are_definitions_and_their_containers_are_not()
    {
        var folding = await FoldAsync(LanguageNames.CSharp, """
            using System;
            using System.Threading;

            namespace Contoso.Services
            {
                public sealed class OrderService
                {
                    private readonly int _retries = 3;

                    /// <summary>Creates the service.</summary>
                    /// <param name="retries">How often to try.</param>
                    public OrderService(int retries)
                    {
                        _retries = retries;
                    }

                    public int Retries
                    {
                        get
                        {
                            return _retries;
                        }
                    }

                    #region Orders
                    public bool Place(string user, CancellationToken cancellationToken)
                    {
                        bool Check(string name)
                        {
                            return name.Length > 0;
                        }

                        return Check(user);
                    }
                    #endregion
                }
            }
            """);

        Assert.Equal(FoldingKinds.Imports, KindAt(folding, "using System;"));
        Assert.Equal("none", KindAt(folding, "namespace Contoso.Services"));
        Assert.Equal("none", KindAt(folding, "public sealed class OrderService"));
        Assert.Equal(FoldingKinds.Member, KindAt(folding, "public OrderService(int retries)"));
        Assert.Equal(FoldingKinds.Member, KindAt(folding, "public int Retries"));
        Assert.Equal(FoldingKinds.Member, KindAt(folding, "get"));
        Assert.Equal(FoldingKinds.Member, KindAt(folding, "public bool Place("));
        Assert.Equal("none", KindAt(folding, "bool Check(")); // local functions stay open, as in the classic IDE
        Assert.Equal(FoldingKinds.Region, KindAt(folding, "#region Orders"));
        Assert.Contains(folding.Ranges, r => r.Kind == FoldingKinds.Comment && r.CollapsedText == "/// Creates the service. …");
    }

    /// <summary>
    /// The lines of the range (not a comment) that starts <paramref name="above"/> lines above the first line holding
    /// <paramref name="marker"/>, counted from its start: (0, 3) folds the three lines below it.
    /// </summary>
    private static (int Start, int End) LinesAt((FoldingRange[] Ranges, SourceText Text) folding, string marker, int above = 0)
    {
        var offset = folding.Text.ToString().IndexOf(marker, StringComparison.Ordinal);
        Assert.True(offset >= 0, marker);
        var line = folding.Text.Lines.GetLineFromPosition(offset).LineNumber - above;
        var range = Assert.Single(folding.Ranges, r => r.StartLine == line && r.Kind != FoldingKinds.Comment);
        return (range.StartLine - line, range.EndLine - line);
    }

    [Fact]
    public async Task Csharp_statements_blocks_fold_from_their_keyword_to_their_closing_brace()
    {
        var folding = await FoldAsync(LanguageNames.CSharp, """
            public sealed class Startup
            {
                public void ConfigureServices(object builder, bool enableScheduler, int[] items, object gate, System.IDisposable resource, object? value)
                {
                    if (enableScheduler)
                    {
                        Configure(options =>
                        {
                            options.ToString();
                        });
                    }

                    if (enableScheduler) {
                        items[0] = 1;
                    } else if (items.Length > 1) {
                        items[0] = 2;
                    } else {
                        items[0] = 3;
                    }

                    try
                    {
                        items[0] = 4;
                    }
                    catch (System.Exception)
                    {
                        items[0] = 5;
                    }
                    finally
                    {
                        items[0] = 6;
                    }

                    try {
                        items[0] = 7;
                    } catch {
                        items[0] = 8;
                    }

                    foreach (var item in items)
                    {
                        items[0] = item;
                    }

                    for (var i = 0; i < items.Length; i++)
                    {
                        items[i] = i;
                    }

                    while (items[0] > 0)
                    {
                        items[0]--;
                    }

                    do {
                        items[0]++;
                    } while (items[0] < 10);

                    using (resource)
                    {
                        items[0] = 9;
                    }

                    lock (gate)
                    {
                        items[0] = 10;
                    }

                    {
                        items[0] = 11;
                    }

                    switch (items[0])
                    {
                        case 1:
                        {
                            items[0] = 12;
                            break;
                        }
                    }

                    var anonymous = new
                    {
                        Name = "Contoso",
                    };

                    var matches = value is string
                    {
                        Length: > 0,
                    };
                }

                private static void Configure(System.Action<object> configure) => configure(new object());
            }
            """);

        Assert.Equal((0, 6), LinesAt(folding, "if (enableScheduler)")); // to its brace: the lambda's "});" is inside
        Assert.Equal((0, 2), LinesAt(folding, "options.ToString()", above: 1)); // the lambda, as before

        // "} else {" stays when the block above it collapses.
        Assert.Equal((0, 1), LinesAt(folding, "if (enableScheduler) {"));
        Assert.Equal((0, 1), LinesAt(folding, "} else if"));
        Assert.Equal((0, 2), LinesAt(folding, "} else {"));

        Assert.Equal((0, 3), LinesAt(folding, "items[0] = 4", above: 2));
        Assert.Equal((0, 3), LinesAt(folding, "catch (System.Exception)"));
        Assert.Equal((0, 3), LinesAt(folding, "finally"));
        Assert.Equal((0, 1), LinesAt(folding, "try {"));
        Assert.Equal((0, 2), LinesAt(folding, "} catch {"));

        Assert.Equal((0, 3), LinesAt(folding, "foreach (var item in items)"));
        Assert.Equal((0, 3), LinesAt(folding, "for (var i = 0;"));
        Assert.Equal((0, 3), LinesAt(folding, "while (items[0] > 0)"));
        Assert.Equal((0, 1), LinesAt(folding, "do {"));
        Assert.Equal((0, 3), LinesAt(folding, "using (resource)"));
        Assert.Equal((0, 3), LinesAt(folding, "lock (gate)"));
        Assert.Equal((0, 2), LinesAt(folding, "items[0] = 11", above: 1)); // a block of its own
        Assert.Equal((0, 7), LinesAt(folding, "switch (items[0])"));
        Assert.Equal((0, 3), LinesAt(folding, "items[0] = 12", above: 1)); // a case's block
        Assert.Equal((0, 2), LinesAt(folding, "Name = \"Contoso\"", above: 1)); // an anonymous object
        Assert.Equal((0, 2), LinesAt(folding, "Length: > 0", above: 1)); // a property pattern

        // Statements' blocks have no kind: Collapse to Definitions leaves them to their member.
        Assert.All(folding.Ranges.Where(r => r.Kind != FoldingKinds.Member && r.StartLine > 3), r => Assert.Null(r.Kind));
    }

    [Fact]
    public async Task Visual_basic_members_are_definitions_and_their_containers_are_not()
    {
        var folding = await FoldAsync(LanguageNames.VisualBasic, """
            Imports System
            Imports System.Threading

            Namespace Contoso.Services
                Public NotInheritable Class OrderService
                    Private ReadOnly _retries As Integer

                    Public Sub New(retries As Integer)
                        _retries = retries
                    End Sub

                    Public ReadOnly Property Retries As Integer
                        Get
                            Return _retries
                        End Get
                    End Property
                End Class
            End Namespace
            """);

        Assert.Equal(FoldingKinds.Imports, KindAt(folding, "Imports System"));
        Assert.Equal("none", KindAt(folding, "Namespace Contoso.Services"));
        Assert.Equal("none", KindAt(folding, "Public NotInheritable Class OrderService"));
        Assert.Equal(FoldingKinds.Member, KindAt(folding, "Public Sub New("));
        Assert.Equal(FoldingKinds.Member, KindAt(folding, "Public ReadOnly Property Retries"));
        Assert.Equal(FoldingKinds.Member, KindAt(folding, "Get"));
    }

    [Fact]
    public async Task Visual_basic_statements_blocks_fold_part_by_part()
    {
        var folding = await FoldAsync(LanguageNames.VisualBasic, """
            Public Module Startup
                Public Sub Configure(enableScheduler As Boolean, items As Integer(), gate As Object, resource As IDisposable)
                    If enableScheduler Then
                        items(0) = 1
                    ElseIf items.Length > 1 Then
                        items(0) = 2
                    Else
                        items(0) = 3
                    End If

                    If enableScheduler Then
                        items(0) = 4
                    End If

                    Try
                        items(0) = 5
                    Catch ex As InvalidOperationException
                        items(0) = 6
                    Catch
                        items(0) = 7
                    Finally
                        items(0) = 8
                    End Try

                    For Each item In items
                        items(0) = item
                    Next

                    For i = 0 To items.Length - 1
                        items(i) = i
                    Next

                    While items(0) > 0
                        items(0) -= 1
                    End While

                    Do
                        items(0) += 1
                    Loop While items(0) < 10

                    Select Case items(0)
                        Case 1
                            items(0) = 9
                        Case Else
                            items(0) = 10
                    End Select

                    Using resource
                        items(0) = 11
                    End Using

                    SyncLock gate
                        items(0) = 12
                    End SyncLock

                    With items
                        .SetValue(13, 0)
                    End With

                    Dim order = New With {
                        .Name = "Contoso"
                    }

                    Dim numbers = New List(Of Integer) From {
                        1,
                        2
                    }
                End Sub
            End Module
            """);

        // If, ElseIf and Else: each to the line before the next part, the last to End If.
        Assert.Equal((0, 1), LinesAt(folding, "If enableScheduler Then"));
        Assert.Equal((0, 1), LinesAt(folding, "ElseIf items.Length > 1"));
        Assert.Equal((0, 2), LinesAt(folding, "items(0) = 3", above: 1)); // Else
        Assert.Equal((0, 2), LinesAt(folding, "items(0) = 4", above: 1)); // an If alone folds to its End If

        Assert.Equal((0, 1), LinesAt(folding, "items(0) = 5", above: 1));
        Assert.Equal((0, 1), LinesAt(folding, "Catch ex As"));
        Assert.Equal((0, 1), LinesAt(folding, "items(0) = 7", above: 1));
        Assert.Equal((0, 2), LinesAt(folding, "Finally"));

        Assert.Equal((0, 2), LinesAt(folding, "For Each item In items"));
        Assert.Equal((0, 2), LinesAt(folding, "For i = 0 To"));
        Assert.Equal((0, 2), LinesAt(folding, "While items(0) > 0"));
        Assert.Equal((0, 2), LinesAt(folding, "items(0) += 1", above: 1)); // Do … Loop
        Assert.Equal((0, 5), LinesAt(folding, "Select Case items(0)"));
        Assert.Equal((0, 1), LinesAt(folding, "Case 1")); // to its last statement: the next Case stays in sight
        Assert.Equal((0, 1), LinesAt(folding, "Case Else"));
        Assert.Equal((0, 2), LinesAt(folding, "Using resource"));
        Assert.Equal((0, 2), LinesAt(folding, "SyncLock gate"));
        Assert.Equal((0, 2), LinesAt(folding, "With items"));
        Assert.Equal((0, 2), LinesAt(folding, "Dim order = New With {"));
        Assert.Equal((0, 3), LinesAt(folding, "From {"));

        // Statements' blocks have no kind: Collapse to Definitions leaves them to their member.
        Assert.All(folding.Ranges.Where(r => r.StartLine > 1), r => Assert.Null(r.Kind));
    }
}
