using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Controls.Shapes;
using Avalonia.VisualTree;
using GrimDawnCompanion.Core;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GrimDawnCompanion.App;

public partial class NavigationOverlayWindow : Window
{
    private const double ReferenceHeight = 1080;
    private const double ReferenceMinimapDiameter = 230;
    public string AlignmentStatus { get; private set; } = "Waiting for the game's minimap.";

    public NavigationOverlayWindow()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public int? UpdateOverlay(WorldPosition player, IEnumerable<WorldMarkerRecord> catalog,
        IReadOnlyCollection<string> activeQuestPaths, bool showQuests, bool showPointsOfInterest,
        int? gameProcessId, double horizontalOffset, double verticalOffset, double overlayScale, double displayRange,
        string? currentLevelPath = null, bool automaticAlignment = true, MinimapGeometry? minimap = null,
        QuestNavigationState? questState = null, PoiFilter poiFilter = PoiFilter.All)
    {
        displayRange = Math.Clamp(displayRange, 25, 100);
        overlayScale = Math.Clamp(overlayScale, 0.6, 1.5);
        if (!TryGetGameSurface(gameProcessId, out var surface))
        {
            Hide();
            return null;
        }

        if (automaticAlignment && minimap?.Projection is null)
        {
            AlignmentStatus = "Waiting for a visible minimap with a supported camera/zoom; overlay hidden.";
            Hide();
            return null;
        }

        if (!IsVisible) Show();

        // Position the window over the game surface
        var scale = Screens.Primary?.Scaling ?? 1.0;
        var width = surface.Width / scale;
        var height = surface.Height / scale;
        Position = new PixelPoint((int)(surface.Left / scale), (int)(surface.Top / scale));
        Width = width;
        Height = height;

        KeepAboveGame();

        var hudScale = height / ReferenceHeight;
        var diameter = Math.Clamp(ReferenceMinimapDiameter * hudScale * overlayScale, 130, height * 0.45);
        var rightInset = 14 * hudScale;
        var topInset = 14 * hudScale;
        var radarLeft = width - diameter - rightInset + horizontalOffset;
        var radarTop = topInset + verticalOffset;
        if (automaticAlignment)
        {
            var rectangle = minimap!.ToClient(width, height);
            if (Math.Abs(rectangle.Width - rectangle.Height) > Math.Max(rectangle.Width, rectangle.Height) * .02)
            {
                AlignmentStatus = "Waiting for game rendering to match the resized window.";
                Hide();
                return null;
            }
            radarLeft = rectangle.Left;
            radarTop = rectangle.Top;
            diameter = Math.Min(rectangle.Width, rectangle.Height);
            AlignmentStatus = $"Automatic • minimap {minimap.Width:0} px • range {minimap.Projection!.DisplayRange:0.0} u • zoom and rotation matched";
        }
        else AlignmentStatus = "Manual calibration • automatic alignment is off.";
        GuideRing.IsVisible = !automaticAlignment;
        PlayerMarker.IsVisible = !automaticAlignment;
        PositionRadarElements(radarLeft, radarTop, diameter);
        MarkerCanvas.Children.Clear();

        var candidates = NavigationOverlayProjection.Build(player, catalog, activeQuestPaths,
            showQuests, showPointsOfInterest, displayRange, currentLevelPath, automaticAlignment ? minimap!.Projection : null, questState, poiFilter);
        var hoverTargets = new List<HoverTarget>();

        foreach (var point in candidates)
        {
            var quest = point.Marker.Category == "Quest Objective";
            var center = diameter / 2;
            var x = center + point.HorizontalRatio * center;
            var y = center + point.VerticalRatio * center;
            var glyphScale = Math.Clamp(diameter / ReferenceMinimapDiameter, 0.75, 2.25);
            var markerSize = (quest ? 13 : 8) * glyphScale;
            Control marker = quest ? CreateQuestStar(markerSize) : new Ellipse
            {
                Width = markerSize,
                Height = markerSize,
                Fill = new SolidColorBrush((Color)ColorConverter.Parse(PoiColor(point.Marker.Category))),
                Stroke = new SolidColorBrush(Color.FromArgb(220, 8, 17, 29)),
                StrokeThickness = Math.Max(1, 1.25 * glyphScale),
                Opacity = point.IsDistant ? 0.88 : 0.98
            };
            Canvas.SetLeft(marker, x - markerSize / 2);
            Canvas.SetTop(marker, y - markerSize / 2);
            MarkerCanvas.Children.Add(marker);
            hoverTargets.Add(new HoverTarget(point, radarLeft + x, radarTop + y,
                Math.Max(10, markerSize * 0.75)));
        }
        UpdateHoverTooltip(surface, hoverTargets, width, height);
        return candidates.Count;
    }

    private static Polygon CreateQuestStar(double size)
    {
        var points = new List<Point>();
        var center = size / 2;
        for (var index = 0; index < 10; ++index)
        {
            var angle = -Math.PI / 2 + index * Math.PI / 5;
            var radius = index % 2 == 0 ? center : center * 0.43;
            points.Add(new Point(center + Math.Cos(angle) * radius, center + Math.Sin(angle) * radius));
        }
        return new Polygon
        {
            Width = size,
            Height = size,
            Points = points,
            Fill = new SolidColorBrush((Color)ColorConverter.Parse("#FFFFC44D")),
            Stroke = new SolidColorBrush(Color.FromArgb(235, 8, 17, 29)),
            StrokeThickness = Math.Max(1.2, size / 9),
            Stretch = Stretch.None
        };
    }

    private void UpdateHoverTooltip(GameSurface surface, IReadOnlyList<HoverTarget> targets, double surfaceWidth, double surfaceHeight)
    {
        // Get cursor position relative to this window
        var client = PlatformImpl!.ClientPosition;
        var cursorX = client.X - Position.X;
        var cursorY = client.Y - Position.Y;

        var nearest = targets
            .Select(target => new { Target = target, Distance = Math.Sqrt(
                Math.Pow(target.CenterX - cursorX, 2) + Math.Pow(target.CenterY - cursorY, 2)) })
            .OrderBy(item => item.Distance)
            .FirstOrDefault();
        var radarLeft = Canvas.GetLeft(GuideRing);
        var radarTop = Canvas.GetTop(GuideRing);
        var radarRadius = GuideRing.Width / 2;
        var radarCenterX = radarLeft + radarRadius;
        var radarCenterY = radarTop + radarRadius;
        var cursorInRadar = Math.Pow(cursorX - radarCenterX, 2) + Math.Pow(cursorY - radarCenterY, 2) <=
                            Math.Pow(radarRadius + 4, 2);
        var hovered = nearest is not null && (cursorInRadar || nearest.Distance <= nearest.Target.HitRadius)
            ? nearest.Target
            : null;
        if (hovered is null)
        {
            HoverTooltip.IsVisible = false;
            return;
        }

        var point = hovered.Point;
        HoverTitle.Text = point.Marker.DisplayName ?? point.Marker.Category;
        HoverDetail.Text = point.IsDistant
            ? $"{point.Marker.Category} • {point.Distance:0} units away • direction only"
            : $"{point.Marker.Category} • {point.Distance:0} units away";
        if (point.Marker.IsSpawnArea) HoverDetail.Text += " • possible spawn area";
        HoverTooltip.IsVisible = true;
        HoverTooltip.Measure(new Size(270, double.PositiveInfinity));
        var width = Math.Max(120, HoverTooltip.DesiredSize.Width);
        var height = Math.Max(40, HoverTooltip.DesiredSize.Height);
        Canvas.SetLeft(HoverTooltip, Math.Clamp(cursorX + 14, 8, Math.Max(8, surfaceWidth - width - 8)));
        Canvas.SetTop(HoverTooltip, Math.Clamp(cursorY + 16, 8, Math.Max(8, surfaceHeight - height - 8)));
    }

    private void PositionRadarElements(double left, double top, double diameter)
    {
        GuideRing.Width = diameter;
        GuideRing.Height = diameter;
        Canvas.SetLeft(GuideRing, left);
        Canvas.SetTop(GuideRing, top);

        MarkerCanvas.Width = diameter;
        MarkerCanvas.Height = diameter;
        Canvas.SetLeft(MarkerCanvas, left);
        Canvas.SetTop(MarkerCanvas, top);

        var playerWidth = Math.Clamp(diameter / ReferenceMinimapDiameter * 13, 10, 26);
        var playerHeight = playerWidth * 1.18;
        PlayerMarker.Width = playerWidth;
        PlayerMarker.Height = playerHeight;
        Canvas.SetLeft(PlayerMarker, left + diameter / 2 - playerWidth / 2);
        Canvas.SetTop(PlayerMarker, top + diameter / 2 - playerHeight / 2);
    }

    private static string PoiColor(string category) => category switch
    {
        "Devotion Shrine" => "#FFFF914D",
        "Riftgate" or "Travel Utility" => "#FF5FA8FF",
        "One-Shot Chest" => "#FFFFDF70",
        _ => "#FF42E8C6"
    };

    private static bool TryGetGameSurface(int? gameProcessId, out GameSurface surface)
    {
        surface = default;
        if (gameProcessId is not int processId) return false;
        try
        {
            // On Linux/Wine, we can't easily get the game window geometry via Win32 APIs.
            // Use X11/Wayland screen bounds as a fallback. The overlay positioning
            // is primarily used in manual mode; automatic mode uses minimap projection.
            var screen = Screens.Primary;
            if (screen is null) return false;
            surface = new GameSurface(screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height);
            return true;
        }
        catch { }
        return false;
    }

    private void KeepAboveGame()
    {
        Topmost = true;
    }

    private sealed record HoverTarget(NavigationOverlayPoint Point, double CenterX, double CenterY, double HitRadius);
    private readonly record struct GameSurface(double Left, double Top, double Width, double Height);
}