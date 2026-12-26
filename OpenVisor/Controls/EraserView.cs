using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Gueder798.Inking.Erasing;

namespace OpenVisor.Controls
{
    public class EraserView : Control, IEraserView
    {
        // 与 App.axaml 中的键名一致
        public const string BodyBrushKey = "EraserViewBodyBrush";
        public const string StripeBrushKey = "EraserViewStripeBrush";
        public const string StripeShadowBrushKey = "EraserViewStripeShadowBrush";

        private readonly TranslateTransform _translateTransform;
        private readonly ScaleTransform _scaleTransform;

        // 无描边：body 直接占满整个形状，不再用 border 几何露出一圈边
        private readonly Geometry _rectBody;
        private readonly Geometry _rectStripe1, _rectStripe2;
        private readonly Geometry _rectStripe1Shadow, _rectStripe2Shadow;

        private readonly Geometry _circleBody;
        private readonly Geometry _circleStripe1, _circleStripe2;
        private readonly Geometry _circleStripe1Shadow, _circleStripe2Shadow;

        private Size _currentEraserSize;
        private bool _isCircle;

        public EraserView()
        {
            // body 占满外框（原先 border 0,0,38,56 / body 1,1,36,54 会露一圈描边）
            _rectBody = RoundRect(0, 0, 38, 56, 4);
            _rectStripe1 = RoundRect(12, 17, 5, 22, 2.5);
            _rectStripe2 = RoundRect(21, 17, 5, 22, 2.5);
            _rectStripe1Shadow = RoundRect(11.5, 16.5, 6, 23, 3);
            _rectStripe2Shadow = RoundRect(20.5, 16.5, 6, 23, 3);

            _circleBody = new EllipseGeometry(new Rect(0, 0, 56, 56));
            _circleStripe1 = RoundRect(21, 17, 5, 22, 2.5);
            _circleStripe2 = RoundRect(30, 17, 5, 22, 2.5);
            _circleStripe1Shadow = RoundRect(20.5, 16.5, 6, 23, 3);
            _circleStripe2Shadow = RoundRect(29.5, 16.5, 6, 23, 3);

            Width = 38;
            Height = 56;
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            IsHitTestVisible = false;

            _translateTransform = new TranslateTransform();
            _scaleTransform = new ScaleTransform();

            var transformGroup = new TransformGroup();
            transformGroup.Children.Add(_scaleTransform);
            transformGroup.Children.Add(_translateTransform);
            RenderTransform = transformGroup;

            // 关键：以左上角为缩放原点，配合 Move() 里减去显示尺寸的一半来居中
            RenderTransformOrigin =
                new Avalonia.RelativePoint(0, 0, RelativeUnit.Relative);

            _currentEraserSize = new Size(Width, Height);
        }

        private static RectangleGeometry RoundRect(double x, double y, double w, double h, double r)
            => new(new Rect(x, y, w, h), r, r);

        /// <summary>
        /// 主题切换会改变 ActualThemeVariant，这里触发重绘，
        /// Render 里再按新主题重新取资源。
        /// </summary>
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property.Name == "ActualThemeVariant")
                InvalidateVisual();
        }

        /// <summary>从 App.axaml 的主题字典里取画笔（必须用控件自身解析主题）。</summary>
        private IBrush GetBrush(string key)
        {
            if (TryGetResource(key, ActualThemeVariant, out var resource) && resource is IBrush brush)
                return brush;

            if (Application.Current is { } app
                && app.TryGetResource(key, ActualThemeVariant, out resource)
                && resource is IBrush appBrush)
                return appBrush;

            return Brushes.Transparent;
        }

        public bool IsCircle
        {
            get => _isCircle;
            set
            {
                if (_isCircle == value) return;
                _isCircle = value;
                Width = value ? 56 : 38;
                Height = 56;
                _scaleTransform.ScaleX = _currentEraserSize.Width / Width;
                _scaleTransform.ScaleY = _currentEraserSize.Height / Height;
                InvalidateVisual();
            }
        }

        public void Move(Point position)
        {
            _translateTransform.X = position.X - _currentEraserSize.Width / 2;
            _translateTransform.Y = position.Y - _currentEraserSize.Height / 2;
        }

        public void SetEraserSize(Size size)
        {
            if (size.Width <= 0 || size.Height <= 0) return;
            _scaleTransform.ScaleX = size.Width / Width;
            _scaleTransform.ScaleY = size.Height / Height;
            _currentEraserSize = size;
        }

        public override void Render(DrawingContext context)
        {
            var body = GetBrush(BodyBrushKey);
            var stripe = GetBrush(StripeBrushKey);
            var shadow = GetBrush(StripeShadowBrushKey);

            if (_isCircle)
            {
                context.DrawGeometry(body, null, _circleBody);
                DrawStripe(context, shadow, stripe, _circleStripe1Shadow, _circleStripe1);
                DrawStripe(context, shadow, stripe, _circleStripe2Shadow, _circleStripe2);
            }
            else
            {
                context.DrawGeometry(body, null, _rectBody);
                DrawStripe(context, shadow, stripe, _rectStripe1Shadow, _rectStripe1);
                DrawStripe(context, shadow, stripe, _rectStripe2Shadow, _rectStripe2);
            }
        }

        private static void DrawStripe(
            DrawingContext context, IBrush shadow, IBrush stripe,
            Geometry shadowGeometry, Geometry stripeGeometry)
        {
            context.DrawGeometry(shadow, null, shadowGeometry);
            context.DrawGeometry(stripe, null, stripeGeometry);
        }
    }
}
