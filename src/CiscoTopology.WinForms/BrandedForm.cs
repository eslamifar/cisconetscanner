using System.Reflection;

namespace CiscoTopology.WinForms;

public abstract class BrandedForm : Form
{
    private const string IconResourceName = "CiscoTopology.WinForms.Branding.CiscoNetworkScanner.ico";
    private static readonly Lazy<Icon?> ApplicationIcon = new(LoadApplicationIcon);

    protected BrandedForm()
    {
        Icon = ApplicationIcon.Value;
    }

    private static Icon? LoadApplicationIcon()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(IconResourceName);
        return stream is null ? null : new Icon(stream);
    }
}
