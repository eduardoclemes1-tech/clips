using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Clips.Controls;

/// <summary>
/// Slider fino de 2px estilo Mixers / EarTrumpet com pílula vertical slim,
/// renderizado diretamente via DrawingContext (GPU DirectX).
/// </summary>
public sealed class ThinSliderControl : FrameworkElement
{
    private double _value = 0.94;
    private double _minimum = 0.45;
    private double _maximum = 1.0;
    private bool _dragging;
    private bool _hovered;

    private SolidColorBrush _accentBrush = new(Color.FromRgb(139, 92, 246));
    private SolidColorBrush _accentHoverBrush = new(Color.FromRgb(167, 139, 250));
    private SolidColorBrush _trackBrush = new(Color.FromArgb(135, 165, 160, 190));

    public event Action<double>? ValueChanged;

    public double Minimum
    {
        get => _minimum;
        set { _minimum = value; InvalidateVisual(); }
    }

    public double Maximum
    {
        get => _maximum;
        set { _maximum = value; InvalidateVisual(); }
    }

    public double Value
    {
        get => _value;
        set
        {
            double clamped = Math.Clamp(value, _minimum, _maximum);
            if (Math.Abs(clamped - _value) > 0.0001)
            {
                _value = clamped;
                InvalidateVisual();
            }
        }
    }

    public ThinSliderControl()
    {
        Height = 24;
        Cursor = Cursors.Hand;
    }

    public void SetThemeColors(Color accent, Color accentHover, Color trackUnfilled)
    {
        _accentBrush = new SolidColorBrush(accent);
        _accentBrush.Freeze();
        _accentHoverBrush = new SolidColorBrush(accentHover);
        _accentHoverBrush.Freeze();
        _trackBrush = new SolidColorBrush(trackUnfilled);
        _trackBrush.Freeze();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 12 || h <= 4) return;

        double pad = 5;
        double trackW = w - pad * 2;
        double cy = h / 2.0;
        double ratio = _maximum > _minimum ? (_value - _minimum) / (_maximum - _minimum) : 0;
        ratio = Math.Clamp(ratio, 0, 1);
        double thumbX = pad + trackW * ratio;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        dc.DrawRoundedRectangle(_trackBrush, null, new Rect(pad, cy - 1, trackW, 2), 1, 1);

        var fillBrush = _hovered || _dragging ? _accentHoverBrush : _accentBrush;
        if (thumbX > pad)
        {
            dc.DrawRoundedRectangle(fillBrush, null, new Rect(pad, cy - 1, thumbX - pad, 2), 1, 1);
        }

        double pillW = _dragging ? 8 : 6;
        double pillH = _dragging ? 18 : 16;
        dc.DrawRoundedRectangle(
            Brushes.White,
            null,
            new Rect(thumbX - pillW / 2.0, cy - pillH / 2.0, pillW, pillH),
            pillW / 2.0,
            pillW / 2.0);
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        _hovered = true;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hovered = false;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _dragging = true;
        CaptureMouse();
        UpdateFromPoint(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            UpdateFromPoint(e.GetPosition(this).X);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
            InvalidateVisual();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double step = (_maximum - _minimum) * 0.05;
        double next = _value + (e.Delta > 0 ? step : -step);
        Value = next;
        ValueChanged?.Invoke(_value);
        e.Handled = true;
    }

    private void UpdateFromPoint(double x)
    {
        double pad = 5;
        double trackW = Math.Max(1, ActualWidth - pad * 2);
        double ratio = Math.Clamp((x - pad) / trackW, 0, 1);
        double next = _minimum + (_maximum - _minimum) * ratio;
        if (Math.Abs(next - _value) > 0.0005)
        {
            _value = next;
            InvalidateVisual();
            ValueChanged?.Invoke(_value);
        }
    }
}
