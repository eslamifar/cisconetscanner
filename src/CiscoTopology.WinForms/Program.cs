using CiscoTopology.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
        ApplicationLog.Initialize();
        RegisterGlobalExceptionHandlers();

        using var singleInstance = new SingleInstanceCoordinator();
        if (!singleInstance.IsPrimaryInstance)
        {
            singleInstance.ActivatePrimaryInstance();
            return;
        }

        try
        {
            LocalizationManager.Initialize();

            if (AppPasscode.IsConfigured)
            {
                using var unlock = new PasscodeDialog(false);
                if (unlock.ShowDialog() != DialogResult.OK) return;
            }

            var services = new ServiceCollection();
            services.AddLogging(builder => builder.AddProvider(new FileLoggerProvider()));
            services.AddCiscoClientLocation();
            services.AddTransient<ConnectionForm>();

            using var provider = services.BuildServiceProvider();
            RemoteErrorReporter.RequestUpload();
            using var mainForm = provider.GetRequiredService<ConnectionForm>();
            _ = mainForm.Handle;
            singleInstance.ListenForActivation(mainForm, mainForm.ActivateFromSecondInstance);
            System.Windows.Forms.Application.Run(mainForm);
            ApplicationLog.Write("INFO", "Application", "Application closed normally.");
        }
        catch (Exception ex)
        {
            ApplicationLog.Write("FATAL", "Application", "Fatal error during application startup or shutdown.", ex);
            RemoteErrorReporter.Capture(ex, "ApplicationLifecycle", "Fatal");
            MessageBox.Show(Localized($"یک خطای جدی رخ داد. جزئیات در این فایل ذخیره شد:\n{ApplicationLog.CurrentLogPath}",
                    $"A fatal error occurred. Details were saved to:\n{ApplicationLog.CurrentLogPath}"),
                Localized("کشف شبکه سیسکو", "Cisco Network Scanner"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void RegisterGlobalExceptionHandlers()
    {
        System.Windows.Forms.Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        System.Windows.Forms.Application.ThreadException += (_, args) =>
        {
            ApplicationLog.Write("ERROR", "UI", "Unhandled Windows Forms exception.", args.Exception);
            RemoteErrorReporter.Capture(args.Exception, "WindowsFormsUI", "Error");
            MessageBox.Show(Localized($"یک خطای پیش‌بینی‌نشده رخ داد. فایل لاگ در این مسیر است:\n{ApplicationLog.CurrentLogPath}",
                    $"An unexpected error occurred. The program log is available at:\n{ApplicationLog.CurrentLogPath}"),
                Localized("کشف شبکه سیسکو", "Cisco Network Scanner"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var exception = args.ExceptionObject as Exception;
            ApplicationLog.Write("FATAL", "AppDomain", $"Unhandled exception. IsTerminating={args.IsTerminating}", exception);
            RemoteErrorReporter.Capture(exception, "AppDomain", "Fatal");
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ApplicationLog.Write("ERROR", "TaskScheduler", "Unobserved background task exception.", args.Exception);
            RemoteErrorReporter.Capture(args.Exception, "TaskScheduler", "Error");
            args.SetObserved();
        };
    }

    private static string Localized(string persian, string english)
    {
        try { return LocalizationManager.Current?.Code == "fa" ? persian : english; }
        catch { return english; }
    }
}
