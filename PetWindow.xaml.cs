using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CoTab.Models;

namespace CoTab;

/// <summary>
/// Desk pet shown instead of the collapsed "page edge" tab. The frames are
/// pre-rendered from the spine preview viewer (Assets\Pet), so the pet can play
/// without a spine runtime inside the WPF app.
///
/// Playback uses the composition clock and updates a single premultiplied surface.
///
/// The window is deliberately independent from the main panel: it owns its saved
/// position, dragging it never moves the board, and opening the board does not
/// hide it. Clicking the pet just raises <see cref="PetClicked"/>.
/// </summary>
public partial class PetWindow : Window
{
    /// <summary>Displayed height in DIP; width follows the exported frame aspect.</summary>
    private const double DisplayHeight = 236;
    private const double DragThreshold = 4;

    private readonly AppState _state;
    private readonly Action _onMoved;
    private readonly DispatcherTimer _variety = new();
    private readonly Random _random = new();
    private PetManifest? _manifest;
    private PetAnimation? _idle;
    private byte[][]? _idleFrames;
    private byte[][]? _frames;
    private PetAnimation? _current;
    private bool _musicMode;
    private CancellationTokenSource? _pendingLoad;
    private WriteableBitmap? _surface;
    private Int32Rect _frameRect;
    private TimeSpan? _playStart;
    private TimeSpan? _lastRenderTime;
    private int _lastShownIndex = -1;
    private bool _renderingHooked;
    private bool _dragging;
    private bool _pressed;
    private Point _pressScreen;

    public PetWindow(AppState state, Action onMoved)
    {
        InitializeComponent();
        _state = state;
        _onMoved = onMoved;
        _variety.Tick += Variety_Tick;

        // Load the frame manifest up front: the main window asks HasAnimation
        // before it decides whether the pet can stand in for the page edge.
        LoadManifest();
    }

    /// <summary>Raised for a plain click (not a drag): the panel should open.</summary>
    public event EventHandler? PetClicked;

    public bool HasAnimation => _idleFrames != null;

    public string? CurrentAnimationName => _current?.Name;

    public bool IsMusicLooping => _musicMode && _current?.Name == "Special_A" && _current.Loop;

    /// <summary>
    /// Optional music-reactive pose. While enabled the pet keeps Special_A
    /// looping and ignores the random variety timer; disabling returns to Idle
    /// once the current transition animation (if any) finishes.
    /// </summary>
    public void SetMusicMode(bool active)
    {
        if (_musicMode == active) return;
        _musicMode = active;

        if (active)
        {
            _variety.Stop();
            if (IsVisible) _ = PlayLoopingAsync("Special_A");
        }
        else if (IsVisible)
        {
            if (_current?.Name == "Special_A")
                _ = PlayFirstAsync("Idle", "Idle");
            ScheduleVariety();
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (!HasAnimation)
        {
            Close();
            return;
        }

        RestorePosition();
        StartPlayback(_idle!, _idleFrames!);
        HookRendering();
        if (_musicMode) _ = PlayLoopingAsync("Special_A");
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        UnhookRendering();
    }

    /// <summary>Stop consuming composition frames while the pet is hidden (tray / disabled).</summary>
    private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            HookRendering();
            if (_musicMode) _ = PlayLoopingAsync("Special_A");
        }
        else
        {
            UnhookRendering();
        }
    }

    private void HookRendering()
    {
        if (_renderingHooked) return;
        CompositionTarget.Rendering += OnRendering;
        _renderingHooked = true;
        ScheduleVariety();
    }

    private void UnhookRendering()
    {
        _variety.Stop();
        _pendingLoad?.Cancel();
        _pendingLoad = null;
        if (!_renderingHooked) return;
        CompositionTarget.Rendering -= OnRendering;
        _renderingHooked = false;
        _lastRenderTime = null;
        if (_idleFrames != null) StartPlayback(_idle!, _idleFrames);
    }

    /// <summary>Called by the main window to place the pet when it has no saved spot.</summary>
    public void PlaceNear(Rect workArea, bool rightSide)
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        Left = rightSide ? workArea.Right - width - 24 : workArea.Left + 24;
        Top = workArea.Bottom - height - 24;
        ClampToScreen();
    }

    private void RestorePosition()
    {
        var settings = _state.Settings;
        if (!settings.PetHasPosition || !settings.PetPositionWpf) return;

        Left = settings.PetLeft;
        Top = settings.PetTop;
        ClampToScreen();
    }

    private void ClampToScreen()
    {
        // Keep everything in WPF DIPs. DragMove already runs in the window's
        // per-monitor coordinate space; mixing physical pixels with Left/Top is
        // what made the pet end up below the desktop after crossing monitors.
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        var left = SystemParameters.VirtualScreenLeft;
        var top = SystemParameters.VirtualScreenTop;
        var right = left + SystemParameters.VirtualScreenWidth;
        var bottom = top + SystemParameters.VirtualScreenHeight;

        Left = Math.Clamp(Left, left, Math.Max(left, right - width));
        Top = Math.Clamp(Top, top, Math.Max(top, bottom - height));
    }

    public void SaveCurrentPosition()
    {
        _state.Settings.PetHasPosition = true;
        _state.Settings.PetPositionPixels = false;
        _state.Settings.PetPositionWpf = true;
        _state.Settings.PetLeft = Left;
        _state.Settings.PetTop = Top;
    }

    private void LoadManifest()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Pet", "manifest.json");
            if (!File.Exists(path))
            {
                _manifest = null;
                return;
            }

            var json = File.ReadAllText(path);
            _manifest = JsonSerializer.Deserialize<PetManifest>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            _idle = FindAnimation("Idle");
            if (_idle == null || _manifest == null ||
                _manifest.Canvas is not { Width: > 0, Height: > 0 }) return;

            var scale = DisplayHeight / _manifest.Canvas.Height;
            Width = Math.Max(40, _manifest.Canvas.Width * scale);
            Height = DisplayHeight;
            _frameRect = new Int32Rect(0, 0, (int)Math.Round(Width), (int)Height);
            _idleFrames = DecodeFrames(_idle, _frameRect, CancellationToken.None);
            if (_idleFrames == null) return;

            _surface = new WriteableBitmap(_frameRect.Width, _frameRect.Height,
                96, 96, PixelFormats.Pbgra32, null);
            PetImage.Source = _surface;
            _surface.WritePixels(_frameRect, _idleFrames[0], _frameRect.Width * 4, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or NotSupportedException or FormatException)
        {
            _idleFrames = null;
        }
    }

    private PetAnimation? FindAnimation(string name) => _manifest?.Animations.FirstOrDefault(a =>
        string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

    private static byte[][]? DecodeFrames(PetAnimation animation, Int32Rect rect, CancellationToken cancellation)
    {
        if (animation.Frames <= 0 || !double.IsFinite(animation.Fps) || animation.Fps <= 0) return null;

        var dirName = string.IsNullOrWhiteSpace(animation.Dir) ? animation.Name : animation.Dir;
        var dir = Path.Combine(AppContext.BaseDirectory, "Assets", "Pet", dirName);
        var stride = rect.Width * 4;
        var frames = new byte[animation.Frames][];
        try
        {
            if (!string.IsNullOrWhiteSpace(animation.Sheet))
            {
                using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", "Pet", animation.Sheet));
                var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);
                var pixels = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Pbgra32, null, 0);
                var columns = pixels.PixelWidth / rect.Width;
                var rows = pixels.PixelHeight / rect.Height;
                if (pixels.PixelWidth % rect.Width != 0 || pixels.PixelHeight % rect.Height != 0 ||
                    frames.Length > (long)columns * rows) return null;

                for (var i = 0; i < frames.Length; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var tile = new Int32Rect(i % columns * rect.Width, i / columns * rect.Height,
                        rect.Width, rect.Height);
                    frames[i] = new byte[stride * rect.Height];
                    pixels.CopyPixels(tile, frames[i], stride, 0);
                }

                return frames;
            }

            for (var i = 0; i < frames.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                using var stream = File.OpenRead(Path.Combine(dir, FormattableString.Invariant($"{i:000}.png")));
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = rect.Width;
                image.DecodePixelHeight = rect.Height;
                image.StreamSource = stream;
                image.EndInit();

                var pixels = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
                frames[i] = new byte[stride * rect.Height];
                pixels.CopyPixels(frames[i], stride, 0);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or FormatException)
        {
            return null;
        }

        return frames;
    }

    private async Task PlayFirstAsync(params string[] names)
    {
        _pendingLoad?.Cancel();
        using var pending = new CancellationTokenSource();
        _pendingLoad = pending;
        try
        {
            foreach (var name in names)
            {
                var animation = FindAnimation(name);
                if (animation == null) continue;

                var frames = animation == _idle ? _idleFrames :
                    await Task.Run(() => DecodeFrames(animation, _frameRect, pending.Token), pending.Token);
                if (frames == null) continue;

                pending.Token.ThrowIfCancellationRequested();
                StartPlayback(animation, frames);
                return;
            }
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
            // A newer request or a hidden window superseded this load.
        }
        finally
        {
            if (_pendingLoad == pending) _pendingLoad = null;
        }
    }

    private async Task PlayLoopingAsync(params string[] names)
    {
        _pendingLoad?.Cancel();
        using var pending = new CancellationTokenSource();
        _pendingLoad = pending;
        try
        {
            foreach (var name in names)
            {
                var animation = FindAnimation(name);
                if (animation == null) continue;

                var frames = await Task.Run(() => DecodeFrames(animation, _frameRect, pending.Token), pending.Token);
                if (frames == null) continue;

                pending.Token.ThrowIfCancellationRequested();
                var loop = new PetAnimation
                {
                    Name = animation.Name,
                    Fps = animation.Fps,
                    Loop = true,
                    Frames = animation.Frames,
                    Dir = animation.Dir,
                    Sheet = animation.Sheet
                };
                StartPlayback(loop, frames);
                return;
            }
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested)
        {
            // A newer request or a hidden window superseded this load.
        }
        finally
        {
            if (_pendingLoad == pending) _pendingLoad = null;
        }
    }

    private void StartPlayback(PetAnimation animation, byte[][] frames)
    {
        _current = animation;
        _frames = frames;
        _playStart = null;
        _lastShownIndex = -1;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_current == null || _frames == null || _surface == null || e is not RenderingEventArgs rendering)
            return;

        var time = rendering.RenderingTime;
        if (time == _lastRenderTime) return;
        _lastRenderTime = time;
        _playStart ??= time;

        var elapsedFrames = (time - _playStart.Value).TotalSeconds * _current.Fps;
        if (!_current.Loop && elapsedFrames >= _frames.Length)
        {
            if (_musicMode)
            {
                // A click/variety one-shot finished while music is still playing;
                // go back to the music pose. Clear _current so the rendering
                // callback does not queue the same reload on every frame.
                _current = null;
                _ = PlayLoopingAsync("Special_A");
                return;
            }

            StartPlayback(_idle!, _idleFrames!);
            _playStart = time;
            elapsedFrames = 0;
        }

        // Select the nearest sample so small differences between the display and asset clocks
        // don't cause a repeat and a skip on consecutive refreshes.
        var sample = Math.Floor(elapsedFrames + 0.5);
        var index = _current.Loop ? (int)(sample % _frames.Length) :
            (int)Math.Min(sample, _frames.Length - 1);
        if (index == _lastShownIndex) return;
        _surface.WritePixels(_frameRect, _frames[index], _frameRect.Width * 4, 0);
        _lastShownIndex = index;
    }

    /// <summary>
    /// Keeps the pet lively without any user-facing options: while it idles we
    /// sometimes play one of the short one-shot animations from the theme.
    /// </summary>
    private void ScheduleVariety()
    {
        _variety.Stop();
        _variety.Interval = TimeSpan.FromSeconds(_random.Next(14, 24));
        _variety.Start();
    }

    private void Variety_Tick(object? sender, EventArgs e)
    {
        ScheduleVariety();
        if (_musicMode || _current != _idle || _pendingLoad != null) return;

        string[] pool = { "Talk", "Happy", "Special_A", "Special_B" };
        _ = PlayFirstAsync(pool[_random.Next(pool.Length)]);
    }

    private void Pet_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = true;
        _dragging = false;
        _pressScreen = PointToScreen(e.GetPosition(this));
        CaptureMouse();
        e.Handled = true;
    }

    private void Pet_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_pressed || _dragging || e.LeftButton != MouseButtonState.Pressed) return;

        var current = PointToScreen(e.GetPosition(this));
        var dx = current.X - _pressScreen.X;
        var dy = current.Y - _pressScreen.Y;
        if (Math.Abs(dx) + Math.Abs(dy) < DragThreshold) return;

        // Let Windows own the drag. Manual PointToScreen math breaks when the
        // window crosses monitors with different DPI scales, and capture can be
        // lost at that boundary, leaving the pet at an off-screen position.
        _dragging = true;
        ReleaseMouseCapture();
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The button was released before the native drag started.
        }
        finally
        {
            _pressed = false;
            _dragging = false;
            FinishPetMove();
        }
    }

    private void FinishPetMove()
    {
        ClampToScreen();
        SaveCurrentPosition();
        _onMoved();
    }

    private void Pet_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        ReleaseMouseCapture();
        e.Handled = true;

        if (_dragging)
        {
            _dragging = false;
            ClampToScreen();
            _state.Settings.PetHasPosition = true;
            _state.Settings.PetPositionWpf = true;
            _state.Settings.PetLeft = Left;
            _state.Settings.PetTop = Top;
            _onMoved();
            return;
        }

        _ = PlayFirstAsync("Interact", "Happy", "Idle");
        PetClicked?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------ manifest model

    private sealed class PetManifest
    {
        public string? Source { get; set; }
        public PetCanvas Canvas { get; set; } = new();
        public List<PetAnimation> Animations { get; set; } = new();
    }

    private sealed class PetCanvas
    {
        public double Width { get; set; }
        public double Height { get; set; }
    }

    private sealed class PetAnimation
    {
        public string Name { get; set; } = string.Empty;
        public double Fps { get; set; } = 24;
        public bool Loop { get; set; } = true;
        public int Frames { get; set; }
        public string? Dir { get; set; }
        public string? Sheet { get; set; }
    }
}

