using System.Linq;
using SqlKata.Compilers;
using Xunit;
using PayrollEngine.Persistence.DbQuery.Tests.Infrastructure;
using DomainQuery = PayrollEngine.Query;

namespace PayrollEngine.Persistence.DbQuery.Tests;

/// <summary>
/// Tests for the regulation visibility of a tenant: own regulations and shared regulations
/// with a regulation share for the tenant. A shared regulation without a share must stay invisible,
/// otherwise an exchange import into a new tenant finds the provider regulation and writes into it.
/// </summary>
public class RegulationVisibilityTests
{
    private const int TenantId = 42;
    private static readonly SqlServerCompiler SqlServer = new();
    private static readonly MySqlCompiler MySql = new();

    private static SqlKata.Query RegulationQuery(string filter = null) =>
        DbQueryFactory.NewQuery<TestEntity>(null!, "Regulation", new DomainQuery { Filter = filter })
            .WhereRegulationVisibleTo(TenantId);

    [Fact]
    public void Own_regulations_are_selected_by_the_tenant()
    {
        var sql = SqlServer.Compile(RegulationQuery()).Sql;

        Assert.Contains("[Regulation].[TenantId] = @p0", sql);
    }

    [Fact]
    public void A_shared_regulation_needs_a_share_for_the_tenant()
    {
        var result = SqlServer.Compile(RegulationQuery());

        Assert.Contains("OR ([Regulation].[SharedRegulation] = cast(1 as bit) AND EXISTS (", result.Sql);
        Assert.Contains("FROM [RegulationShare] AS [VisibleShare]", result.Sql);
        Assert.Contains("[VisibleShare].[ConsumerTenantId] = @p1", result.Sql);
        Assert.Equal(2, result.Bindings.Count(x => Equals(x, TenantId)));
    }

    [Fact]
    public void The_share_covers_all_versions_of_the_provider_regulation()
    {
        var sql = SqlServer.Compile(RegulationQuery()).Sql;

        Assert.Contains("INNER JOIN [Regulation] AS [VisibleProvider] ON [VisibleProvider].[Id] = [VisibleShare].[ProviderRegulationId]", sql);
        Assert.Contains("[VisibleProvider].[Name] = [Regulation].[Name]", sql);
        Assert.Contains("[VisibleShare].[ProviderTenantId] = [Regulation].[TenantId]", sql);
    }

    [Fact]
    public void A_name_filter_applies_to_own_and_shared_regulations()
    {
        var sql = SqlServer.Compile(RegulationQuery("Name eq 'Example.Regulation'")).Sql;

        var where = sql[sql.IndexOf("WHERE", System.StringComparison.Ordinal)..];
        Assert.StartsWith("WHERE [Name] = @p0 AND ([Regulation].[TenantId] = @p1 OR (", where);
    }

    [Fact]
    public void MySql_uses_the_same_visibility()
    {
        var sql = MySql.Compile(RegulationQuery()).Sql;

        Assert.Contains("`Regulation`.`TenantId` = @p0", sql);
        Assert.Contains("FROM `RegulationShare` AS `VisibleShare`", sql);
        Assert.Contains("`VisibleProvider`.`Name` = `Regulation`.`Name`", sql);
    }
}
