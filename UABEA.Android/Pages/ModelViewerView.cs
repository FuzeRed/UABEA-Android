using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using UABEAvalonia;

namespace UABEA.Android.Pages;

// Full-screen 3D viewer: drag to orbit, pinch to zoom, pick an animation clip to play it.
public class ModelViewerView : UserControl
{
    private readonly UabeaSession session = UabeaSession.Current;
    private readonly ViewScene scene;
    private readonly List<AssetRow> clipRows;
    private readonly Action onClose;

    private readonly SoftRenderer renderer = new();
    private readonly OrbitCamera cam = new();
    private readonly Vector3[] pos, nrm;
    private int[] pixels = Array.Empty<int>();
    private WriteableBitmap? bmp;
    private int bw, bh;

    private readonly Image image = new() { Stretch = Stretch.Fill };
    private readonly Border viewHost = new() { ClipToBounds = true, Background = new SolidColorBrush(Color.Parse("#FF14171B")) };
    private readonly Border touch = new() { Background = Brushes.Transparent };
    private readonly TextBlock info = new() { Foreground = Brushes.White, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox clipBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox speedBox = new() { ItemsSource = new[] { "0.25x", "0.5x", "1x", "2x" }, SelectedIndex = 2 };
    private readonly Button playBtn = new() { Content = "Pause", IsEnabled = false };
    private readonly Slider timeSlider = new() { Minimum = 0, Maximum = 1, IsEnabled = false };
    private readonly TextBlock timeLabel = new() { Foreground = Brushes.White, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double lastTick;

    private AnimClipData? clip;
    private AnimTrack?[]? tracks;
    private float time;
    private bool playing, dirty = true, rendering, closed, settingSlider;
    private float speed = 1f;
    private readonly Dictionary<int, Point> pointers = new();

    public ModelViewerView(ViewScene scene, List<AssetRow> clipRows, Action onClose)
    {
        this.scene = scene;
        this.clipRows = clipRows;
        this.onClose = onClose;
        pos = new Vector3[scene.TotalVerts];
        nrm = new Vector3[scene.TotalVerts];

        cam.Target = scene.Center;
        cam.Distance = scene.Radius * 3f;

        var items = new List<string> { "No animation (bind pose)" };
        items.AddRange(clipRows.Select(r => r.Name));
        clipBox.ItemsSource = items;
        clipBox.SelectedIndex = 0;

        info.Text = scene.Title + $"  \u2022  {scene.Tris.Length} triangles" +
                    (scene.Notes.Count > 0 ? "\n" + scene.Notes[0] : "") +
                    (clipRows.Count == 0 ? "\nNo AnimationClip assets in this file." : "");

        var close = Ui.Btn("Close", "small", "primary");
        close.Click += (_, _) => Close();
        var reset = Ui.Btn("Reset view", "small");
        reset.Click += (_, _) =>
        {
            cam.Yaw = 2.6f; cam.Pitch = 0.25f; cam.Distance = scene.Radius * 3f;
            dirty = true;
        };

        var top = new DockPanel { Margin = new Thickness(8) };
        var topBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { reset, close } };
        DockPanel.SetDock(topBtns, Dock.Right);
        top.Children.Add(topBtns);
        top.Children.Add(info);

        viewHost.Child = new Grid { Children = { image, touch } };
        viewHost.SizeChanged += (_, _) => dirty = true;

        var controls = new StackPanel
        {
            Margin = new Thickness(8),
            Spacing = 6,
            Children =
            {
                clipBox,
                new DockPanel
                {
                    LastChildFill = true,
                    Children = { playBtn, speedBox, timeLabel, timeSlider }
                }
            }
        };
        DockPanel.SetDock(playBtn, Dock.Left);
        DockPanel.SetDock(speedBox, Dock.Left);
        DockPanel.SetDock(timeLabel, Dock.Right);
        playBtn.Margin = new Thickness(0, 0, 8, 0);
        speedBox.Margin = new Thickness(0, 0, 8, 0);
        timeLabel.Margin = new Thickness(8, 0, 0, 0);

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(viewHost, 1);
        Grid.SetRow(controls, 2);
        grid.Children.Add(top);
        grid.Children.Add(viewHost);
        grid.Children.Add(controls);
        Content = new ThemeVariantScope
        {
            RequestedThemeVariant = ThemeVariant.Dark,
            Child = new Border { Background = new SolidColorBrush(Color.Parse("#FF0E1013")), Child = grid }
        };
        info.Foreground = Brushes.White;

        WireTouch();

        clipBox.SelectionChanged += async (_, _) => await SelectClipAsync();
        playBtn.Click += (_, _) =>
        {
            playing = !playing;
            playBtn.Content = playing ? "Pause" : "Play";
        };
        speedBox.SelectionChanged += (_, _) =>
        {
            speed = speedBox.SelectedIndex switch { 0 => 0.25f, 1 => 0.5f, 3 => 2f, _ => 1f };
        };
        timeSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty && !settingSlider && clip != null)
            {
                time = (float)timeSlider.Value;
                dirty = true;
            }
        };

        timer.Tick += (_, _) => Tick();
        lastTick = clock.Elapsed.TotalSeconds;
        timer.Start();
    }

    private void Close()
    {
        closed = true;
        timer.Stop();
        onClose();
    }

    // ---------- touch ----------

    private void WireTouch()
    {
        touch.PointerPressed += (_, e) =>
        {
            pointers[e.Pointer.Id] = e.GetPosition(touch);
            e.Pointer.Capture(touch);
        };
        touch.PointerMoved += (_, e) =>
        {
            int id = e.Pointer.Id;
            if (!pointers.TryGetValue(id, out Point old)) return;
            Point p = e.GetPosition(touch);

            if (pointers.Count == 1)
            {
                cam.Yaw -= (float)(p.X - old.X) * 0.01f;
                cam.Pitch = Math.Clamp(cam.Pitch + (float)(p.Y - old.Y) * 0.01f, -1.5f, 1.5f);
            }
            else if (pointers.Count >= 2)
            {
                Point other = pointers.First(kv => kv.Key != id).Value;
                double d0 = Dist(old, other), d1 = Dist(p, other);
                if (d0 > 1 && d1 > 1) ZoomBy((float)(d0 / d1));
            }
            pointers[id] = p;
            dirty = true;
        };
        touch.PointerReleased += (_, e) => pointers.Remove(e.Pointer.Id);
        touch.PointerCaptureLost += (_, e) => pointers.Remove(e.Pointer.Id);
        touch.PointerWheelChanged += (_, e) =>
        {
            ZoomBy(e.Delta.Y > 0 ? 0.9f : 1.1f);
            dirty = true;
        };
    }

    private static double Dist(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private void ZoomBy(float factor)
        => cam.Distance = Math.Clamp(cam.Distance * factor, scene.Radius * 0.3f, scene.Radius * 25f);

    // ---------- animation ----------

    private async Task SelectClipAsync()
    {
        int idx = clipBox.SelectedIndex;
        clip = null;
        tracks = null;
        time = 0;
        playing = false;
        playBtn.Content = "Play";
        playBtn.IsEnabled = false;
        timeSlider.IsEnabled = false;
        timeLabel.Text = "";
        dirty = true;
        if (idx <= 0 || idx - 1 >= clipRows.Count) return;

        AssetRow row = clipRows[idx - 1];
        info.Text = "Loading " + row.Name + "...";
        string? err = null;
        AnimClipData? data = await Task.Run(() =>
        {
            var c = AnimClipOps.Decode(session, row, out string? e);
            err = e;
            return c;
        });
        if (data == null) { info.Text = row.Name + ": " + err; return; }

        AnimTrack?[] bound = scene.BindClip(data, out int matched);
        if (matched == 0)
        {
            info.Text = $"{row.Name}: none of its {data.TrackCount} bone curves match this model's bones.";
            return;
        }

        clip = data;
        tracks = bound;
        settingSlider = true;
        timeSlider.Maximum = Math.Max(0.01f, data.Length);
        timeSlider.Value = 0;
        settingSlider = false;
        timeSlider.IsEnabled = true;
        playBtn.IsEnabled = true;
        playing = true;
        playBtn.Content = "Pause";
        info.Text = $"{data.Name}: {matched} of {data.TrackCount} curves matched, {data.Length:0.0}s";
    }

    // ---------- render loop ----------

    private void Tick()
    {
        if (closed) return;
        double now = clock.Elapsed.TotalSeconds;
        double dt = Math.Min(0.1, now - lastTick);
        lastTick = now;

        if (playing && clip != null)
        {
            time += (float)(dt * speed);
            if (time > clip.Length) time %= clip.Length;
            settingSlider = true;
            timeSlider.Value = time;
            settingSlider = false;
            timeLabel.Text = $"{time:0.00}/{clip.Length:0.00}s";
            dirty = true;
        }
        else if (clip != null)
        {
            timeLabel.Text = $"{time:0.00}/{clip.Length:0.00}s";
        }

        if (!dirty || rendering) return;
        double bwPx = viewHost.Bounds.Width, bhPx = viewHost.Bounds.Height;
        if (bwPx < 16 || bhPx < 16) return;

        int w = (int)Math.Min(480, bwPx);
        int h = Math.Max(32, (int)(bhPx * w / bwPx));
        if (bmp == null || w != bw || h != bh)
        {
            bw = w; bh = h;
            pixels = new int[w * h];
            bmp = new WriteableBitmap(new PixelSize(w, h), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            image.Source = bmp;
        }

        dirty = false;
        rendering = true;
        var camSnap = new OrbitCamera { Yaw = cam.Yaw, Pitch = cam.Pitch, Distance = cam.Distance, Target = cam.Target };
        var tr = tracks;
        float t = time;
        int[] buffer = pixels;
        WriteableBitmap target = bmp;

        Task.Run(() =>
        {
            try
            {
                scene.Pose(tr, t, pos, nrm);
                renderer.Render(scene, pos, nrm, camSnap, w, h, buffer);
                return (string?)null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }).ContinueWith(task => Dispatcher.UIThread.Post(() =>
        {
            rendering = false;
            if (closed) return;
            if (task.Result != null) { info.Text = "Render error: " + task.Result; return; }
            using (var fb = target.Lock())
            {
                if (fb.RowBytes == w * 4)
                    Marshal.Copy(buffer, 0, fb.Address, w * h);
                else
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(buffer, y * w, fb.Address + y * fb.RowBytes, w);
            }
            image.InvalidateVisual();
        }));
    }
}
