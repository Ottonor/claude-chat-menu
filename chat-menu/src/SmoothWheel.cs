using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ChatMenu;

/// <summary>Glides the list to where the wheel sends it, instead of jumping three lines at a time.</summary>
public sealed class SmoothWheel
{
    // One wheel notch is 120 and moves about two and a half rows. Shorter is snappier.
    private const double PerNotch = 120, SettleMs = 42, FarSettleMs = 75;

    private readonly ScrollViewer _viewer;
    private readonly Stopwatch _clock = new();
    private double _target, _at;
    private bool _isMoving;
    private double _settle = SettleMs;

    public SmoothWheel(ScrollViewer viewer)
    {
        _viewer = viewer;
        viewer.PreviewMouseWheel += OnWheel;
    }

    public bool IsMoving => _isMoving;

    /// <summary>Goes a longer way, slow enough for the eye to follow.</summary>
    public void GlideTo(double offset)
    {
        _settle = FarSettleMs;
        Go(offset);
    }

    public void Stop()
    {
        if (!_isMoving) return;
        _isMoving = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        _settle = SettleMs;
        Go((_isMoving ? _target : _viewer.VerticalOffset) - e.Delta / 120.0 * PerNotch);
    }

    private void Go(double offset)
    {
        if (!_isMoving) _at = _viewer.VerticalOffset;
        _target = Math.Clamp(offset, 0, _viewer.ScrollableHeight);
        if (_isMoving) return;
        _isMoving = true;
        _clock.Restart();
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var passed = _clock.Elapsed.TotalMilliseconds;
        _clock.Restart();
        // The list may have become shorter meanwhile.
        _target = Math.Min(_target, _viewer.ScrollableHeight);
        // By time, not by frame, so it feels the same at 60 and 165 Hz.
        _at += (_target - _at) * (1 - Math.Exp(-passed / _settle));
        if (Math.Abs(_target - _at) < 0.4)
        {
            _at = _target;
            Stop();
        }

        _viewer.ScrollToVerticalOffset(_at);
    }
}
