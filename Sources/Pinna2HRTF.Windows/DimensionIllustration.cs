using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System.Globalization;
using Windows.Foundation;

namespace Pinna2HRTF.Windows;

internal sealed class DimensionIllustration : Canvas
{
    readonly Brush outline, labels;
    double width, depth, height, taper, neckDiameter, neckHeight;
    bool measuredNeck;
    bool torso;

    public DimensionIllustration(Brush outline, Brush labels)
    {
        this.outline = outline;
        this.labels = labels;
        Height = 190;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        SizeChanged += (_, _) => Draw();
    }

    public void ShowHead(GeometryValues? values, double taperPercent)
    {
        torso = false;
        width = values?.HeadDiameter ?? 0;
        depth = values?.HeadDepth ?? 0;
        height = values?.HeadHeight ?? 0;
        taper = taperPercent;
        Draw();
    }

    public void ShowTorso(string? widthText, string? depthText, string? heightText, GeometryValues? geometry = null)
    {
        torso = true;
        double.TryParse(widthText, NumberStyles.Float, CultureInfo.InvariantCulture, out width);
        double.TryParse(depthText, NumberStyles.Float, CultureInfo.InvariantCulture, out depth);
        double.TryParse(heightText, NumberStyles.Float, CultureInfo.InvariantCulture, out height);
        measuredNeck = geometry != null;
        neckDiameter = geometry?.NeckDiameter ?? width / 4;
        neckHeight = geometry?.NeckHeight ?? height;
        Draw();
    }

    void Label(string text, double x, double y, double labelWidth, bool vertical = false)
    {
        var label = new TextBlock { Text = text, FontSize = 11, Foreground = labels,
            TextAlignment = TextAlignment.Center, Width = labelWidth };
        if (vertical) label.RenderTransform = new RotateTransform { Angle = -90, CenterX = labelWidth / 2, CenterY = 8 };
        SetLeft(label, x); SetTop(label, y); Children.Add(label);
    }

    void Line(double x1, double y1, double x2, double y2)
    {
        Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = labels, StrokeThickness = 1 });
    }

    void Measure(double x, double y, double length, double value, bool vertical)
    {
        var text = value.ToString("0.0", CultureInfo.CurrentCulture) + " mm";
        if (vertical)
        {
            Line(x, y, x, y + length); Line(x - 3, y, x + 3, y); Line(x - 3, y + length, x + 3, y + length);
            Label(text, x - 30, y + length / 2 - 8, 80, true);
        }
        else
        {
            Line(x, y, x + length, y); Line(x, y - 3, x, y + 3); Line(x + length, y - 3, x + length, y + 3);
            Label(text, x + length / 2 - 45, y + 4, 90);
        }
    }

    void Draw()
    {
        Children.Clear();
        Visibility = double.IsFinite(width + depth + height) && width > 0 && depth > 0 && height > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Visibility != Visibility.Visible || ActualWidth < 100) return;
        var panel = ActualWidth / 2;
        var widest = torso ? width : width * (1 + width / 2 * Math.Abs(taper) / 10000);
        var scale = Math.Min((panel - 42) / widest, 110 / Math.Max(depth, torso ? height + neckHeight : height));
        for (var view = 0; view < 2; view++)
        {
            var centerX = panel * (view + .5) - 12;
            var shapeHeight = view == 0 ? depth : height;
            var centerY = torso ? 100 : 28 + 125 / 2.0;
            var halfWidth = width / 2 * scale;
            var halfHeight = shapeHeight / 2 * scale;
            var frontTop = centerY - (height + neckHeight) * scale / 2;
            var frontBottom = centerY + (height + neckHeight) * scale / 2;
            Label(view == 0 ? "Top" : "Front", view * panel, 2, panel - 24);
            var path = new Polyline { Stroke = outline, StrokeThickness = 1.2, Opacity = .8 };
            for (var step = 0; step <= 180; step++)
            {
                var angle = step / 180.0 * (torso && view == 1 ? Math.PI : Math.PI * 2);
                var x = Math.Cos(angle) * halfWidth;
                var y = Math.Sin(angle) * halfHeight;
                if (torso && view == 1) y = Math.Sin(angle) * shapeHeight * scale - (frontBottom - centerY);
                else if (view == 1) x *= 1 + width / 2 * Math.Sin(angle) * taper / 10000;
                path.Points.Add(new Point(centerX + x, centerY - y));
            }
            if (torso && view == 1)
            {
                path.Points.Clear();
                var joinAngle = Math.Acos(Math.Min(1, neckDiameter / width));
                for (var step = 0; step <= 45; step++)
                {
                    var angle = step / 45.0 * joinAngle;
                    path.Points.Add(new Point(centerX + Math.Cos(angle) * halfWidth, frontBottom - Math.Sin(angle) * height * scale));
                }
                path.Points.Add(new Point(centerX + neckDiameter * scale / 2, frontTop));
                path.Points.Add(new Point(centerX - neckDiameter * scale / 2, frontTop));
                for (var step = 0; step <= 45; step++)
                {
                    var angle = Math.PI - joinAngle + step / 45.0 * joinAngle;
                    path.Points.Add(new Point(centerX + Math.Cos(angle) * halfWidth, frontBottom - Math.Sin(angle) * height * scale));
                }
            }
            path.Points.Add(path.Points[0]);
            Children.Add(path);
            if (torso)
            {
                var neckWidth = neckDiameter * scale;
                if (view == 0)
                {
                    var neck = new Ellipse { Width = neckWidth, Height = neckWidth, Stroke = outline, StrokeThickness = 1.2 };
                    SetLeft(neck, centerX - neckWidth / 2); SetTop(neck, centerY - neckWidth / 2); Children.Add(neck);
                }
                else
                {
                    if (measuredNeck)
                    {
                        var text = neckDiameter.ToString("0.0", CultureInfo.CurrentCulture) + " mm";
                        Line(centerX - neckWidth / 2, frontTop - 7, centerX + neckWidth / 2, frontTop - 7);
                        Label(text, centerX - 45, frontTop - 25, 90);
                    }
                }
            }
            var bottom = torso && view == 1 ? frontBottom : centerY + halfHeight;
            var top = torso && view == 1 ? frontBottom - height * scale : centerY - halfHeight;
            Measure(centerX - halfWidth, bottom + 9, 2 * halfWidth, width, false);
            Measure(centerX + (torso ? halfWidth : widest * scale / 2) + 10, top, shapeHeight * scale, shapeHeight, true);
        }
        ToolTipService.SetToolTip(this, torso && !measuredNeck ? "Neck width follows the head radius. The neck is schematic until ear meshes are available." : null);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this,
            $"{(torso ? "Torso" : "Head")} dimensions: width {width:G5} mm, depth {depth:G5} mm, height {height:G5} mm");
    }
}
