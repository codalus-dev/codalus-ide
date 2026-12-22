using Codalus.Data.Protocol;

namespace Codalus.Data.Host.Engines;

/// <summary>MongoDB's plans (ADR 0037), beside the other engines' in <see cref="Plans"/>.</summary>
internal static class MongoPlans
{
    /// <summary>
    /// MongoDB's <c>explain</c>: the winning plan's stages (<c>queryPlanner.winningPlan</c>, or its <c>queryPlan</c> on
    /// the slot-based engine), or with <c>executionStats</c> the stages as they ran, each with the documents it returned
    /// (<c>nReturned</c>). An aggregate's <c>stages</c> are a chain, the first stage's <c>$cursor</c> holding its query's
    /// plan.
    /// </summary>
    public static PlanNode[] Mongo(MongoDB.Bson.BsonDocument explained)
    {
        static MongoDB.Bson.BsonDocument? Doc(MongoDB.Bson.BsonDocument d, string name) =>
            d.TryGetValue(name, out var value) && value is MongoDB.Bson.BsonDocument child ? child : null;

        static PlanNode? Query(MongoDB.Bson.BsonDocument d)
        {
            if (Doc(d, "executionStats") is { } stats && Doc(stats, "executionStages") is { } ran)
            {
                return Stage(ran);
            }

            return Doc(d, "queryPlanner") is { } planner && Doc(planner, "winningPlan") is { } winning
                ? Stage(Doc(winning, "queryPlan") ?? winning)
                : null;
        }

        static PlanNode Stage(MongoDB.Bson.BsonDocument d)
        {
            var children = new List<PlanNode>();
            foreach (var name in new[] { "inputStage", "outerStage", "innerStage", "thenStage", "elseStage" })
            {
                if (Doc(d, name) is { } child)
                {
                    children.Add(Stage(child));
                }
            }

            if (d.TryGetValue("inputStages", out var inputs) && inputs is MongoDB.Bson.BsonArray many)
            {
                children.AddRange(many.OfType<MongoDB.Bson.BsonDocument>().Select(Stage));
            }

            var detail = string.Join(" · ", new[]
            {
                d.TryGetValue("indexName", out var index) ? index.ToString() : null,
                Doc(d, "keyPattern") is { } keys ? MongoEngineText(keys) : null,
                Doc(d, "filter") is { ElementCount: > 0 } filter ? MongoEngineText(filter) : null,
                d.TryGetValue("docsExamined", out var docs) ? $"{docs} documents examined" : null,
                d.TryGetValue("keysExamined", out var examined) ? $"{examined} keys examined" : null,
            }.Where(t => t is { Length: > 0 }));
            double? returned = d.TryGetValue("nReturned", out var n) && n.IsNumeric ? n.ToDouble() : null;
            return new PlanNode(d.GetValue("stage", "STAGE").ToString() ?? "STAGE", detail.Length == 0 ? null : Plans.Shorten(detail), null, returned, null, null, [.. children]);
        }

        if (explained.TryGetValue("stages", out var stagesValue) && stagesValue is MongoDB.Bson.BsonArray stages)
        {
            PlanNode? below = null;
            foreach (var stage in stages.OfType<MongoDB.Bson.BsonDocument>())
            {
                var element = stage.GetElement(0);
                var node = element.Name == "$cursor" && element.Value is MongoDB.Bson.BsonDocument cursor && Query(cursor) is { } query
                    ? query
                    : new PlanNode(element.Name, Plans.Shorten(MongoEngineText(element.Value)), null, stage.TryGetValue("nReturned", out var r) && r.IsNumeric ? r.ToDouble() : null, null, null, below is null ? [] : [below]);
                below = node;
            }

            return below is null ? [] : [below];
        }

        return Query(explained) is { } root ? [root] : [];
    }

    private static string MongoEngineText(MongoDB.Bson.BsonValue value) => MongoShell.Write(value);
}
