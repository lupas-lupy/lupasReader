using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace LupasReader.Views.Helpers;

/// <summary>
/// Reusable drag, boundary clamping, initial placement, and optional edge/corner resize helper
/// for floating overlay panels inside a host Grid.
/// </summary>
internal sealed class FloatingPanelDragHelper
{
    private readonly Control _host;
    private readonly Control _panel;
    private readonly double _margin;
    private readonly Func<Size, Size, Point>? _defaultPlacement;
    private readonly Action? _onPositionChanged;

    private bool _placed;
    private bool _dragging;
    private Point _dragStartHost;
    private double _dragOriginX;
    private double _dragOriginY;

    private bool _resizing;
    private bool _resizeRight;
    private bool _resizeBottom;
    private Point _resizeStartHost;
    private double _resizeStartWidth;
    private double _resizeStartHeight;
    private double _resizeStartX;
    private double _resizeStartY;
    private double _minWidth;
    private double _minHeight;

    public TranslateTransform Transform { get; } = new();
    public bool IsPlaced => _placed;
    public bool IsDragging => _dragging;
    public bool IsResizing => _resizing;

    public FloatingPanelDragHelper(
        Control host,
        Control panel,
        double margin = 12,
        Func<Size, Size, Point>? defaultPlacement = null,
        Action? onPositionChanged = null)
    {
        _host = host;
        _panel = panel;
        _margin = margin;
        _defaultPlacement = defaultPlacement;
        _onPositionChanged = onPositionChanged;
        _panel.RenderTransform = Transform;
    }

    public void EnsurePlacedAndClamped()
    {
        double hostW = _host.Bounds.Width;
        double hostH = _host.Bounds.Height;
        if (hostW <= 0 || hostH <= 0) return;

        double panelW = _panel.Bounds.Width > 0 ? _panel.Bounds.Width : (double.IsFinite(_panel.Width) ? _panel.Width : 300);
        double panelH = _panel.Bounds.Height > 0 ? _panel.Bounds.Height : (double.IsFinite(_panel.Height) ? _panel.Height : 200);

        if (!_placed && _defaultPlacement is not null)
        {
            var pt = _defaultPlacement(new Size(hostW, hostH), new Size(panelW, panelH));
            Transform.X = pt.X;
            Transform.Y = pt.Y;
            _placed = true;
        }
        else if (!_placed)
        {
            _placed = true;
        }

        Clamp(hostW, hostH, panelW, panelH);
    }

    public void Clamp()
    {
        double hostW = _host.Bounds.Width;
        double hostH = _host.Bounds.Height;
        if (hostW <= 0 || hostH <= 0) return;
        double panelW = _panel.Bounds.Width > 0 ? _panel.Bounds.Width : (double.IsFinite(_panel.Width) ? _panel.Width : 0);
        double panelH = _panel.Bounds.Height > 0 ? _panel.Bounds.Height : (double.IsFinite(_panel.Height) ? _panel.Height : 0);
        Clamp(hostW, hostH, panelW, panelH);
    }

    private void Clamp(double hostW, double hostH, double panelW, double panelH)
    {
        double maxX = Math.Max(_margin, hostW - panelW - _margin);
        double maxY = Math.Max(_margin, hostH - panelH - _margin);
        double x = Math.Clamp(Transform.X, _margin, maxX);
        double y = Math.Clamp(Transform.Y, _margin, maxY);
        bool changed = Math.Abs(x - Transform.X) > 0.1 || Math.Abs(y - Transform.Y) > 0.1;
        Transform.X = x;
        Transform.Y = y;
        if (changed)
            _onPositionChanged?.Invoke();
    }

    public void ResetPlacement() => _placed = false;

    public void BeginDrag(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_host).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        _placed = true;
        _dragStartHost = e.GetPosition(_host);
        _dragOriginX = Transform.X;
        _dragOriginY = Transform.Y;
        if (sender is Control c)
            e.Pointer.Capture(c);
        e.Handled = true;
    }

    public void UpdateDrag(PointerEventArgs e)
    {
        if (!_dragging) return;
        var pos = e.GetPosition(_host);
        Transform.X = _dragOriginX + (pos.X - _dragStartHost.X);
        Transform.Y = _dragOriginY + (pos.Y - _dragStartHost.Y);
        Clamp();
        _onPositionChanged?.Invoke();
        e.Handled = true;
    }

    public void EndDrag(PointerEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (e.Pointer.Captured is not null)
            e.Pointer.Capture(null);
        e.Handled = true;
    }

    public void CancelDrag() => _dragging = false;

    public void BeginResize(
        object? sender,
        PointerPressedEventArgs e,
        bool resizeRight,
        bool resizeBottom,
        double minWidth,
        double minHeight)
    {
        if (!e.GetCurrentPoint(_host).Properties.IsLeftButtonPressed) return;
        _resizing = true;
        _resizeRight = resizeRight;
        _resizeBottom = resizeBottom;
        _minWidth = minWidth;
        _minHeight = minHeight;
        _resizeStartHost = e.GetPosition(_host);
        _resizeStartWidth = _panel.Bounds.Width > 0 ? _panel.Bounds.Width : _minWidth;
        _resizeStartHeight = _panel.Bounds.Height > 0 ? _panel.Bounds.Height : _minHeight;
        _resizeStartX = Transform.X;
        _resizeStartY = Transform.Y;
        if (sender is Control c)
            e.Pointer.Capture(c);
        e.Handled = true;
    }

    public void UpdateResize(PointerEventArgs e)
    {
        if (!_resizing) return;
        var pos = e.GetPosition(_host);
        double hostW = _host.Bounds.Width;
        double hostH = _host.Bounds.Height;

        if (_resizeRight)
        {
            double maxW = hostW > 0 ? Math.Max(_minWidth, hostW - _resizeStartX - _margin) : double.PositiveInfinity;
            _panel.Width = Math.Clamp(_resizeStartWidth + (pos.X - _resizeStartHost.X), _minWidth, maxW);
        }

        if (_resizeBottom)
        {
            double maxH = hostH > 0 ? Math.Max(_minHeight, hostH - _resizeStartY - _margin) : double.PositiveInfinity;
            _panel.Height = Math.Clamp(_resizeStartHeight + (pos.Y - _resizeStartHost.Y), _minHeight, maxH);
        }

        _onPositionChanged?.Invoke();
        e.Handled = true;
    }

    public void EndResize(PointerEventArgs e)
    {
        if (!_resizing) return;
        _resizing = false;
        if (e.Pointer.Captured is not null)
            e.Pointer.Capture(null);
        e.Handled = true;
    }

    public void CancelResize() => _resizing = false;
}
