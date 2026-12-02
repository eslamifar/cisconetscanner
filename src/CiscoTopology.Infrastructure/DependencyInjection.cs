using Microsoft.Extensions.DependencyInjection;
using CiscoTopology.Application;
using CiscoTopology.Infrastructure.ClientLocation;
namespace CiscoTopology.Infrastructure;
public static class DependencyInjection
{
    public static IServiceCollection AddCiscoClientLocation(this IServiceCollection services)
    {
        services.AddSingleton<ProtectedDeviceCredentialStore>();
        services.AddSingleton<IDeviceCredentialStore>(provider => provider.GetRequiredService<ProtectedDeviceCredentialStore>());
        services.AddSingleton<IConnectionProfileStore>(provider => provider.GetRequiredService<ProtectedDeviceCredentialStore>());
        services.AddSingleton<IClientLocationCache, FileClientLocationCache>();
        services.AddSingleton<IMacInventoryRepository, FileMacInventoryRepository>();
        services.AddSingleton<INetworkScanService, NetworkScanService>();
        services.AddSingleton<IPortManagementService, PortManagementService>();
        services.AddSingleton<IClientLocator, CiscoClientLocator>();
        return services;
    }
}
