using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using PayrollEngine.Domain.Model;
using PayrollEngine.Domain.Model.Repository;
using PayrollEngine.Persistence.DbQuery;
using PayrollEngine.Persistence.DbSchema;
using PayrollEngine.Serialization;

namespace PayrollEngine.Persistence;

public class RegulationRepository() : ChildDomainRepository<Regulation>(Tables.Regulation,
    RegulationColumn.TenantId), IRegulationRepository
{
    /// <inheritdoc />
    /// Cross-tenant regulation access: also return the shared regulations the tenant consumes
    /// through a RegulationShare, so a consumer can resolve them by name
    /// (e.g. Payroll Console Report command, regulation-by-name lookup in ReportCommand).
    /// A shared regulation without a share for the tenant stays invisible: an exchange import into
    /// another tenant would otherwise find it and write into the provider tenant.
    ///
    /// Correct parenthesization: WHERE [OData filters] AND (TenantId=@parentId OR [shared with share])
    public override async Task<IEnumerable<Regulation>> QueryAsync(IDbContext context, int parentId, Query query = null)
    {
        // Build base query with OData filters but WITHOUT the parent TenantId filter
        var dbQuery = DbQueryFactory.NewQuery<Regulation>(context, TableName, query);
        dbQuery.WhereRegulationVisibleTo(parentId);

        var compileQuery = CompileQuery(dbQuery, context);
        var items = (await QueryAsync<Regulation>(context, compileQuery)).ToList();
        await OnRetrieved(context, parentId, items);
        return items;
    }

    /// <inheritdoc />
    /// The count covers the same regulations as <see cref="QueryAsync"/>: the own and the shared regulations
    /// the tenant consumes, so the count of a paged query matches the list.
    public override async Task<long> QueryCountAsync(IDbContext context, int parentId, Query query = null)
    {
        if (parentId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(parentId));
        }

        // build the count query with OData filters but WITHOUT the parent TenantId filter
        var dbQuery = DbQueryFactory.NewQuery<Regulation>(context, TableName, query, QueryMode.ItemCount);
        dbQuery.WhereRegulationVisibleTo(parentId);

        var compileQuery = CompileQuery(dbQuery, context);
        return await QuerySingleAsync<long>(context, compileQuery);
    }

    /// <inheritdoc />
    public async Task<bool> IsVisibleAsync(IDbContext context, int tenantId, int regulationId)
    {
        if (tenantId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tenantId));
        }
        if (regulationId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(regulationId));
        }

        var query = RegulationVisibility.NewVisibleRegulationCountQuery(tenantId, regulationId);
        var compileQuery = CompileQuery(query, context);

        // SELECT execution
        var count = await context.ExecuteScalarAsync<int>(compileQuery);
        return count > 0;
    }

    protected override void GetObjectCreateData(Regulation regulation, DbParameterCollection parameters)
    {
        parameters.Add(nameof(regulation.SharedRegulation), regulation.SharedRegulation);
        base.GetObjectCreateData(regulation, parameters);
    }

    protected override void GetObjectData(Regulation regulation, DbParameterCollection parameters)
    {
        parameters.Add(nameof(regulation.Name), regulation.Name);
        parameters.Add(nameof(regulation.NameLocalizations), JsonSerializer.SerializeNamedDictionary(regulation.NameLocalizations));
        parameters.Add(nameof(regulation.Namespace), regulation.Namespace);
        parameters.Add(nameof(regulation.Version), regulation.Version, DbType.Int32);
        parameters.Add(nameof(regulation.ValidFrom), regulation.ValidFrom, DbType.DateTime2);
        parameters.Add(nameof(regulation.Owner), regulation.Owner);
        parameters.Add(nameof(regulation.Description), regulation.Description);
        parameters.Add(nameof(regulation.DescriptionLocalizations), JsonSerializer.SerializeNamedDictionary(regulation.DescriptionLocalizations));
        parameters.Add(nameof(regulation.BaseRegulations), JsonSerializer.SerializeList(regulation.BaseRegulations));
        parameters.Add(nameof(regulation.Attributes), JsonSerializer.SerializeNamedDictionary(regulation.Attributes));
        base.GetObjectData(regulation, parameters);
    }
}