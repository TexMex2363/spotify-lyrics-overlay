using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using LyricsOverlay.Models;

namespace LyricsOverlay.Views
{
    /// <summary>
    /// Stellt Songtexte in einem der drei Modi dar. Wird vom Overlay und von der Live-Vorschau
    /// im Design-Editor gleichermaßen verwendet. Aktualisiert die Darstellung nur, wenn sich
    /// die aktuelle Zeile ändert (geringe CPU-Last).
    /// </summary>
    public sealed class LyricsPresenter : Grid
    {
        private readonly Canvas _viewport = new() { ClipToBounds = true };
        private readonly StackPanel _stack = new();
        private readonly TranslateTransform _scroll = new();
        private readonly Grid _singleHost = new();
        private readonly TextBlock _singleA = new();
        private readonly TextBlock _singleB = new();
        private bool _singleAFront = true;
        private readonly List<TextBlock> _lineBlocks = new();

        private DisplayMode _mode = DisplayMode.Karaoke;
        private ModeStyle _style = ModeStyle.CreateDefault(DisplayMode.Karaoke);
        private LyricsDocument _doc = LyricsDocument.Empty;
        private string? _message = "";
        private int _current = int.MinValue;
        private double _plainProgress;

        public LyricsPresenter()
        {
            _stack.RenderTransform = _scroll;
            _viewport.Children.Add(_stack);
            Children.Add(_viewport);

            foreach (var tb in new[] { _singleA, _singleB })
            {
                tb.TextWrapping = TextWrapping.Wrap;
                tb.TextTrimming = TextTrimming.CharacterEllipsis;
                tb.VerticalAlignment = VerticalAlignment.Center;
                tb.Opacity = 0;
                _singleHost.Children.Add(tb);
            }
            Children.Add(_singleHost);

            SizeChanged += (_, _) =>
            {
                _stack.Width = Math.Max(0, ActualWidth);
                Reposition(false);
            };
            RenderOptions.SetClearTypeHint(this, ClearTypeHint.Auto);
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        }

        public DisplayMode Mode => _mode;
        public int CurrentIndex => _current;

        // ------------------------------------------------------------------ Öffentliche API

        public void ApplyStyle(ModeStyle style, DisplayMode mode)
        {
            bool modeChanged = mode != _mode;
            _style = style;
            _mode = mode;

            var shadow = style.TextShadow
                ? new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1.2, Direction = 270, Opacity = 0.85, Color = Colors.Black, RenderingBias = RenderingBias.Performance }
                : null;
            _viewport.Effect = shadow;
            _singleHost.Effect = shadow;

            bool minimal = mode == DisplayMode.Minimal;
            _viewport.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
            _singleHost.Visibility = minimal ? Visibility.Visible : Visibility.Collapsed;

            foreach (var tb in new[] { _singleA, _singleB }) ApplyTextStyle(tb, emphasize: true);
            if (minimal) RenderSingle(animate: false, force: true);

            if (modeChanged) Rebuild();
            else
            {
                foreach (var tb in _lineBlocks) ApplyTextStyle(tb, false);
                UpdateLineVisuals(false);
                Reposition(false);
            }
        }

        public void SetLyrics(LyricsDocument doc)
        {
            _doc = doc ?? LyricsDocument.Empty;
            _message = null;
            _current = int.MinValue;
            _plainProgress = 0;
            Rebuild();
        }

        /// <summary>Zeigt einen Hinweistext statt Lyrics (z. B. „Keine Lyrics gefunden“).</summary>
        public void SetMessage(string message)
        {
            _doc = LyricsDocument.Empty;
            _message = message;
            _current = int.MinValue;
            Rebuild();
        }

        /// <summary>Setzt die aktuell gesungene Zeile (synchronisierte Lyrics).</summary>
        public void SetCurrentIndex(int index, bool animate = true)
        {
            if (index == _current) return;
            _current = index;
            if (_mode == DisplayMode.Minimal) RenderSingle(animate && _style.Animations, false);
            else
            {
                UpdateLineVisuals(animate && _style.Animations);
                Reposition(animate && _style.Animations);
            }
        }

        /// <summary>Fortschritt 0..1 für unsynchronisierte Lyrics (proportionales Scrollen).</summary>
        public void SetPlainProgress(double progress)
        {
            progress = Math.Clamp(progress, 0, 1);
            if (Math.Abs(progress - _plainProgress) < 0.002) return;
            _plainProgress = progress;
            if (_doc.Kind != LyricsKind.Plain) return;
            if (_mode == DisplayMode.Minimal)
            {
                int idx = ApproxPlainIndex();
                if (idx != _current) { _current = idx; RenderSingle(_style.Animations, false); }
            }
            else Reposition(false);
        }

        // ------------------------------------------------------------------ Aufbau

        private void Rebuild()
        {
            _stack.Children.Clear();
            _lineBlocks.Clear();
            _scroll.BeginAnimation(TranslateTransform.YProperty, null);
            _scroll.Y = 0;

            if (_mode == DisplayMode.Minimal)
            {
                RenderSingle(false, true);
                return;
            }

            if (_message != null || _doc.Lines.Count == 0)
            {
                var tb = NewLine(_message ?? Placeholder());
                tb.Opacity = 0.75;
                _stack.Children.Add(tb);
                _lineBlocks.Add(tb);
                Dispatcher.BeginInvoke(new Action(() => Reposition(false)), System.Windows.Threading.DispatcherPriority.Loaded);
                return;
            }

            foreach (var line in _doc.Lines)
            {
                var tb = NewLine(line.Text.Length == 0 ? (_doc.IsSynced ? "♪" : " ") : line.Text);
                _stack.Children.Add(tb);
                _lineBlocks.Add(tb);
            }
            UpdateLineVisuals(false);
            Dispatcher.BeginInvoke(new Action(() => Reposition(false)), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private string Placeholder() => _doc.Kind == LyricsKind.Instrumental ? "♪ Instrumental ♪" : "";

        private TextBlock NewLine(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                RenderTransformOrigin = AlignmentOrigin(),
                RenderTransform = new ScaleTransform(1, 1)
            };
            ApplyTextStyle(tb, false);
            return tb;
        }

        private Point AlignmentOrigin() => _style.Alignment switch
        {
            OverlayTextAlignment.Left => new Point(0, 0.5),
            OverlayTextAlignment.Right => new Point(1, 0.5),
            _ => new Point(0.5, 0.5)
        };

        private void ApplyTextStyle(TextBlock tb, bool emphasize)
        {
            tb.FontFamily = StyleHelpers.ParseFont(_style.FontFamily);
            tb.FontSize = _style.FontSize;
            tb.FontWeight = StyleHelpers.ParseWeight(_style.FontWeight);
            tb.TextAlignment = StyleHelpers.ToTextAlignment(_style.Alignment);
            tb.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            tb.LineHeight = Math.Max(1, _style.FontSize * _style.LineSpacing);
            tb.Margin = new Thickness(0, 0, 0, Math.Max(0, _style.FontSize * (_style.LineSpacing - 1) * 0.6));
            tb.RenderTransformOrigin = AlignmentOrigin();
            if (emphasize)
            {
                tb.Foreground = StyleHelpers.Brush(_style.HighlightCurrent ? _style.HighlightColor : _style.TextColor, Colors.White);
                tb.HorizontalAlignment = HorizontalAlignment.Stretch;
                tb.Margin = new Thickness(0);
                tb.MaxHeight = double.PositiveInfinity;
            }
        }

        // ------------------------------------------------------------------ Karaoke / Normal

        private void UpdateLineVisuals(bool animate)
        {
            if (_lineBlocks.Count == 0 || _message != null || _doc.Lines.Count == 0) return;

            bool synced = _doc.IsSynced;
            var text = StyleHelpers.ParseColor(_style.TextColor, Colors.White);
            var hi = StyleHelpers.ParseColor(_style.HighlightColor, Color.FromRgb(0x1E, 0xD7, 0x60));
            var past = StyleHelpers.ParseColor(_style.PastColor, Colors.Gray);
            int half = Math.Max(0, (_style.VisibleLines - 1) / 2);
            var dur = TimeSpan.FromMilliseconds(_style.AnimationMs);

            for (int i = 0; i < _lineBlocks.Count; i++)
            {
                var tb = _lineBlocks[i];
                Color color;
                double opacity;
                double scale = 1.0;

                if (!synced)
                {
                    color = text;
                    opacity = 1;
                }
                else if (_mode == DisplayMode.Karaoke)
                {
                    if (i == _current) { color = hi; opacity = 1; scale = 1.06; }
                    else if (i < _current) { color = past; opacity = 0.75; }
                    else { color = text; opacity = 0.9; }

                    int dist = _current < 0 ? i + 1 : Math.Abs(i - _current);
                    if (dist > half) opacity = 0;
                    else if (half > 0 && dist == half) opacity *= 0.45; // weicher Rand
                }
                else // Normal
                {
                    bool isCur = i == _current && _style.HighlightCurrent;
                    color = isCur ? hi : (i < _current ? past : text);
                    opacity = isCur ? 1 : (i < _current ? 0.85 : 0.95);
                }

                SetForeground(tb, color, animate, dur);
                SetDouble(tb, OpacityProperty, opacity, animate, dur);
                if (tb.RenderTransform is ScaleTransform st)
                {
                    SetDouble(st, ScaleTransform.ScaleXProperty, scale, animate, dur);
                    SetDouble(st, ScaleTransform.ScaleYProperty, scale, animate, dur);
                }
            }
        }

        private static void SetForeground(TextBlock tb, Color c, bool animate, TimeSpan dur)
        {
            if (tb.Foreground is SolidColorBrush b && !b.IsFrozen)
            {
                if (animate) b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, dur) { EasingFunction = Ease });
                else { b.BeginAnimation(SolidColorBrush.ColorProperty, null); b.Color = c; }
            }
            else tb.Foreground = new SolidColorBrush(c);
        }

        private static readonly IEasingFunction Ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        private static void SetDouble(IAnimatable target, DependencyProperty dp, double value, bool animate, TimeSpan dur)
        {
            if (animate) target.BeginAnimation(dp, new DoubleAnimation(value, dur) { EasingFunction = Ease });
            else
            {
                target.BeginAnimation(dp, null);
                ((DependencyObject)target).SetValue(dp, value);
            }
        }

        /// <summary>Scrollt so, dass die aktuelle Zeile mittig (Karaoke) bzw. im oberen Drittel (Normal) steht.</summary>
        private void Reposition(bool animate)
        {
            if (_mode == DisplayMode.Minimal || _lineBlocks.Count == 0) return;
            double viewH = ActualHeight;
            if (viewH <= 0) return;
            _stack.UpdateLayout();

            double target;
            if (_message != null || _doc.Lines.Count == 0)
            {
                target = (viewH - _stack.ActualHeight) / 2;
            }
            else if (_doc.IsSynced)
            {
                int idx = Math.Clamp(_current < 0 ? 0 : _current, 0, _lineBlocks.Count - 1);
                double y = 0;
                for (int i = 0; i < idx; i++) y += Outer(_lineBlocks[i]);
                double h = Outer(_lineBlocks[idx]);
                double anchor = _mode == DisplayMode.Karaoke ? viewH / 2 : Math.Min(viewH / 3, viewH / 2);
                target = anchor - (y + h / 2);
                // Normal-Modus: am Anfang nicht unnötig nach unten schieben
                if (_mode == DisplayMode.Normal) target = Math.Min(0, target);
                if (_mode == DisplayMode.Normal && _stack.ActualHeight > viewH)
                    target = Math.Max(viewH - _stack.ActualHeight, target);
                if (_mode == DisplayMode.Normal && _stack.ActualHeight <= viewH) target = 0;
            }
            else
            {
                // unsynchronisiert: proportional zum Songfortschritt scrollen
                double overflow = Math.Max(0, _stack.ActualHeight - viewH);
                target = -overflow * _plainProgress;
            }

            if (animate)
                _scroll.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(target, TimeSpan.FromMilliseconds(_style.AnimationMs * 1.3)) { EasingFunction = Ease });
            else
            {
                _scroll.BeginAnimation(TranslateTransform.YProperty, null);
                _scroll.Y = target;
            }
        }

        private static double Outer(FrameworkElement e) => e.ActualHeight + e.Margin.Top + e.Margin.Bottom;

        // ------------------------------------------------------------------ Minimal

        private int ApproxPlainIndex()
        {
            if (_doc.Lines.Count == 0) return -1;
            int idx = (int)Math.Floor(_plainProgress * _doc.Lines.Count);
            idx = Math.Clamp(idx, 0, _doc.Lines.Count - 1);
            while (idx > 0 && _doc.Lines[idx].Text.Length == 0) idx--;
            return idx;
        }

        private string SingleText()
        {
            if (_message != null) return _message;
            if (_doc.Kind == LyricsKind.Instrumental) return "♪ Instrumental ♪";
            if (_doc.Lines.Count == 0) return "";
            int idx = _doc.IsSynced ? _current : (_current == int.MinValue ? ApproxPlainIndex() : _current);
            if (idx < 0 || idx >= _doc.Lines.Count) return _doc.IsSynced ? "♪" : _doc.Lines[0].Text;
            var t = _doc.Lines[idx].Text;
            return t.Length == 0 ? "♪" : t;
        }

        private void RenderSingle(bool animate, bool force)
        {
            var text = SingleText();
            var front = _singleAFront ? _singleA : _singleB;
            var back = _singleAFront ? _singleB : _singleA;

            foreach (var tb in new[] { _singleA, _singleB })
            {
                tb.HorizontalAlignment = HorizontalAlignment.Stretch;
                tb.TextAlignment = StyleHelpers.ToTextAlignment(_style.Alignment);
                tb.Foreground = StyleHelpers.Brush(_style.HighlightCurrent ? _style.HighlightColor : _style.TextColor, Colors.White);
            }
            if (_message != null) front.Foreground = back.Foreground = StyleHelpers.Brush(_style.TextColor, Colors.White, 0.75);

            if (!force && front.Text == text && front.Opacity > 0.5) return;

            if (!animate)
            {
                front.BeginAnimation(OpacityProperty, null);
                back.BeginAnimation(OpacityProperty, null);
                front.Text = text;
                front.Opacity = 1;
                back.Opacity = 0;
                return;
            }

            var dur = TimeSpan.FromMilliseconds(_style.AnimationMs);
            back.Text = text;
            back.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = Ease });
            front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, dur) { EasingFunction = Ease });
            _singleAFront = !_singleAFront;
        }
    }
}
