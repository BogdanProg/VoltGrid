using VoltGrid.Domain;

namespace VoltGrid.Application.Sessions;

public interface ITariffRepository
{
    Task<Tariff?> FindAsync(Guid tariffId, CancellationToken ct);
}