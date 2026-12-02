using System.Drawing.Drawing2D;
using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

internal sealed class TopologyMapControl : Control
{
    private const float NodeWidth = 168F;
    private const float NodeHeight = 62F;
    private readonly Dictionary<string, PointF> _manualPositions = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyCollection<DiscoveredCiscoDevice> _devices = [];
    private IReadOnlyCollection<DiscoveredCiscoLink> _links = [];
    private Dictionary<string, PointF> _paintedPositions = new(StringComparer.OrdinalIgnoreCase);
    private string? _draggedIp;
    private PointF _dragOffset;
    public bool ShowInaccessibleDevices { get; set; } = true;

    public void Rearrange()
    {
        _manualPositions.Clear();
        Invalidate();
    }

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
        var current = devices.Select(x => x.IpAddress).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var removed in _manualPositions.Keys.Where(x => !current.Contains(x)).ToList())
            _manualPositions.Remove(removed);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (_devices.Count == 0)
        {
            TextRenderer.DrawText(e.Graphics,
                LocalizationManager.B("پس از کشف تجهیزات، نقشه توپولوژی اینجا نمایش داده می‌شود.",
                    "The topology map will appear here after device discovery."), Font, ClientRectangle,
                Color.DimGray, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        var devices = _devices.Where(x => ShowInaccessibleDevices || x.IsAccessible)
            .GroupBy(x => x.IpAddress, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First()).ToList();
        if (devices.Count == 0) return;
        var deviceIps = devices.Select(x => x.IpAddress).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var links = CollapseLinks(_links.Where(x => deviceIps.Contains(x.SourceIpAddress) &&
                                                    deviceIps.Contains(x.TargetIpAddress)));
        var degree = devices.ToDictionary(x => x.IpAddress,
            x => links.Count(y => Same(y.SourceIpAddress, x.IpAddress) || Same(y.TargetIpAddress, x.IpAddress)),
            StringComparer.OrdinalIgnoreCase);
        var hub = devices.OrderByDescending(x => degree[x.IpAddress])
            .ThenByDescending(x => x.Name.Contains("distribute", StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.IpAddress, StringComparer.OrdinalIgnoreCase).First();
        _paintedPositions = Arrange(devices, links, hub);

        using var linkPen = new Pen(Color.FromArgb(78, 111, 145), 2F);
        var labelBounds = devices.Select(device => Rectangle.Round(NodeBounds(_paintedPositions[device.IpAddress])))
            .ToList();
        foreach (var link in links)
            DrawLink(e.Graphics, linkPen, _paintedPositions[link.SourceIpAddress],
                _paintedPositions[link.TargetIpAddress],
                link.SourceAggregateInterface ?? link.SourceInterface,
                link.TargetAggregateInterface ?? (Known(link.TargetInterface) ? link.TargetInterface! : "?"),
                labelBounds);

        foreach (var device in devices)
            DrawDevice(e.Graphics, _paintedPositions[device.IpAddress], device,
                Same(device.IpAddress, hub.IpAddress));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var hit = _paintedPositions.FirstOrDefault(x => NodeBounds(x.Value).Contains(e.Location));
        if (string.IsNullOrWhiteSpace(hit.Key)) return;
        _draggedIp = hit.Key;
        _dragOffset = new PointF(e.X - hit.Value.X, e.Y - hit.Value.Y);
        Capture = true;
        Cursor = Cursors.SizeAll;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_draggedIp is null)
        {
            Cursor = _paintedPositions.Values.Any(x => NodeBounds(x).Contains(e.Location))
                ? Cursors.SizeAll : Cursors.Default;
            return;
        }

        var point = Clamp(new PointF(e.X - _dragOffset.X, e.Y - _dragOffset.Y));
        _manualPositions[_draggedIp] = new PointF(
            point.X / Math.Max(1F, ClientSize.Width), point.Y / Math.Max(1F, ClientSize.Height));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_draggedIp is null) return;
        _draggedIp = null;
        Capture = false;
        Cursor = Cursors.Default;
    }

    private Dictionary<string, PointF> Arrange(IReadOnlyList<DiscoveredCiscoDevice> devices,
        IReadOnlyList<DiscoveredCiscoLink> links, DiscoveredCiscoDevice hub)
    {
        var result = new Dictionary<string, PointF>(StringComparer.OrdinalIgnoreCase);
        var adjacency = devices.ToDictionary(x => x.IpAddress, _ => new List<string>(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var link in links)
        {
            adjacency[link.SourceIpAddress].Add(link.TargetIpAddress);
            adjacency[link.TargetIpAddress].Add(link.SourceIpAddress);
        }

        var center = new PointF(ClientSize.Width / 2F, ClientSize.Height / 2F);
        result[hub.IpAddress] = center;
        var accessible = devices.Where(x => x.IsAccessible && !Same(x.IpAddress, hub.IpAddress))
            .OrderByDescending(x => adjacency[x.IpAddress].Count)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var inaccessible = devices.Where(x => !x.IsAccessible && !Same(x.IpAddress, hub.IpAddress)).ToList();
        var innerRadiusX = Math.Max(210F, ClientSize.Width * .31F);
        var innerRadiusY = Math.Max(145F, ClientSize.Height * .27F);
        var outerRadiusX = Math.Max(260F, ClientSize.Width / 2F - NodeWidth / 2F - 18F);
        var outerRadiusY = Math.Max(190F, ClientSize.Height / 2F - NodeHeight / 2F - 18F);

        // Infrastructure devices occupy a roomy inner ellipse. Start on the left so the
        // highest-degree switches fan out instead of stacking below the hub.
        for (var index = 0; index < accessible.Count; index++)
        {
            var angle = Math.PI + index * Math.PI * 2D / Math.Max(1, accessible.Count);
            result[accessible[index].IpAddress] = Clamp(new PointF(
                center.X + innerRadiusX * (float)Math.Cos(angle),
                center.Y + innerRadiusY * (float)Math.Sin(angle)));
        }

        // Unreachable nodes use the full outer perimeter. Ordering them by the angle of
        // their reachable neighbour reduces crossings while retaining generous spacing.
        double ParentAngle(DiscoveredCiscoDevice device)
        {
            var neighbour = adjacency[device.IpAddress].FirstOrDefault(result.ContainsKey);
            if (neighbour is null) return 0;
            var point = result[neighbour];
            return Math.Atan2(point.Y - center.Y, point.X - center.X);
        }
        var outer = inaccessible.OrderBy(ParentAngle).ThenBy(x => x.IpAddress, StringComparer.OrdinalIgnoreCase).ToList();
        for (var index = 0; index < outer.Count; index++)
        {
            var angle = -Math.PI / 2D + index * Math.PI * 2D / Math.Max(1, outer.Count);
            result[outer[index].IpAddress] = Clamp(new PointF(
                center.X + outerRadiusX * (float)Math.Cos(angle),
                center.Y + outerRadiusY * (float)Math.Sin(angle)));
        }

        foreach (var manual in _manualPositions.Where(x => result.ContainsKey(x.Key)))
            result[manual.Key] = Clamp(new PointF(manual.Value.X * ClientSize.Width,
                manual.Value.Y * ClientSize.Height));
        return result;
    }

    private void DrawDevice(Graphics graphics, PointF center, DiscoveredCiscoDevice device, bool isHub)
    {
        var bounds = NodeBounds(center);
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
        string sourcePort, string targetPort, List<Rectangle> occupied)
    {
        var vector = new PointF(end.X - start.X, end.Y - start.Y);
        var length = Math.Max(1F, MathF.Sqrt(vector.X * vector.X + vector.Y * vector.Y));
        var unit = new PointF(vector.X / length, vector.Y / length);
        var from = new PointF(start.X + unit.X * 88F, start.Y + unit.Y * 34F);
        var to = new PointF(end.X - unit.X * 88F, end.Y - unit.Y * 34F);
        graphics.DrawLine(pen, from, to);
        DrawPortLabel(graphics, ShortPort(sourcePort), PointAlong(from, to, .15F), unit, occupied);
        DrawPortLabel(graphics, ShortPort(targetPort), PointAlong(from, to, .85F), unit, occupied);
    }

    private void DrawPortLabel(Graphics graphics, string text, PointF point, PointF unit,
        List<Rectangle> occupied)
    {
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.WordBreak |
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        var size = TextRenderer.MeasureText(text, Font, new Size(280, 56), flags);
        var perpendicular = new PointF(-unit.Y, unit.X);
        Rectangle bounds = default;
        foreach (var offset in new[] { 0F, 13F, -13F, 26F, -26F })
        {
            var candidate = new PointF(point.X + perpendicular.X * offset, point.Y + perpendicular.Y * offset);
            bounds = new Rectangle((int)(candidate.X - size.Width / 2F) - 3,
                (int)(candidate.Y - size.Height / 2F) - 1, size.Width + 6, size.Height + 2);
            if (!occupied.Any(x => x.IntersectsWith(bounds))) break;
        }
        occupied.Add(bounds);
        using var background = new SolidBrush(Color.FromArgb(235, Color.White));
        graphics.FillRectangle(background, bounds);
        TextRenderer.DrawText(graphics, text, Font, bounds, Color.FromArgb(50, 70, 90), flags);
    }

    private static IReadOnlyList<DiscoveredCiscoLink> CollapseLinks(IEnumerable<DiscoveredCiscoLink> source)
    {
        var result = new Dictionary<string, DiscoveredCiscoLink>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in source)
        {
            if (Same(link.SourceIpAddress, link.TargetIpAddress)) continue;
            var forward = string.Compare(link.SourceIpAddress, link.TargetIpAddress,
                StringComparison.OrdinalIgnoreCase) <= 0;
            var normalized = forward ? link : new DiscoveredCiscoLink(link.TargetIpAddress,
                link.TargetInterface ?? "?", link.SourceIpAddress, link.SourceInterface,
                link.TargetAggregateInterface, link.SourceAggregateInterface);
            var key = $"{normalized.SourceIpAddress}|{normalized.TargetIpAddress}";
            if (!result.TryGetValue(key, out var current)) result[key] = normalized;
            else result[key] = current with
            {
                SourceInterface = Known(current.SourceInterface) ? current.SourceInterface : normalized.SourceInterface,
                TargetInterface = Known(current.TargetInterface) ? current.TargetInterface : normalized.TargetInterface,
                SourceAggregateInterface = current.SourceAggregateInterface ?? normalized.SourceAggregateInterface,
                TargetAggregateInterface = current.TargetAggregateInterface ?? normalized.TargetAggregateInterface
            };
        }
        return result.Values.ToList();
    }

    private PointF Clamp(PointF point) => new(
        Math.Clamp(point.X, NodeWidth / 2F + 5F,
            Math.Max(NodeWidth / 2F + 5F, ClientSize.Width - NodeWidth / 2F - 5F)),
        Math.Clamp(point.Y, NodeHeight / 2F + 5F,
            Math.Max(NodeHeight / 2F + 5F, ClientSize.Height - NodeHeight / 2F - 5F)));

    private static RectangleF NodeBounds(PointF center) =>
        new(center.X - NodeWidth / 2F, center.Y - NodeHeight / 2F, NodeWidth, NodeHeight);
    private static bool Known(string? value) => !string.IsNullOrWhiteSpace(value) && value != "?";
    private static string ShortPort(string value) => value.Trim()
        .Replace("TenGigabitEthernet", "Te", StringComparison.OrdinalIgnoreCase)
        .Replace("GigabitEthernet", "Gi", StringComparison.OrdinalIgnoreCase)
        .Replace("FastEthernet", "Fa", StringComparison.OrdinalIgnoreCase)
        .Replace("Port-channel", "Po", StringComparison.OrdinalIgnoreCase);
    private static PointF PointAlong(PointF start, PointF end, float amount) =>
        new(start.X + (end.X - start.X) * amount, start.Y + (end.Y - start.Y) * amount);
    private static bool Same(string left, string right) =>
        left.Equals(right, StringComparison.OrdinalIgnoreCase);

    private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
