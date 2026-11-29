using CiscoTopology.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace CiscoTopology.WinForms;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        LocalizationManager.Initialize();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCiscoClientLocation();
        services.AddTransient<ConnectionForm>();

        using var provider = services.BuildServiceProvider();
        System.Windows.Forms.Application.Run(provider.GetRequiredService<ConnectionForm>());
    }    
}
