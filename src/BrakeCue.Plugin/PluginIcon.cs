using System.Windows;
using System.Windows.Media;

namespace BrakeCuePlugin
{
    /// <summary>Left-menu icon drawn in code (a pedal with a vibration arc), so no resources are needed.</summary>
    internal static class PluginIcon
    {
        private static ImageSource _icon;

        public static ImageSource Create()
        {
            if (_icon != null) return _icon;

            var brush = Brushes.White;
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
            group.Children.Add(new GeometryDrawing(brush, null, Geometry.Parse("M7,4 L15,4 L17,18 L5,18 Z")));
            group.Children.Add(new GeometryDrawing(null, new Pen(brush, 1.6), Geometry.Parse("M19,8 Q21.5,11 19,14 M21,6 Q25,11 21,16")));
            group.Children.Add(new GeometryDrawing(brush, null, new RectangleGeometry(new Rect(9, 18, 4, 3))));

            var image = new DrawingImage(group);
            image.Freeze();
            _icon = image;
            return _icon;
        }
    }
}
