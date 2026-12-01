using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

internal sealed class TopologyMapControl : Control
{
    private IReadOnlyCollection<DiscoveredCiscoDevice> _devices = [];
    private IReadOnlyCollection<DiscoveredCiscoLink> _links = [];

    public TopologyMapControl()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        DoubleBuffered = true;
        ResizeRedraw = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint, true);
    }

    public void SetTopology(IReadOnlyCollection<DiscoveredCiscoDevice> devices,
        IReadOnlyCollection<DiscoveredCiscoLink> links)
    {
        _devices = devices;
        _links = links;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (_devices.Count == 0)
        {
            TextRenderer.DrawText(e.Graphics,
                LocalizationManager.B("پس از کشف تجهیزات، نقشه توپولوژی اینجا نمایش داده می‌شود.",
                    "The topology map will appear here after device discovery."), Font, ClientRectangle,
                Color.DimGray, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        var devices = _devices.GroupBy(x => x.IpAddress, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First()).ToList();
        var deviceIps = devices.Select(x => x.IpAddress).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var links = CollapseLinks(_links.Where(x => deviceIps.Contains(x.SourceIpAddress) &&
                                                    deviceIps.Contains(x.TargetIpAddress)));
        var degree = devices.ToDictionary(x => x.IpAddress,
            x => links.Count(y => Same(y.SourceIpAddress, x.IpAddress) || Same(y.TargetIpAddress, x.IpAddress)),
            StringComparer.OrdinalIgnoreCase);
        var hub = devices.OrderByDescending(x => degree[x.IpAddress])
            .ThenByDescending(x => x.Name.Contains("distribute", StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.IpAddress, StringComparer.OrdinalIgnoreCase).First();
        var positions = Arrange(devices, hub);

        using var linkPen = new Pen(Color.FromArgb(78, 111, 145), 2F);
        foreach (var link in links)
        {
            var start = positions[link.SourceIpAddress];
            var end = positions[link.TargetIpAddress];
            DrawLink(e.Graphics, linkPen, start, end, link.SourceInterface,
                string.IsNullOrWhiteSpace(link.TargetInterface) ? "?" : link.TargetInterface!);
        }

        foreach (var device in devices)
            DrawDevice(e.Graphics, positions[device.IpAddress], device, Same(device.IpAddress, hub.IpAddress));
    }

    private Dictionary<string, PointF> Arrange(IReadOnlyList<DiscoveredCiscoDevice> devices,
        DiscoveredCiscoDevice hub)
    {
        var center = new PointF(ClientSize.Width / 2F, ClientSize.Height / 2F);
        var result = new Dictionary<string, PointF>(StringComparer.OrdinalIgnoreCase) { [hub.IpAddress] = center };
        var others = devices.Where(x => !Same(x.IpAddress, hub.IpAddress)).ToList();
        var radiusX = Math.Max(150F, ClientSize.Width / 2F - 125F);
        var radiusY = Math.Max(110F, ClientSize.Height / 2F - 85F);
        for (var index = 0; index < others.Count; index++)
        {
            var angle = -Math.PI / 2 + 2 * Math.PI * index / Math.Max(1, others.Count);
            result[others[index].IpAddress] = new PointF(
                center.X + radiusX * (float)Math.Cos(angle),
                center.Y + radiusY * (float)Math.Sin(angle));
        }
        return result;
    }

    private void DrawDevice(Graphics graphics, PointF center, DiscoveredCiscoDevice device, bool isHub)
    {
        const float width = 168F;
        const float height = 62F;
        var bounds = new RectangleF(center.X - width / 2, center.Y - height / 2, width, height);
        using var path = RoundedRectangle(bounds, 12F);
        var fill = !device.IsAccessible ? Color.FromArgb(255, 235, 235)
            : isHub ? Color.FromArgb(213, 237, 255) : Color.FromArgb(232, 247, 239);
        var border = !device.IsAccessible ? Color.Firebrick : isHub ? Color.FromArgb(0, 102, 180) : Color.SeaGreen;
        using var brush = new SolidBrush(fill);
        using var pen = new Pen(border, isHub ? 3F : 2F);
        graphics.FillPath(brush, path);
        graphics.DrawPath(pen, path);
        var title = string.IsNullOrWhiteSpace(device.Name) ? device.IpAddress : device.Name;
        using var titleFont = new Font(Font, FontStyle.Bold);
        TextRenderer.DrawText(graphics, title, titleFont, Rectangle.Round(bounds), Color.FromArgb(25, 45, 65),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPadding);
        var ipBounds = Rectangle.Round(bounds);
        ipBounds.Y += 30;
        TextRenderer.DrawText(graphics, device.IpAddress, Font, ipBounds, Color.DimGray,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPadding);
    }

    private void DrawLink(Graphics graphics, Pen pen, PointF start, PointF end,
        string sourcePort, string targetPort)
    {
        var vector = new PointF(end.X - start.X, end.Y - start.Y);
        var length = Math.Max(1F, MathF.Sqrt(vector.X * vector.X + vector.Y * vector.Y));
        var unit = new PointF(vector.X / length, vector.Y / length);
        var from = new PointF(start.X + unit.X * 88F, start.Y + unit.Y * 34F);
        var to = new PointF(end.X - unit.X * 88F, end.Y - unit.Y * 34F);
        graphics.DrawLine(pen, from, to);
        DrawPortLabel(graphics, sourcePort, PointAlong(from, to, .15F));
        DrawPortLabel(graphics, targetPort, PointAlong(from, to, .85F));
    }

    private void DrawPortLabel(Graphics graphics, string text, PointF point)
    {
        var size = TextRenderer.MeasureText(text, Font, new Size(160, 24), TextFormatFlags.NoPadding);
        var bounds = new Rectangle((int)(point.X - size.Width / 2F) - 3, (int)(point.Y - size.Height / 2F) - 1,
            size.Width + 6, size.Height + 2);
        using var background = new SolidBrush(Color.FromArgb(235, Color.White));
        graphics.FillRectangle(background, bounds);
        TextRenderer.DrawText(graphics, text, Font, bounds, Color.FromArgb(50, 70, 90),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private static PointF PointAlong(PointF start, PointF end, float amount) =>
        new(start.X + (end.X - start.X) * amount, start.Y + (end.Y - start.Y) * amount);

    private static IReadOnlyList<DiscoveredCiscoLink> CollapseLinks(IEnumerable<DiscoveredCiscoLink> source)
    {
        var result = new Dictionary<string, DiscoveredCiscoLink>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in source)
        {
            if (Same(link.SourceIpAddress, link.TargetIpAddress)) continue;
            var forward = string.Compare(link.SourceIpAddress, link.TargetIpAddress, StringComparison.OrdinalIgnoreCase) <= 0;
            var normalized = forward ? link : new DiscoveredCiscoLink(link.TargetIpAddress,
                link.TargetInterface ?? "?", link.SourceIpAddress, link.SourceInterface);
            var key = $"{normalized.SourceIpAddress}|{normalized.TargetIpAddress}";
            if (!result.TryGetValue(key, out var current) ||
                string.IsNullOrWhiteSpace(current.TargetInterface) || current.TargetInterface == "?")
                result[key] = normalized;
        }
        return result.Values.ToList();
    }

    private static bool Same(string left, string right) =>
        left.Equals(right, StringComparison.OrdinalIgnoreCase);

    private static System.Drawing.Drawing2D.GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
