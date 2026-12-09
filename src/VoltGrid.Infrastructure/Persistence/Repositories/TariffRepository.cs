using Microsoft.EntityFrameworkCore;
using VoltGrid.Application.Sessions;
using VoltGrid.Domain;

namespace VoltGrid.Infrastructure.Persistence.Repositories;

public class TariffRepository : ITariffRepository
{
    private readonly IDbContextFactory<VoltGridDbContext> _dbFactory;

    public TariffRepository(IDbContextFactory<VoltGridDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    public async Task<Tariff?> FindAsync(Guid tariffId, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.Tariffs.FindAsync([tariffId], ct);
    }
}