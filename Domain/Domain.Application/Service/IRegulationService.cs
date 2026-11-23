using System.Threading.Tasks;
using PayrollEngine.Domain.Model;
using PayrollEngine.Domain.Model.Repository;

namespace PayrollEngine.Domain.Application.Service;

public interface IRegulationService : IChildApplicationService<IRegulationRepository, Regulation>
{
    /// <summary>
    /// Test if a regulation is visible to a tenant: a regulation of the tenant,
    /// or a shared regulation with a regulation share for the tenant
    /// </summary>
    /// <param name="context">The database context</param>
    /// <param name="tenantId">The tenant id</param>
    /// <param name="regulationId">The regulation id</param>
    /// <returns>True for a visible regulation</returns>
    Task<bool> IsVisibleAsync(IDbContext context, int tenantId, int regulationId);
}
