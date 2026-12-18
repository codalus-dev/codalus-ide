using Codalus.GDScript.Api;

namespace Codalus.GDScript.Tests;

/// <summary>
/// What a host asks of an analyzed script (<see cref="GDScriptAnalysis"/>): the type and the symbol at an offset, the
/// members of a type, across scripts that use each other by class_name, preload, extends and autoload.
/// </summary>
public sealed class GDScriptAnalysisTests
{
    private static GDScriptCache Cache(InMemoryGDScriptProject project) =>
        new(new GodotApiEnvironment(GodotApi.Load(), project));

    private static int At(string source, string marker, int skip = 0)
    {
        var index = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(index >= 0, $"\"{marker}\" isn't in the source.");
        return index + skip;
    }

    private static void NoErrors(GDScriptAnalysis analysis) =>
        Assert.True(analysis.Errors.Count == 0, string.Join('\n', analysis.Errors.Select(e => $"{e.StartLine}:{e.StartColumn}: {e.Message}")));

    [Fact]
    public void Every_expression_has_a_type()
    {
        const string source = """
            extends Node2D

            var speed := 2.5

            func move(delta: float) -> Vector2:
            	var step := Vector2(speed, 0) * delta
            	var names: Array[String] = ["a", "b"]
            	var first := names[0]
            	return position + step
            """;
        var analysis = Cache(new InMemoryGDScriptProject().AddFile("res://mover.gd", source)).Analyze("res://mover.gd");

        NoErrors(analysis);
        Assert.Equal("float", analysis.GetTypeAt(At(source, "speed, 0"))!.ToString());
        Assert.Equal("Vector2", analysis.GetTypeAt(At(source, "Vector2(speed"))!.ToString());
        Assert.Equal("Array[String]", analysis.GetTypeAt(At(source, "names[0]"))!.ToString());
        Assert.Equal("String", analysis.FindNodeAt(At(source, "names[0]")) is { } names
            ? ((ExpressionNode)analysis.GetParent(names)!).GetDatatype().ToString()
            : null);
        Assert.Equal("String", analysis.ResolveSymbolAt(At(source, "first"))!.Type.ToString());
        Assert.Equal("Vector2", analysis.GetTypeAt(At(source, "position +"))!.ToString());

        // Every value: names that only declare or name something (a variable's, a type's, a called function's) aren't values.
        foreach (var expression in GDScriptTree.Descendants(analysis.Tree!).OfType<ExpressionNode>())
        {
            var parent = analysis.GetParent(expression);
            if (expression is IdentifierNode && (parent is not ExpressionNode || parent is CallNode call && ReferenceEquals(call.Callee, expression)))
            {
                continue;
            }
            Assert.True(expression.GetDatatype().IsSet(), $"{expression.Type} at line {expression.StartLine} has no type.");
        }
    }

    [Fact]
    public void Identifiers_resolve_to_what_they_name()
    {
        const string source = """
            extends Node

            signal died
            const LIMIT = 3
            var hits := 0

            func hit(amount: int) -> void:
            	var total := hits + amount
            	for i in LIMIT:
            		total += i
            	if total > LIMIT:
            		died.emit()
            	set_process(false)
            	print(PI, Vector2.ZERO)
            """;
        var analysis = Cache(new InMemoryGDScriptProject().AddFile("res://enemy.gd", source)).Analyze("res://enemy.gd");
        NoErrors(analysis);

        var hits = analysis.ResolveSymbolAt(At(source, "hits + amount"))!;
        Assert.Equal(GDScriptSymbolKind.MemberVariable, hits.Kind);
        Assert.Equal("int", hits.Type.ToString());
        Assert.IsType<VariableNode>(hits.Declaration);

        Assert.Equal(GDScriptSymbolKind.Parameter, analysis.ResolveSymbolAt(At(source, "amount\n"))!.Kind);
        Assert.Equal(GDScriptSymbolKind.LocalVariable, analysis.ResolveSymbolAt(At(source, "total += i"))!.Kind);
        Assert.Equal(GDScriptSymbolKind.ForVariable, analysis.ResolveSymbolAt(At(source, "i\n"))!.Kind);
        Assert.Equal(GDScriptSymbolKind.MemberConstant, analysis.ResolveSymbolAt(At(source, "LIMIT:"))!.Kind);
        Assert.Equal(GDScriptSymbolKind.MemberSignal, analysis.ResolveSymbolAt(At(source, "died.emit"))!.Kind);

        var setProcess = analysis.ResolveSymbolAt(At(source, "set_process"))!;
        Assert.Equal(GDScriptSymbolKind.NativeMethod, setProcess.Kind);
        Assert.Equal("Node", setProcess.EngineClass!.Name);
        Assert.IsType<ApiMethod>(setProcess.EngineMember);

        Assert.Equal(GDScriptSymbolKind.UtilityFunction, analysis.ResolveSymbolAt(At(source, "print"))!.Kind);
        Assert.Equal(GDScriptSymbolKind.GlobalConstant, analysis.ResolveSymbolAt(At(source, "PI"))!.Kind);
        Assert.Equal(GDScriptSymbolKind.BuiltinType, analysis.ResolveSymbolAt(At(source, "Vector2."))!.Kind);
        Assert.Equal(GDScriptSymbolKind.BuiltinMember, analysis.ResolveSymbolAt(At(source, "ZERO"))!.Kind);
        Assert.Equal(GDScriptSymbolKind.NativeClass, analysis.ResolveSymbolAt(At(source, "Node\n"))!.Kind);

        // The declaration's own name.
        Assert.Equal(GDScriptSymbolKind.MemberFunction, analysis.ResolveSymbolAt(At(source, "hit("))!.Kind);
    }

    [Fact]
    public void A_type_lists_its_members()
    {
        const string source = """
            extends Sprite2D

            enum State { IDLE, RUNNING }
            const MAX = 10
            static var count := 0
            var state := State.IDLE

            static func make() -> Sprite2D:
            	return null

            func run() -> void:
            	state = State.RUNNING

            class Helper:
            	var value := 1
            """;
        var analysis = Cache(new InMemoryGDScriptProject().AddFile("res://hero.gd", source)).Analyze("res://hero.gd");
        NoErrors(analysis);

        var self = analysis.Tree!.GetDatatype();
        var members = analysis.GetMembers(self).Select(m => m.Name).ToList();
        Assert.Contains("state", members);
        Assert.Contains("run", members);
        Assert.Contains("Helper", members);
        Assert.Contains("texture", members);   // Sprite2D
        Assert.Contains("position", members);  // Node2D
        Assert.Contains("get_node", members);  // Node
        Assert.Contains("set_name", members);  // Node's property setter, which the class reference leaves out
        Assert.True(members.IndexOf("run") < members.IndexOf("texture"), "The script's members come before the engine's.");

        var meta = self.Copy();
        meta.IsMetaType = true;
        var statics = analysis.GetMembers(meta, staticOnly: true).Select(m => m.Name).ToList();
        Assert.Contains("MAX", statics);
        Assert.Contains("count", statics);
        Assert.Contains("make", statics);
        Assert.Contains("State", statics);
        Assert.Contains("new", statics);
        Assert.DoesNotContain("state", statics);
        Assert.DoesNotContain("run", statics);

        var enumType = analysis.GetTypeAt(At(source, "State.RUNNING"))!;
        Assert.Equal(["IDLE", "RUNNING"], analysis.GetMembers(enumType).Select(m => m.Name));

        var vector = analysis.GetMembers(new DataType { TypeKind = DataType.Kind.Builtin, BuiltinType = VariantType.Vector2 }).Select(m => m.Name).ToList();
        Assert.Contains("x", vector);
        Assert.Contains("length", vector);
        Assert.Contains("ZERO", vector);
    }

    [Fact]
    public void Scripts_use_each_other_by_class_name_and_preload()
    {
        const string player = """
            class_name Player
            extends CharacterBody2D

            var health: int = 3

            func hurt(amount: int) -> void:
            	health -= amount
            """;
        const string util = """
            static func twice(x: int) -> int:
            	return x * 2
            """;
        const string main = """
            extends Node

            const Util = preload("res://util.gd")

            func attack(target: Player) -> void:
            	target.hurt(Util.twice(1))
            	var left := target.health
            	var moved := target.velocity
            """;
        var project = new InMemoryGDScriptProject()
            .AddFile("res://player.gd", player)
            .AddFile("res://util.gd", util)
            .AddFile("res://main.gd", main);
        var cache = Cache(project);
        var analysis = cache.Analyze("res://main.gd");
        NoErrors(analysis);

        Assert.Equal("int", analysis.GetTypeAt(At(main, "health"))!.ToString());
        Assert.Equal("Vector2", analysis.GetTypeAt(At(main, "velocity"))!.ToString());
        Assert.Equal("int", analysis.GetTypeAt(At(main, "twice"))!.ToString());

        var playerSymbol = analysis.ResolveSymbolAt(At(main, "Player"))!;
        Assert.Equal(GDScriptSymbolKind.ScriptClass, playerSymbol.Kind);
        Assert.Equal("res://player.gd", playerSymbol.ScriptPath);

        var hurt = analysis.ResolveSymbolAt(At(main, "hurt"))!;
        Assert.Equal(GDScriptSymbolKind.MemberFunction, hurt.Kind);
        Assert.Equal("res://player.gd", hurt.ScriptPath);
        Assert.Equal(player.IndexOf("func hurt", StringComparison.Ordinal), hurt.Declaration!.StartOffset);

        var twice = analysis.ResolveSymbolAt(At(main, "twice"))!;
        Assert.Equal(GDScriptSymbolKind.MemberFunction, twice.Kind);
        Assert.Equal("res://util.gd", twice.ScriptPath);
        Assert.True(twice.IsStatic);

        Assert.Equal(GDScriptSymbolKind.MemberConstant, analysis.ResolveSymbolAt(At(main, "Util.twice"))!.Kind);
        Assert.Contains("res://player.gd", cache.GetDependencies("res://main.gd"));
        Assert.Contains("res://util.gd", cache.GetDependencies("res://main.gd"));

        // A member's type is checked as in Godot.
        var broken = cache.Analyze("res://main.gd", main + "\n\tvar wrong: String = target.health\n");
        Assert.Equal("Cannot assign a value of type int to variable \"wrong\" with specified type String.", Assert.Single(broken.Errors).Message);
    }

    [Fact]
    public void Inner_classes_and_extends_by_path()
    {
        const string baseScript = """
            extends Node

            class Stats:
            	var strength := 5

            func describe() -> String:
            	return "base"
            """;
        const string derived = """
            extends "res://base.gd"

            func power() -> int:
            	var stats := Stats.new()
            	return stats.strength + describe().length()
            """;
        var project = new InMemoryGDScriptProject().AddFile("res://base.gd", baseScript).AddFile("res://derived.gd", derived);
        var analysis = Cache(project).Analyze("res://derived.gd");
        NoErrors(analysis);

        var stats = analysis.ResolveSymbolAt(At(derived, "Stats"))!;
        Assert.Equal(GDScriptSymbolKind.InnerClass, stats.Kind);
        Assert.Equal("res://base.gd", stats.ScriptPath);
        Assert.Equal("int", analysis.GetTypeAt(At(derived, "strength"))!.ToString());
        Assert.Equal("res://base.gd", analysis.ResolveSymbolAt(At(derived, "describe"))!.ScriptPath);
    }

    [Fact]
    public void Autoloads_are_globals()
    {
        const string game = """
            extends Node

            var score := 0
            """;
        const string main = """
            extends Node

            func add() -> void:
            	Game.score += 1
            	var now := Game.score
            """;
        var project = new InMemoryGDScriptProject()
            .AddFile("res://game.gd", game)
            .AddFile("res://main.gd", main)
            .AddAutoload("Game", "res://game.gd");
        var analysis = Cache(project).Analyze("res://main.gd");
        NoErrors(analysis);

        var symbol = analysis.ResolveSymbolAt(At(main, "Game"))!;
        Assert.Equal(GDScriptSymbolKind.Autoload, symbol.Kind);
        Assert.Equal("res://game.gd", symbol.ScriptPath);
        Assert.Equal("int", analysis.GetTypeAt(At(main, "now := Game.score", 12))!.ToString());

        // Without the autoload the name is unknown, as in Godot.
        var without = Cache(new InMemoryGDScriptProject().AddFile("res://game.gd", game).AddFile("res://main.gd", main)).Analyze("res://main.gd");
        Assert.Contains(without.Errors, e => e.Message == "Identifier \"Game\" not declared in the current scope.");
    }

    [Fact]
    public void Scripts_that_use_each_other_resolve()
    {
        const string a = """
            class_name A

            const Other = preload("res://b.gd")
            var partner: B

            func partner_name() -> String:
            	return partner.label
            """;
        const string b = """
            class_name B

            const Other = preload("res://a.gd")
            var label := "b"
            var back: A

            func round_trip() -> String:
            	return back.partner.label
            """;
        var cache = Cache(new InMemoryGDScriptProject().AddFile("res://a.gd", a).AddFile("res://b.gd", b));

        var analysisA = cache.Analyze("res://a.gd");
        var analysisB = cache.Analyze("res://b.gd");

        NoErrors(analysisA);
        NoErrors(analysisB);
        Assert.Equal("String", analysisA.GetTypeAt(At(a, "label"))!.ToString());
        Assert.Equal("B", analysisB.GetTypeAt(At(b, "partner"))!.ToString());
    }

    [Fact]
    public void Cyclic_inheritance_is_an_error_not_a_hang()
    {
        var project = new InMemoryGDScriptProject()
            .AddFile("res://x.gd", "extends \"res://y.gd\"\n")
            .AddFile("res://y.gd", "extends \"res://x.gd\"\n");

        var analysis = Cache(project).Analyze("res://x.gd");

        Assert.NotEmpty(analysis.Errors);
    }

    [Fact]
    public void Invalidating_a_script_reads_it_again()
    {
        const string main = """
            func f(p: Player) -> int:
            	return p.jumps
            """;
        var project = new InMemoryGDScriptProject()
            .AddFile("res://player.gd", "class_name Player\n\nvar jumps := \"none\"\n")
            .AddFile("res://main.gd", main);
        var cache = Cache(project);
        Assert.Equal("Cannot return value of type \"String\" because the function return type is \"int\".", Assert.Single(cache.Analyze("res://main.gd").Errors).Message);

        project.AddFile("res://player.gd", "class_name Player\n\nvar jumps := 2\n");
        cache.Invalidate("res://player.gd");

        NoErrors(cache.Analyze("res://main.gd"));
    }

    [Fact]
    public void A_script_with_parse_errors_still_has_types()
    {
        const string source = """
            var speed := 2.5

            func f() -> void:
            	var half := speed / 2
            	var broken = (
            """;
        var analysis = Cache(new InMemoryGDScriptProject().AddFile("res://broken.gd", source)).Analyze("res://broken.gd");

        Assert.NotEmpty(analysis.Errors);
        Assert.Equal("float", analysis.GetTypeAt(At(source, "speed / 2"))!.ToString());
    }

    [Fact]
    public void Godot_warnings_follow_the_warning_settings()
    {
        const string source = """
            func f() -> void:
            	var unused := 1
            	@warning_ignore("unused_variable")
            	var ignored := 2
            """;
        var project = new InMemoryGDScriptProject().AddFile("res://w.gd", source);

        var warning = Assert.Single(Cache(project).Analyze("res://w.gd").Warnings);
        Assert.Equal("UNUSED_VARIABLE", warning.GetName());
        Assert.Equal(2, warning.StartLine);
    }
}
