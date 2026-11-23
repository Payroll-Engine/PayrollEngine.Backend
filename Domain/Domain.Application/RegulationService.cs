using System.Threading.Tasks;
using PayrollEngine.Domain.Application.Service;
using PayrollEngine.Domain.Model;
using PayrollEngine.Domain.Model.Repository;

namespace PayrollEngine.Domain.Application;

public class RegulationService
    (IRegulationRepository repository) : ChildApplicationService<IRegulationRepository, Regulation>(repository),
        IRegulationService
{
    public async Task<bool> IsVisibleAsync(IDbContext context, int tenantId, int regulationId) =>
        await Repository.IsVisibleAsync(context, tenantId, regulationId);
}
