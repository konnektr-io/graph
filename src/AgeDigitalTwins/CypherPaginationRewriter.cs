using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AgeDigitalTwins;

/// <summary>
/// Pure rewriting of a Cypher query for keyset-free offset pagination.
///
/// This logic used to live inline in <see cref="AgeDigitalTwinsClient.QueryAsync{T}"/>, where it
/// could only be exercised against a live AGE database. It is extracted here so the rewrite is
/// unit-testable: the clauses this produces are what Apache AGE actually receives, and the
/// ordering of <c>ORDER BY</c> / <c>SKIP</c> / <c>LIMIT</c> is significant (issue #113).
///
/// Deterministic ordering (issue #133): offset pagination over an unordered scan is not stable —
/// the database may plan <c>LIMIT n</c> and <c>SKIP n LIMIT n</c> differently, so pages overlap
/// and skip rows while the total row count stays correct. When pagination applies and the query
/// carries no <c>ORDER BY</c> of its own, the rewrite therefore injects one over the internal
/// vertex/edge ids of every variable the <c>MATCH</c> binds, e.g.
/// <c>MATCH (:Twin)-[R]-&gt;(:Twin) RETURN *</c> becomes
/// <c>MATCH (:Twin)-[R]-&gt;(:Twin) WITH R ORDER BY id(R) RETURN * SKIP … LIMIT …</c>.
/// The ids are unique per row, so the composite key is a total order. This was verified against
/// Apache AGE 1.6.0, 1.7.0 and 1.8.0 (see DeterministicPaginationTests).
/// </summary>
/// <remarks>
/// Injection is deliberately conservative: it only applies to a single-stage query (one
/// top-level <c>RETURN</c>, no preceding <c>WITH</c>, <c>UNION</c> or <c>CALL</c>, no aggregates
/// or <c>DISTINCT</c> in the final projection, no variable-length edges or path variables) whose
/// pattern variables can be named in a <c>WITH</c>. Anything else falls back to the plain
/// SKIP/LIMIT rewrite, preserving the previous behaviour byte-for-byte. Variables are carried
/// under their original names: AGE does not resolve renamed <c>WITH t AS twin</c> aliases inside
/// <c>ORDER BY</c> ("could not find rte"), so the rewrite never renames.
/// </remarks>
internal static partial class CypherPaginationRewriter
{
    /// <summary>
    /// Applies the pagination clause to <paramref name="cypher"/>.
    /// </summary>
    /// <param name="cypher">The Cypher query to rewrite.</param>
    /// <param name="rowNumber">
    /// The number of rows already consumed, taken from the continuation token. 0 for the first page.
    /// </param>
    /// <param name="maxItemsPerPage">The page size hint, or null to leave the query unbounded.</param>
    /// <returns>The rewritten Cypher query.</returns>
    public static string Apply(string cypher, int rowNumber, int? maxItemsPerPage)
    {
        ArgumentNullException.ThrowIfNull(cypher);

        if (TryApplyDeterministicOrder(cypher, rowNumber, maxItemsPerPage, out var rewritten))
        {
            return rewritten;
        }

        var limitMatch = LimitRegex().Match(cypher);
        var skipMatch = SkipRegex().Match(cypher);

        if (skipMatch.Success)
        {
            // An explicit SKIP in the query acts as the base offset; the continuation
            // token's row count is added on top of it.
            int existingSkip = int.Parse(skipMatch.Groups[1].Value);
            int newSkip = existingSkip + rowNumber;
            cypher = SkipRegex().Replace(cypher, $"SKIP {newSkip}");
        }
        else if (limitMatch.Success && rowNumber > 0)
        {
            // The query already carries a LIMIT and we are fetching a later page: drop the
            // original clause (it may sit anywhere in the text) and re-emit SKIP + LIMIT at
            // the very end, which is the only position Cypher accepts them in.
            cypher = LimitRegex().Replace(cypher, "").TrimEnd();

            cypher += $" SKIP {rowNumber} LIMIT {limitMatch.Groups[1].Value}";
        }
        else if (rowNumber > 0)
        {
            cypher += $" SKIP {rowNumber}";
        }

        if (limitMatch.Success)
        {
            int existingLimit = int.Parse(limitMatch.Groups[1].Value);
            if (maxItemsPerPage.HasValue && maxItemsPerPage.Value < existingLimit)
            {
                cypher = LimitRegex().Replace(cypher, $"LIMIT {maxItemsPerPage.Value}");
            }
        }
        else if (maxItemsPerPage.HasValue)
        {
            cypher += $" LIMIT {maxItemsPerPage.Value}";
        }

        return cypher;
    }

    /// <summary>
    /// Rewrites a paginated, unordered query into <c>… WITH &lt;vars&gt; ORDER BY id(&lt;vars&gt;)
    /// RETURN … SKIP … LIMIT …</c>. Returns false — leaving the caller to apply the plain
    /// SKIP/LIMIT rewrite — when pagination does not apply (first page, unbounded) or the query
    /// shape is not one the injection is proven safe for. See the class remarks.
    /// </summary>
    private static bool TryApplyDeterministicOrder(
        string cypher,
        int rowNumber,
        int? maxItemsPerPage,
        out string rewritten
    )
    {
        rewritten = cypher;

        // A single unbounded fetch returns every matching row regardless of order; imposing a
        // sort there would only change which rows a bare LIMIT picks, so leave it alone.
        if (rowNumber == 0 && !maxItemsPerPage.HasValue)
        {
            return false;
        }

        var clauses = ScanClauses(cypher);
        var returns = clauses.Where(c => c.Keyword == "RETURN").ToList();
        if (returns.Count != 1)
        {
            return false;
        }
        var ret = returns[0];
        int retIndex = clauses.IndexOf(ret);

        // Anything that already orders the result, composes several result sets, or runs
        // subqueries is the caller's business; the SKIP/LIMIT rewrite handles those as before.
        if (
            clauses.Any(c =>
                c.Keyword is "ORDER" or "UNION" or "CALL" or "CREATE" or "MERGE" or "DELETE"
                    or "DETACH" or "SET" or "REMOVE" or "FOREACH"
            )
        )
        {
            return false;
        }

        // A WITH before the final RETURN means the projection pipeline is already staged
        // (renamed/dropped variables, earlier aggregation). Injecting WITH/ORDER BY between
        // that WITH and the RETURN would be mid-query, which Cypher does not allow either.
        // SKIP/LIMIT after the RETURN are fine — they stay trailing and are handled below.
        if (
            clauses.Any(c =>
                c.Start < ret.Start && c.Keyword is "WITH" or "SKIP" or "LIMIT"
            )
        )
        {
            return false;
        }

        string Segment(int index) =>
            cypher[
                clauses[index].KeywordEnd
                ..(index + 1 < clauses.Count ? clauses[index + 1].Start : cypher.Length)
            ];

        var carry = new List<string>();
        var keys = new List<string>();
        void AddVariable(string name, bool isSortKey)
        {
            if (!carry.Contains(name, StringComparer.Ordinal))
            {
                carry.Add(name);
            }
            if (isSortKey && !keys.Contains(name, StringComparer.Ordinal))
            {
                keys.Add(name);
            }
        }

        for (int i = 0; i < retIndex; i++)
        {
            var clause = clauses[i];
            var segment = Segment(i);
            if (clause.Keyword is "MATCH" or "OPTIONAL")
            {
                // Variable-length edge variables are lists (id() is meaningless on them) and a
                // path variable can differ between rows that share every endpoint id — neither
                // can be ordered by internal id, so bail out rather than sort incorrectly.
                if (VariableLengthRegex().IsMatch(segment) || PathVariableRegex().IsMatch(segment))
                {
                    return false;
                }

                var found = new List<(int Position, string Name)>();
                foreach (Match m in NodeVariableRegex().Matches(segment))
                {
                    found.Add((m.Index, m.Groups[1].Value));
                }
                foreach (Match m in EdgeVariableRegex().Matches(segment))
                {
                    found.Add((m.Index, m.Groups[1].Value));
                }
                foreach (var f in found.OrderBy(f => f.Position))
                {
                    AddVariable(f.Name, isSortKey: true);
                }
            }
            else if (clause.Keyword == "UNWIND")
            {
                var m = UnwindAliasRegex().Match(segment);
                if (m.Success)
                {
                    // Carried through the WITH so the final projection still sees it, but it is
                    // a scalar list element — never a sort key.
                    AddVariable(m.Groups[1].Value, isSortKey: false);
                }
            }
        }

        if (keys.Count == 0)
        {
            // No named node/edge variable to order by (e.g. an anonymous pattern). Ordering
            // cannot be synthesized safely, so keep the previous behaviour.
            return false;
        }

        int returnSegmentEnd =
            retIndex + 1 < clauses.Count ? clauses[retIndex + 1].Start : cypher.Length;
        var returnSegment = cypher[ret.KeywordEnd..returnSegmentEnd];
        if (AggregateRegex().IsMatch(returnSegment) || DistinctRegex().IsMatch(returnSegment))
        {
            // Aggregates collapse rows and DISTINCT drops the sort keys from the projection;
            // AGE rejects ORDER BY over a non-projected variable for both. Leave them alone.
            return false;
        }

        int existingSkip = 0;
        int? existingLimit = null;
        for (int i = retIndex + 1; i < clauses.Count; i++)
        {
            // Take the text from the keyword itself — the segment helper starts after it,
            // and the SKIP/LIMIT regexes expect the keyword to be present.
            var tailEnd =
                i + 1 < clauses.Count ? clauses[i + 1].Start : cypher.Length;
            var tail = cypher[clauses[i].Start..tailEnd];
            if (clauses[i].Keyword == "SKIP")
            {
                if (existingSkip != 0)
                {
                    return false;
                }
                var m = SkipRegex().Match(tail);
                if (!m.Success)
                {
                    return false;
                }
                existingSkip = int.Parse(m.Groups[1].Value);
            }
            else if (clauses[i].Keyword == "LIMIT")
            {
                if (existingLimit.HasValue)
                {
                    return false;
                }
                var m = LimitRegex().Match(tail);
                if (!m.Success)
                {
                    return false;
                }
                existingLimit = int.Parse(m.Groups[1].Value);
            }
            else
            {
                return false;
            }
        }

        // Mirror the plain rewrite's arithmetic exactly: the caller's SKIP is the base offset,
        // the continuation row count stacks on top, and a smaller page size wins over the
        // query's own LIMIT.
        int newSkip = existingSkip + rowNumber;
        int? effectiveLimit = existingLimit.HasValue
            ? (maxItemsPerPage.HasValue && maxItemsPerPage.Value < existingLimit.Value
                ? maxItemsPerPage
                : existingLimit)
            : maxItemsPerPage;

        var prefix = cypher[..ret.Start].TrimEnd();
        var returnText = cypher[ret.Start..returnSegmentEnd].TrimEnd();
        if (returnText.EndsWith(';'))
        {
            returnText = returnText[..^1].TrimEnd();
        }

        var orderBy = string.Join(", ", keys.Select(k => $"id({k})"));
        rewritten =
            $"{prefix} WITH {string.Join(", ", carry)} ORDER BY {orderBy} {returnText}"
            + (newSkip > 0 ? $" SKIP {newSkip}" : "")
            + (effectiveLimit.HasValue ? $" LIMIT {effectiveLimit.Value}" : "");
        return true;
    }

    private sealed record Clause(string Keyword, int Start, int KeywordEnd);

    private static readonly HashSet<string> ClauseKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "MATCH",
        "OPTIONAL",
        "UNWIND",
        "WITH",
        "WHERE",
        "RETURN",
        "ORDER",
        "SKIP",
        "LIMIT",
        "UNION",
        "CALL",
        "CREATE",
        "MERGE",
        "DELETE",
        "DETACH",
        "SET",
        "REMOVE",
        "FOREACH",
    };

    /// <summary>
    /// Finds clause keywords at bracket depth zero, outside string literals and backtick
    /// identifiers. Deliberately a scanner rather than a regex so that, say, a literal
    /// <c>'RETURN me'</c> in a WHERE string cannot masquerade as the projection clause.
    /// </summary>
    private static List<Clause> ScanClauses(string text)
    {
        var clauses = new List<Clause>();
        int paren = 0, bracket = 0, brace = 0;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];

            if (c is '\'' or '"')
            {
                char quote = c;
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '\\')
                    {
                        i += 2;
                        continue;
                    }
                    if (text[i] == quote)
                    {
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }

            if (c == '`')
            {
                i++;
                while (i < text.Length && text[i] != '`')
                {
                    i++;
                }
                i++;
                continue;
            }

            switch (c)
            {
                case '(':
                    paren++;
                    break;
                case ')':
                    paren = Math.Max(0, paren - 1);
                    break;
                case '[':
                    bracket++;
                    break;
                case ']':
                    bracket = Math.Max(0, bracket - 1);
                    break;
                case '{':
                    brace++;
                    break;
                case '}':
                    brace = Math.Max(0, brace - 1);
                    break;
                default:
                    if (
                        paren == 0
                        && bracket == 0
                        && brace == 0
                        && (char.IsLetter(c) || c == '_')
                        && !IsWordCharBefore(text, i)
                    )
                    {
                        int j = i + 1;
                        while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] == '_'))
                        {
                            j++;
                        }
                        var word = text[i..j];
                        if (ClauseKeywords.Contains(word))
                        {
                            clauses.Add(new Clause(word.ToUpperInvariant(), i, j));
                        }
                        i = j;
                        continue;
                    }
                    break;
            }
            i++;
        }
        return clauses;
    }

    // A keyword glued to a preceding word character, '.' or '$' is part of an identifier or a
    // $parameter (e.g. t.returnPeriod, $limit), not a clause.
    private static bool IsWordCharBefore(string text, int index) =>
        index > 0
        && (char.IsLetterOrDigit(text[index - 1]) || text[index - 1] is '_' or '.' or '$');

    [GeneratedRegex(
        @"SKIP\s+(\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex SkipRegex();

    [GeneratedRegex(
        @"LIMIT\s+(\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex LimitRegex();

    // (t:Twin), (t {...}), (t) — but not function calls: the variable must be followed by a
    // label, property map or the closing paren, never by another '(' or ',' + expression.
    [GeneratedRegex(
        @"\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*(?=[\s:\)\{])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    )]
    private static partial Regex NodeVariableRegex();

    // -[rel:...]->, <-[rel]-, -[rel]-> — the bracket must hang off a relationship arrow, which
    // keeps list literals in property maps from being mistaken for edge variables.
    [GeneratedRegex(
        @"(?:<-|-)\[\s*([A-Za-z_][A-Za-z0-9_]*)\s*(?=[\s:\]])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    )]
    private static partial Regex EdgeVariableRegex();

    [GeneratedRegex(
        @"\[[^\]]*\*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    )]
    private static partial Regex VariableLengthRegex();

    // p = (a)-[r]->(b) — a path variable.
    [GeneratedRegex(
        @"(?:^|[^\w.])([A-Za-z_][A-Za-z0-9_]*)\s*=\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    )]
    private static partial Regex PathVariableRegex();

    [GeneratedRegex(
        @"\bAS\s+([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex UnwindAliasRegex();

    [GeneratedRegex(
        @"\b(count|sum|avg|min|max|collect)\s*\(",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex AggregateRegex();

    [GeneratedRegex(
        @"\bDISTINCT\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex DistinctRegex();
}
