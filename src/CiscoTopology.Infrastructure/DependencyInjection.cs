using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using CiscoTopology.Application;
using Microsoft.AspNetCore.DataProtection;
using CiscoTopology.Infrastructure.ClientLocation;
namespace CiscoTopology.Infrastructure;
public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDataProtection().SetApplicationName("CiscoTopology");
        services.AddDbContextFactory<NetworkDbContext>(options => options.UseSqlServer(configuration.GetConnectionString("CiscoTopology")));
        services.AddSingleton<IDiscoveryJobService, CiscoSshDiscoveryService>();
        services.AddCiscoClientLocation();
        return services;
    }

    public static IServiceCollection AddCiscoClientLocation(this IServiceCollection services)
    {
        services.AddSingleton<ProtectedDeviceCredentialStore>();
        services.AddSingleton<IDeviceCredentialStore>(provider => provider.GetRequiredService<ProtectedDeviceCredentialStore>());
        services.AddSingleton<IConnectionProfileStore>(provider => provider.GetRequiredService<ProtectedDeviceCredentialStore>());
        services.AddSingleton<IClientLocationCache, FileClientLocationCache>();
        services.AddSingleton<IMacInventoryRepository, FileMacInventoryRepository>();
        services.AddSingleton<INetworkScanService, NetworkScanService>();
        services.AddSingleton<IClientLocator, CiscoClientLocator>();
        return services;
    }
}
