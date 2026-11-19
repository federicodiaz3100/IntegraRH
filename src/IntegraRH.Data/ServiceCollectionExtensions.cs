using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using IntegraRH.Core.Interfaces;
using IntegraRH.Data.Repositories;

namespace IntegraRH.Data;

/// <summary>
/// Extensiones de DI para registrar los servicios de IntegraRH.Data.
/// Uso en Program.cs:
///   builder.Services.AddIntegraRHData("Data Source=integrarh.db");
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIntegraRHData(
        this IServiceCollection services,
        string connectionString)
    {
        // SqliteRepository es Singleton: una sola instancia, conexiones individuales por operación.
        // El logger es opcional: se resuelve con GetService (null si no hay logging configurado).
        services.AddSingleton<IRepository>(sp =>
            new SqliteRepository(connectionString, sp.GetService<ILogger<SqliteRepository>>()));
        services.AddSingleton<SqliteRepository>(sp =>
            new SqliteRepository(connectionString, sp.GetService<ILogger<SqliteRepository>>()));
        services.AddSingleton<IExecutionLogger, ExecutionLogger>();

        return services;
    }
}
