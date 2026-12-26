using Microsoft.EntityFrameworkCore;
using VoltGrid.Gateway;
using VoltGrid.Gateway.Handlers;
using VoltGrid.Infrastructure.Persistence;
using VoltGrid.Application.Authorization;
using VoltGrid.Infrastructure.Persistence.Repositories;
using VoltGrid.Application.Sessions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddGrpc();

var connectionString = builder.Configuration.GetConnectionString("Postgres") 
                       ?? throw new InvalidOperationException("Connection string 'Postgres' not found");

builder.Services.AddDbContextFactory<VoltGridDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddSingleton<BootNotificationHandler>();

builder.Services.AddSingleton<HeartbeatHandler>();

builder.Services.AddSingleton<StatusNotificationHandler>();

builder.Services.AddSingleton<IRfidTagRepository, RfidTagRepository>();

builder.Services.AddSingleton<AuthorizationService>();

builder.Services.AddSingleton<StationAdmission>();

builder.Services.AddSingleton<AuthorizeHandler>();

builder.Services.AddSingleton<IConnectorRepository, ConnectorRepository>();

builder.Services.AddSingleton<ITariffRepository, TariffRepository>();

builder.Services.AddSingleton<IChargingSessionRepository, ChargingSessionRepository>();

builder.Services.AddSingleton<StartTransactionService>();

builder.Services.AddSingleton<StartTransactionHandler>();

builder.Services.AddSingleton<StopTransactionService>();

builder.Services.AddSingleton<StopTransactionHandler>();

builder.Services.AddSingleton<MeterValuesHandler>();

builder.Services.AddSingleton<RecordMeterService>();

var app = builder.Build();

app.MapGrpcService<StationLinkService>();

app.Run();