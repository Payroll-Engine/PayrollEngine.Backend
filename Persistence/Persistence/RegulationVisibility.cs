using PayrollEngine.Persistence.DbSchema;

namespace PayrollEngine.Persistence;

/// <summary>Regulations visible to a tenant: its own regulations and the shared regulations it consumes</summary>
public static class RegulationVisibility
{
    private const string ShareAlias = "VisibleShare";
    private const string ProviderAlias = "VisibleProvider";

    /// <summary>
    /// Restrict a query on the regulation table, or on a query joining it, to the regulations visible to a tenant
    /// </summary>
    /// <remarks>A shared regulation of another tenant is visible only with a regulation share for the tenant.
    /// The share is matched by the regulation name, so one share covers all valid-from versions of the
    /// provider regulation, as in the derived regulations of a payroll (GetDerivedRegulations).
    /// <para>Deliberately wider than the payroll layer resolution: GetDerivedRegulations (and the GetDerived*
    /// procedures) take only shares with the isolation level Write (3) or higher as payroll layers, because a
    /// share below Write is not a layer. A consumer with a Consolidation share still has to see the provider
    /// regulation: the consolidation queries resolve the shares of the tenant from the Consolidation level on
    /// (GetConsumerSharesAsync), and a tenant resolves a shared regulation by name. A minimum level in this
    /// condition would hide the regulations of these shares. Visibility is a read permission; whether a
    /// regulation acts as a payroll layer stays with the layer resolution.</para>
    /// <para>The consumer division of a share is not part of the condition either: the derived regulations
    /// ignore it too, and the tenant is the unit of authorization of the tenant routes.</para></remarks>
    /// <param name="query">The query, selecting from or joining the regulation table</param>
    /// <param name="tenantId">The tenant id</param>
    /// <returns>The restricted query</returns>
    public static SqlKata.Query WhereRegulationVisibleTo(this SqlKata.Query query, int tenantId) =>
        query.Where(visible => visible
            .Where(RegulationColumnName(RegulationColumn.TenantId), tenantId)
            .OrWhere(shared => shared
                .Where(RegulationColumnName(RegulationColumn.SharedRegulation), true)
                .WhereExists(share => share
                    .From($"{Tables.RegulationShare} as {ShareAlias}")
                    .Join($"{Tables.Regulation} as {ProviderAlias}",
                        $"{ProviderAlias}.{ObjectColumn.Id}",
                        $"{ShareAlias}.ProviderRegulationId")
                    .WhereColumns($"{ShareAlias}.ProviderTenantId", "=",
                        RegulationColumnName(RegulationColumn.TenantId))
                    .WhereColumns($"{ProviderAlias}.{RegulationColumn.Name}", "=",
                        RegulationColumnName(RegulationColumn.Name))
                    .Where($"{ShareAlias}.ConsumerTenantId", tenantId))));

    /// <summary>
    /// Count query of a regulation visible to a tenant, see <see cref="WhereRegulationVisibleTo"/>
    /// </summary>
    /// <param name="tenantId">The tenant id</param>
    /// <param name="regulationId">The regulation id</param>
    /// <returns>The count query, counting one for a visible regulation</returns>
    public static SqlKata.Query NewVisibleRegulationCountQuery(int tenantId, int regulationId) =>
        DbQueryFactory.NewCountQuery(Tables.Regulation)
            .Where(RegulationColumnName(ObjectColumn.Id), regulationId)
            .WhereRegulationVisibleTo(tenantId);

    private static string RegulationColumnName(string columnName) =>
        $"{Tables.Regulation}.{columnName}";
}
