namespace Codalus.Workbench.Packages;

/// <summary>
/// Checks a package's SPDX licence expression against the allowed licences (M82): <c>OR</c> needs one side, <c>AND</c>
/// both, and <c>AND</c> binds tighter. A licence with an exception (<c>GPL-2.0-only WITH Classpath-exception-2.0</c>) is
/// allowed when it's listed with it, or without: an exception only adds permissions. An expression that can't be read isn't
/// allowed.
/// </summary>
public static class LicenseExpression
{
    /// <summary>The licences an expression names, each with its exception when it has one.</summary>
    public static IEnumerable<string> Licenses(string expression)
    {
        var tokens = Tokens(expression);
        for (var i = 0; i < tokens.Length; i++)
        {
            if (IsKeyword(tokens[i]))
            {
                continue;
            }

            if (i + 2 < tokens.Length && tokens[i + 1].Equals("WITH", StringComparison.OrdinalIgnoreCase))
            {
                yield return $"{tokens[i]} WITH {tokens[i + 2]}";
                i += 2;
            }
            else
            {
                yield return tokens[i];
            }
        }
    }

    private static string[] Tokens(string expression) =>
        expression.Replace("(", " ( ", StringComparison.Ordinal).Replace(")", " ) ", StringComparison.Ordinal)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool IsKeyword(string token) => token is "(" or ")" || token.ToUpperInvariant() is "AND" or "OR" or "WITH";

    public static bool IsAllowed(string expression, IReadOnlyCollection<string> allowed)
    {
        var tokens = Tokens(expression);
        var position = 0;
        return Or() is true && position == tokens.Length;

        bool Next(string keyword)
        {
            var found = position < tokens.Length && tokens[position].Equals(keyword, StringComparison.OrdinalIgnoreCase);
            position += found ? 1 : 0;
            return found;
        }

        // null: not an expression.
        bool? Or()
        {
            var result = And();
            while (result is not null && Next("OR"))
            {
                result = And() is { } right ? result.Value || right : null;
            }

            return result;
        }

        bool? And()
        {
            var result = Term();
            while (result is not null && Next("AND"))
            {
                result = Term() is { } right ? result.Value && right : null;
            }

            return result;
        }

        bool? Term()
        {
            if (Next("("))
            {
                return Or() is { } inner && Next(")") ? inner : null;
            }

            if (position >= tokens.Length || IsKeyword(tokens[position]))
            {
                return null;
            }

            var license = tokens[position++];
            if (!Next("WITH"))
            {
                return IsListed(license);
            }

            return position < tokens.Length && !IsKeyword(tokens[position]) ? IsListed($"{license} WITH {tokens[position++]}") || IsListed(license) : null;
        }

        bool IsListed(string license) => allowed.Contains(license, StringComparer.OrdinalIgnoreCase);
    }
}
