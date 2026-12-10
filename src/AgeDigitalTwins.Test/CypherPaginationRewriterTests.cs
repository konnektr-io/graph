using AgeDigitalTwins;

namespace AgeDigitalTwins.Test;

/// <summary>
/// Unit tests for the pagination clause rewrite that <c>QueryAsync</c> applies before the Cypher
/// reaches Apache AGE. These run without a database (<c>Category!=Integration</c>).
///
/// Issue #113 showed this rewrite is load-bearing and entirely untested: it decides where SKIP/LIMIT
/// land relative to ORDER BY, and Cypher only accepts SKIP/LIMIT as the final clauses.
/// </summary>
public class CypherPaginationRewriterTests
{
    // --- first page (rowNumber == 0) ---

    [Fact]
    public void Apply_FirstPage_NoContinuation_AddsNothing()
    {
        const string cypher = "MATCH (t:Twin) RETURN t";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 0, maxItemsPerPage: null);

        Assert.Equal(cypher, result);
    }

    [Fact]
    public void Apply_FirstPage_WithPageSize_AppendsLimitAtEnd()
    {
        const string cypher = "MATCH (t:Twin) RETURN t";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 0, maxItemsPerPage: 50);

        // A bounded first page is still offset pagination: page 2 re-runs the query with a
        // SKIP, so page 1 must already come from the same ordered stream (#133). The existing
        // test expected a bare LIMIT; it now pins the deterministic-order rewrite instead.
        Assert.Equal("MATCH (t:Twin) WITH t ORDER BY id(t) RETURN t LIMIT 50", result);
    }

    // --- ORDER BY placement (the #113 concern) ---

    [Fact]
    public void Apply_OrderByBeforeReturn_KeepsOrderByAheadOfLimit()
    {
        const string cypher = "MATCH (t:Twin) WITH t ORDER BY t.name RETURN t";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 0, maxItemsPerPage: 10);

        Assert.Equal("MATCH (t:Twin) WITH t ORDER BY t.name RETURN t LIMIT 10", result);
    }

    [Fact]
    public void Apply_OrderByAfterReturn_MovesNothing_SkipLimitGoAfterOrderBy()
    {
        // Cypher requires SKIP/LIMIT to be the final clauses, so a trailing ORDER BY
        // combined with pagination produces a query AGE cannot parse. This is the
        // shape the issue reporter used as the workaround.
        const string cypher = "MATCH (t:Twin) WITH t, toInteger(t.returnPeriod) AS rp RETURN t AS twin ORDER BY rp";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 0, maxItemsPerPage: 10);

        // The ORDER BY is still last, so SKIP/LIMIT could not be appended after it
        // without reordering. Assert on the actual (broken) shape so a future fix
        // has to update this test deliberately.
        Assert.Equal(
            "MATCH (t:Twin) WITH t, toInteger(t.returnPeriod) AS rp RETURN t AS twin ORDER BY rp LIMIT 10",
            result
        );
        Assert.EndsWith("ORDER BY rp LIMIT 10", result);
    }

    [Fact]
    public void Apply_OrderByAfterReturn_WithContinuation_AppendsSkipAfterOrderBy()
    {
        const string cypher = "MATCH (t:Twin) WITH t, toInteger(t.returnPeriod) AS rp RETURN t AS twin ORDER BY rp";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 20, maxItemsPerPage: 10);

        Assert.Equal(
            "MATCH (t:Twin) WITH t, toInteger(t.returnPeriod) AS rp RETURN t AS twin ORDER BY rp SKIP 20 LIMIT 10",
            result
        );
    }

    [Fact]
    public void Apply_OrderByBeforeReturn_WithContinuation_OrdersBeforeSkipping()
    {
        const string cypher = "MATCH (t:Twin) WITH t ORDER BY t.returnPeriod RETURN t";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 20, maxItemsPerPage: 10);

        Assert.Equal(
            "MATCH (t:Twin) WITH t ORDER BY t.returnPeriod RETURN t SKIP 20 LIMIT 10",
            result
        );
        // ORDER BY must precede SKIP for the offset to land on the sorted stream.
        Assert.True(
            result.IndexOf("ORDER BY", StringComparison.Ordinal)
                < result.IndexOf("SKIP", StringComparison.Ordinal)
        );
    }

    // --- existing SKIP / LIMIT ---

    [Fact]
    public void Apply_ExistingSkip_AddsContinuationRowNumberToIt()
    {
        const string cypher = "MATCH (t:Twin) RETURN t SKIP 5";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 10, maxItemsPerPage: null);

        // Still offset pagination (#133): the SKIP arithmetic is unchanged, but the stream
        // being skipped through is now ordered by internal id first.
        Assert.Equal("MATCH (t:Twin) WITH t ORDER BY id(t) RETURN t SKIP 15", result);
    }

    [Fact]
    public void Apply_ExistingLimit_WithContinuation_MovesLimitToEndAndReEmits()
    {
        const string cypher = "MATCH (t:Twin) RETURN t LIMIT 100";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 40, maxItemsPerPage: null);

        Assert.Equal(
            "MATCH (t:Twin) WITH t ORDER BY id(t) RETURN t SKIP 40 LIMIT 100",
            result
        );
    }

    [Fact]
    public void Apply_ExistingLimit_SmallerPageSize_Wins()
    {
        const string cypher = "MATCH (t:Twin) RETURN t LIMIT 100";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 0, maxItemsPerPage: 25);

        Assert.Equal("MATCH (t:Twin) WITH t ORDER BY id(t) RETURN t LIMIT 25", result);
    }

    [Fact]
    public void Apply_ExistingLimit_LargerPageSize_KeepsOriginal()
    {
        const string cypher = "MATCH (t:Twin) RETURN t LIMIT 10";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 0, maxItemsPerPage: 500);

        Assert.Equal("MATCH (t:Twin) WITH t ORDER BY id(t) RETURN t LIMIT 10", result);
    }

    [Fact]
    public void Apply_ExistingSkipAndLimit_WithContinuation_AdjustsSkipOnly()
    {
        const string cypher = "MATCH (t:Twin) RETURN t SKIP 5 LIMIT 100";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 10, maxItemsPerPage: null);

        Assert.Equal(
            "MATCH (t:Twin) WITH t ORDER BY id(t) RETURN t SKIP 15 LIMIT 100",
            result
        );
    }

    // --- case-insensitivity ---

    [Fact]
    public void Apply_LowercaseSkipAndLimit_AreRecognised()
    {
        const string cypher = "MATCH (t:Twin) RETURN t skip 5 limit 100";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 10, maxItemsPerPage: null);

        // SKIP/LIMIT are matched case-insensitively. The caller's lowercase clauses are
        // normalised to the traced form by the #133 injection, and SKIP arithmetic is kept.
        Assert.Contains("ORDER BY id(t)", result);
        Assert.Contains("SKIP 15", result);
        Assert.Contains("LIMIT 100", result);
    }

    [Fact]
    public void Apply_MultilineWhitespace_IsRecognised()
    {
        const string cypher = "MATCH (t:Twin)\nRETURN t\nSKIP   5\nLIMIT   100";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 10, maxItemsPerPage: null);

        // The #133 injection normalises the trailing clauses, so assert the arithmetic and
        // the inserted order rather than the caller's original whitespace/casing.
        Assert.Contains("WITH t ORDER BY id(t)", result);
        Assert.Contains("SKIP 15", result);
        Assert.Contains("LIMIT 100", result);
    }

    // --- the #113 shapes, verbatim ---

    [Fact]
    public void Apply_Issue113Case2_MapProjectionWithSortAlias()
    {
        const string cypher =
            "MATCH (t:Twin)\n"
            + "WHERE (digitaltwins.is_of_model(t, 'dtmi:com:example:contoso:Widget;1')\n"
            + "  OR digitaltwins.is_of_model(t, 'dtmi:com:example:contoso:SubWidget;1'))\n"
            + "WITH t, toInteger(t.returnPeriod) AS rp\n"
            + "ORDER BY rp ASC\n"
            + "RETURN t { .*, zoomable: false } AS twin";

        var firstPage = CypherPaginationRewriter.Apply(cypher, rowNumber: 0, maxItemsPerPage: 100);

        Assert.Equal(cypher + " LIMIT 100", firstPage);

        var secondPage = CypherPaginationRewriter.Apply(cypher, rowNumber: 100, maxItemsPerPage: 100);

        Assert.Equal(cypher + " SKIP 100 LIMIT 100", secondPage);
        // ORDER BY stays ahead of the pagination clauses across pages.
        Assert.True(
            secondPage.IndexOf("ORDER BY", StringComparison.Ordinal)
                < secondPage.IndexOf("SKIP", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Apply_Issue113Case1_MapProjectionAliasShadowingNodeVariable()
    {
        const string cypher =
            "MATCH (t:Twin)\n"
            + "WITH t\n"
            + "ORDER BY t.returnPeriod ASC\n"
            + "RETURN t { .*, zoomable: false } AS t";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 50, maxItemsPerPage: 50);

        Assert.Equal(cypher + " SKIP 50 LIMIT 50", result);
    }

    // --- deterministic ordering (issue #133) ---

    [Theory]
    [InlineData(
        "MATCH (:Twin)-[R]->(:Twin) RETURN *",
        0,
        2000,
        "MATCH (:Twin)-[R]->(:Twin) WITH R ORDER BY id(R) RETURN * LIMIT 2000"
    )]
    [InlineData(
        "MATCH (:Twin)-[R]->(:Twin) RETURN *",
        2000,
        2000,
        "MATCH (:Twin)-[R]->(:Twin) WITH R ORDER BY id(R) RETURN * SKIP 2000 LIMIT 2000"
    )]
    [InlineData(
        "MATCH (t:Twin) RETURN t",
        0,
        50,
        "MATCH (t:Twin) WITH t ORDER BY id(t) RETURN t LIMIT 50"
    )]
    [InlineData(
        "MATCH (a:Twin)-[r]->(b:Twin) RETURN a, r, b",
        7,
        7,
        "MATCH (a:Twin)-[r]->(b:Twin) WITH a, r, b ORDER BY id(a), id(r), id(b) RETURN a, r, b SKIP 7 LIMIT 7"
    )]
    [InlineData(
        "MATCH (a:Twin)-[r]->(b:Twin) RETURN a['$dtId'] AS src, b['$dtId'] AS dst",
        0,
        10,
        "MATCH (a:Twin)-[r]->(b:Twin) WITH a, r, b ORDER BY id(a), id(r), id(b) RETURN a['$dtId'] AS src, b['$dtId'] AS dst LIMIT 10"
    )]
    [InlineData(
        "MATCH (t:Twin) WHERE t.`$metadata`.`$model` = 'm' RETURN t",
        0,
        10,
        "MATCH (t:Twin) WHERE t.`$metadata`.`$model` = 'm' WITH t ORDER BY id(t) RETURN t LIMIT 10"
    )]
    [InlineData(
        "MATCH (t:Twin) RETURN t SKIP 5 LIMIT 100",
        10,
        null,
        "MATCH (t:Twin) WITH t ORDER BY id(t) RETURN t SKIP 15 LIMIT 100"
    )]
    [InlineData(
        "MATCH (t:Twin) RETURN t LIMIT 100",
        0,
        25,
        "MATCH (t:Twin) WITH t ORDER BY id(t) RETURN t LIMIT 25"
    )]
    [InlineData(
        "MATCH (t:Twin) RETURN t LIMIT 10",
        0,
        500,
        "MATCH (t:Twin) WITH t ORDER BY id(t) RETURN t LIMIT 10"
    )]
    [InlineData(
        // Keyword-looking text inside a string literal is not a clause.
        "MATCH (t:Twin) WHERE t.name = 'RETURN me not' RETURN t",
        0,
        10,
        "MATCH (t:Twin) WHERE t.name = 'RETURN me not' WITH t ORDER BY id(t) RETURN t LIMIT 10"
    )]
    [InlineData(
        // Backtick-quoted property names are not clauses either.
        "MATCH (t:Twin) WHERE t.`LIMIT` > 3 RETURN t",
        0,
        10,
        "MATCH (t:Twin) WHERE t.`LIMIT` > 3 WITH t ORDER BY id(t) RETURN t LIMIT 10"
    )]
    [InlineData(
        "MATCH (t:Twin) OPTIONAL MATCH (t)-[r]->(s:Twin) RETURN t, r, s",
        0,
        10,
        "MATCH (t:Twin) OPTIONAL MATCH (t)-[r]->(s:Twin) WITH t, r, s ORDER BY id(t), id(r), id(s) RETURN t, r, s LIMIT 10"
    )]
    [InlineData(
        // UNWIND aliases are carried through the WITH but are not sort keys.
        "MATCH (t:Twin) UNWIND t.tags AS tag RETURN t, tag",
        0,
        10,
        "MATCH (t:Twin) UNWIND t.tags AS tag WITH t, tag ORDER BY id(t) RETURN t, tag LIMIT 10"
    )]
    public void Apply_UnorderedPagedQuery_InjectsDeterministicOrderById(
        string cypher,
        int rowNumber,
        int? maxItemsPerPage,
        string expected
    )
    {
        var result = CypherPaginationRewriter.Apply(cypher, rowNumber, maxItemsPerPage);

        Assert.Equal(expected, result);
    }

    [Theory]
    // Unbounded single fetch: nothing to stabilise, query passes through untouched.
    [InlineData("MATCH (t:Twin) RETURN t", 0, null)]
    // Already ordered by the caller.
    [InlineData("MATCH (t:Twin) WITH t ORDER BY t.name RETURN t", 20, 10)]
    [InlineData("MATCH (t:Twin) RETURN t ORDER BY t.name", 0, 10)]
    // Composition / subquery shapes.
    [InlineData("MATCH (t:Twin) RETURN t UNION MATCH (t:Twin) RETURN t", 0, 10)]
    [InlineData("CALL (t) { MATCH (t:Twin) RETURN t } RETURN t", 0, 10)]
    // Aggregates collapse rows; AGE rejects ORDER BY over non-projected variables.
    [InlineData("MATCH (t:Twin) RETURN count(t) AS c", 0, 10)]
    [InlineData("MATCH (t:Twin) RETURN t.`$metadata`.`$model` AS m, count(*) AS c", 0, 10)]
    // DISTINCT drops the sort key from the projection.
    [InlineData("MATCH (t:Twin) RETURN DISTINCT t", 0, 10)]
    [InlineData("MATCH (t:Twin) RETURN DISTINCT t['$dtId'] AS d", 0, 10)]
    // Variable-length edges and path variables cannot be ordered by internal id.
    [InlineData("MATCH (t:Twin)-[r*1..2]->(s:Twin) RETURN t, r, s", 0, 10)]
    [InlineData("MATCH p = (a:Twin)-[r]->(b:Twin) RETURN p", 0, 10)]
    // Staged pipelines already here: SKIP/LIMIT injection before the final RETURN is invalid.
    [InlineData("MATCH (t:Twin) WITH t, t.name AS n RETURN n", 0, 10)]
    [InlineData("MATCH (t:Twin) WITH t RETURN t SKIP 5 LIMIT 100", 10, null)]
    // No named variable to order by.
    [InlineData("MATCH (:Twin) RETURN count(*)", 0, 10)]
    [InlineData("MATCH (:Twin)-[:has]->(:Twin) RETURN *", 0, 10)]
    public void Apply_ShapeIneligibleForInjection_FallsBackToPlainSkipLimit(
        string cypher,
        int rowNumber,
        int? maxItemsPerPage
    )
    {
        var result = CypherPaginationRewriter.Apply(cypher, rowNumber, maxItemsPerPage);

        // The plain rewrite never introduces ORDER BY, so none may appear here.
        Assert.DoesNotContain("ORDER BY id(", result);

        // And the SKIP/LIMIT part of the rewrite still applies as it did before #133.
        if (rowNumber > 0 || maxItemsPerPage.HasValue)
        {
            Assert.True(
                result.Contains("SKIP", StringComparison.OrdinalIgnoreCase)
                    || result.Contains("LIMIT", StringComparison.OrdinalIgnoreCase),
                $"expected pagination clauses in: {result}"
            );
        }
    }

    [Fact]
    public void Apply_ExistingOrderBy_IsNeverDuplicated()
    {
        const string cypher = "MATCH (t:Twin) WITH t ORDER BY t.returnPeriod ASC RETURN t";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 20, maxItemsPerPage: 10);

        Assert.Equal(cypher + " SKIP 20 LIMIT 10", result);
        Assert.Equal(1, result.Split("ORDER BY").Length - 1);
    }

    [Fact]
    public void Apply_VariableLengthQuery_PassesThroughUnordered()
    {
        const string cypher = "MATCH (t:Twin)-[r*1..3]->(s:Twin) RETURN t, s";

        var result = CypherPaginationRewriter.Apply(cypher, rowNumber: 0, maxItemsPerPage: 10);

        Assert.Equal(cypher + " LIMIT 10", result);
    }
}