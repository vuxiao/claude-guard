using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace ClaudeGuardStudio
{
    public static class Motion
    {
        public static void FadeSlideIn(UIElement el, double fromY = 12, int durationMs = 240)
        {
            if (el == null) return;
            var tt = new TranslateTransform(0, fromY);
            el.RenderTransform = tt;
            el.Opacity = 0;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease };
            var slide = new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease };

            el.BeginAnimation(UIElement.OpacityProperty, fade);
            tt.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        public static void PopScaleIn(UIElement el, int durationMs = 200)
        {
            if (el == null) return;
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            var st = new ScaleTransform(0.94, 0.94);
            el.RenderTransform = st;
            el.Opacity = 0;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease };
            var sx = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease };
            var sy = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease };

            el.BeginAnimation(UIElement.OpacityProperty, fade);
            st.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
        }

        public static void StartBreath(UIElement el)
        {
            if (el == null) return;
            var anim = new DoubleAnimation(1.0, 0.35, TimeSpan.FromMilliseconds(750))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            el.BeginAnimation(UIElement.OpacityProperty, anim);
        }

        public static void StopBreath(UIElement el)
        {
            if (el == null) return;
            el.BeginAnimation(UIElement.OpacityProperty, null);
            el.Opacity = 1.0;
        }
    }

    public class AppleModalHost
    {
        private readonly Grid hostOverlay;
        private readonly Window owner;
        private Ellipse activePulseDot;
        private TextBlock activeLoadingSub;
        private Action pendingCancel;

        public AppleModalHost(Window ownerWindow, Grid overlayGrid)
        {
            owner = ownerWindow;
            hostOverlay = overlayGrid;
        }

        private void ClearOverlayResources()
        {
            if (activePulseDot != null)
            {
                Motion.StopBreath(activePulseDot);
                activePulseDot = null;
            }
            activeLoadingSub = null;
            if (pendingCancel != null)
            {
                var cancel = pendingCancel;
                pendingCancel = null;
                try { cancel(); } catch { }
            }
            hostOverlay.BeginAnimation(UIElement.OpacityProperty, null);
            hostOverlay.Opacity = 1.0;
            hostOverlay.Children.Clear();
        }

        public Task ShowAlertAsync(string title, string message, string okText = "好的")
        {
            var tcs = new TaskCompletionSource<bool>();
            ShowInternal(title, message, false, null, okText, null, null, (confirmed, val) => tcs.TrySetResult(true));
            return tcs.Task;
        }

        public Task<bool> ShowConfirmAsync(string title, string message, string confirmText = "确认", string cancelText = "取消", bool isDanger = false)
        {
            var tcs = new TaskCompletionSource<bool>();
            ShowInternal(title, message, true, null, confirmText, cancelText, isDanger ? "danger" : "primary",
                (confirmed, val) => tcs.TrySetResult(confirmed));
            return tcs.Task;
        }

        public Task<string> ShowInputAsync(string title, string subtitle, string initialValue, string confirmText = "保存")
        {
            var tcs = new TaskCompletionSource<string>();
            ShowInternal(title, subtitle, true, initialValue ?? "", confirmText, "取消", "primary",
                (confirmed, val) => tcs.TrySetResult(confirmed ? val : null));
            return tcs.Task;
        }

        public void ShowLoading(string title, string subtitle)
        {
            ClearOverlayResources();
            hostOverlay.Visibility = Visibility.Visible;

            var backdrop = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(72, 16, 20, 30)),
                Opacity = 0
            };
            backdrop.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));

            var card = new Border
            {
                MinWidth = 360,
                MaxWidth = 460,
                Margin = new Thickness(24),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(230, 232, 238)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(18),
                Padding = new Thickness(24, 22, 24, 22),
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 30, ShadowDepth = 8, Direction = 270, Opacity = 0.14 }
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var pulseDot = new Ellipse
            {
                Width = 12,
                Height = 12,
                Fill = new SolidColorBrush(Color.FromRgb(0, 122, 255)),
                Margin = new Thickness(0, 4, 14, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            activePulseDot = pulseDot;
            Motion.StartBreath(pulseDot);
            Grid.SetColumn(pulseDot, 0);

            var txtStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txtStack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(29, 29, 31)),
                TextWrapping = TextWrapping.Wrap
            });
            activeLoadingSub = new TextBlock
            {
                Text = subtitle,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(110, 110, 115)),
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19
            };
            txtStack.Children.Add(activeLoadingSub);
            Grid.SetColumn(txtStack, 1);

            row.Children.Add(pulseDot);
            row.Children.Add(txtStack);
            card.Child = row;

            hostOverlay.Children.Add(backdrop);
            hostOverlay.Children.Add(card);
            Motion.PopScaleIn(card, 180);
        }

        public void UpdateLoading(string subtitle)
        {
            if (activeLoadingSub != null) activeLoadingSub.Text = subtitle ?? "";
        }

        public void HideLoading()
        {
            ClearOverlayResources();
            hostOverlay.Visibility = Visibility.Collapsed;
        }

        private void ShowInternal(
            string title, string message, bool showCancel, string inputInit,
            string okText, string cancelText, string okStyleKey, Action<bool, string> onDone)
        {
            // CRITICAL: clear any prior HoldEnd fade-out animation on hostOverlay so it is ALWAYS visible!
            hostOverlay.BeginAnimation(UIElement.OpacityProperty, null);
            hostOverlay.Opacity = 1.0;
            hostOverlay.Children.Clear();
            hostOverlay.Visibility = Visibility.Visible;

            var backdrop = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(88, 16, 20, 30)),
                Opacity = 0
            };
            backdrop.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));

            var card = new Border
            {
                MinWidth = 360,
                MaxWidth = 460,
                Margin = new Thickness(24),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(230, 232, 238)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(18),
                Padding = new Thickness(24, 22, 24, 20),
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 32, ShadowDepth = 8, Direction = 270, Opacity = 0.16 }
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 16.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(29, 29, 31)),
                TextWrapping = TextWrapping.Wrap
            });

            if (!string.IsNullOrEmpty(message))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = message,
                    FontSize = 13,
                    Foreground = new SolidColorBrush(Color.FromRgb(94, 94, 102)),
                    Margin = new Thickness(0, 10, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 20
                });
            }

            TextBox inputBox = null;
            if (inputInit != null)
            {
                inputBox = new TextBox
                {
                    Style = (Style)owner.FindResource("AppleTextBox"),
                    Text = inputInit,
                    Margin = new Thickness(0, 14, 0, 0)
                };
                stack.Children.Add(inputBox);
            }

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 20, 0, 0)
            };

            bool closed = false;
            pendingCancel = () =>
            {
                if (closed) return;
                closed = true;
                onDone(false, null);
            };
            Action<bool> closeAndFinish = confirmed =>
            {
                if (closed) return;
                closed = true;
                pendingCancel = null;
                string val = inputBox != null ? inputBox.Text : null;
                var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(130));
                fadeOut.Completed += (s, e) =>
                {
                    hostOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                    hostOverlay.Opacity = 1.0;
                    hostOverlay.Visibility = Visibility.Collapsed;
                    hostOverlay.Children.Clear();
                    onDone(confirmed, val);
                };
                hostOverlay.BeginAnimation(UIElement.OpacityProperty, fadeOut);
            };

            if (showCancel)
            {
                var btnCancel = new Button
                {
                    Style = (Style)owner.FindResource("SecondaryButton"),
                    Content = cancelText ?? "取消",
                    MinWidth = 76,
                    Margin = new Thickness(0, 0, 10, 0)
                };
                btnCancel.Click += (s, e) => closeAndFinish(false);
                btnRow.Children.Add(btnCancel);
            }

            var btnOk = new Button
            {
                Style = (Style)owner.FindResource(okStyleKey == "danger" ? "DangerButton" : "PrimaryButton"),
                Content = okText ?? "好的",
                MinWidth = 84
            };
            btnOk.Click += (s, e) => closeAndFinish(true);
            btnRow.Children.Add(btnOk);

            if (inputBox != null)
            {
                inputBox.KeyDown += (s, e) =>
                {
                    if (e.Key == Key.Enter) closeAndFinish(true);
                    else if (e.Key == Key.Escape) closeAndFinish(false);
                };
            }

            backdrop.MouseLeftButtonUp += (s, e) => { if (showCancel) closeAndFinish(false); };

            stack.Children.Add(btnRow);
            card.Child = stack;

            hostOverlay.Opacity = 1;
            hostOverlay.Children.Add(backdrop);
            hostOverlay.Children.Add(card);
            Motion.PopScaleIn(card, 200);

            if (inputBox != null)
            {
                inputBox.Focus();
                inputBox.SelectAll();
            }
        }
    }

    public class AppleToastHost
    {
        private readonly Border toastPill;
        private readonly Ellipse toastDot;
        private readonly TextBlock toastText;
        private int toastSeq = 0;

        public AppleToastHost(Border pill, Ellipse dot, TextBlock text)
        {
            toastPill = pill;
            toastDot = dot;
            toastText = text;
        }

        public async void Show(string message, string tone = "info", int durationMs = 2800)
        {
            int mySeq = ++toastSeq;
            Color dotCol = Color.FromRgb(0, 122, 255);
            if (tone == "ok") dotCol = Color.FromRgb(52, 199, 89);
            else if (tone == "warn") dotCol = Color.FromRgb(255, 149, 0);
            else if (tone == "fail") dotCol = Color.FromRgb(255, 59, 48);

            toastDot.Fill = new SolidColorBrush(dotCol);
            toastText.Text = message;
            toastPill.BeginAnimation(UIElement.OpacityProperty, null);
            toastPill.Opacity = 1.0;
            toastPill.Visibility = Visibility.Visible;
            Motion.FadeSlideIn(toastPill, 14, 220);

            await Task.Delay(durationMs);
            if (mySeq != toastSeq) return;

            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
            fadeOut.Completed += (s, e) =>
            {
                if (mySeq == toastSeq)
                {
                    toastPill.BeginAnimation(UIElement.OpacityProperty, null);
                    toastPill.Opacity = 1.0;
                    toastPill.Visibility = Visibility.Collapsed;
                }
            };
            toastPill.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }
    }

    /// <summary>
    /// Custom Apple-style WPF popup menu for system tray (eliminates ugly WinForms system menu!)
    /// </summary>
    public class AppleTrayMenuWindow : Window
    {
        public class MenuItemDef
        {
            public bool IsSeparator;
            public string Label;
            public string IconPath;
            public bool IsDanger;
            public Action OnClick;
        }

        public AppleTrayMenuWindow(List<MenuItemDef> items)
        {
            this.WindowStyle = WindowStyle.None;
            this.AllowsTransparency = true;
            this.Background = Brushes.Transparent;
            this.ShowInTaskbar = false;
            this.Topmost = true;
            this.SizeToContent = SizeToContent.WidthAndHeight;
            this.ResizeMode = ResizeMode.NoResize;
            this.FontFamily = new FontFamily("Microsoft YaHei UI");

            var outer = new Border
            {
                Margin = new Thickness(12),
                Padding = new Thickness(6),
                MinWidth = 206,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(248, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 228, 234)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 4, Direction = 270, Opacity = 0.16 }
            };

            var stack = new StackPanel();
            foreach (var it in items)
            {
                if (it.IsSeparator)
                {
                    stack.Children.Add(new Border
                    {
                        Height = 1,
                        Background = new SolidColorBrush(Color.FromRgb(238, 240, 244)),
                        Margin = new Thickness(10, 5, 10, 5)
                    });
                    continue;
                }

                MenuItemDef captured = it;
                var row = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(11, 8, 14, 8),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var col = captured.IsDanger
                    ? new SolidColorBrush(Color.FromRgb(217, 45, 32))
                    : new SolidColorBrush(Color.FromRgb(40, 42, 48));
                if (!string.IsNullOrEmpty(captured.IconPath))
                {
                    sp.Children.Add(Icons.Make(captured.IconPath, 14, col));
                }
                sp.Children.Add(new TextBlock
                {
                    Text = captured.Label,
                    FontSize = 12.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = col,
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                row.Child = sp;

                row.MouseEnter += (s, e) => row.Background = new SolidColorBrush(captured.IsDanger ? Color.FromRgb(255, 240, 239) : Color.FromRgb(241, 243, 248));
                row.MouseLeave += (s, e) => row.Background = Brushes.Transparent;
                row.MouseLeftButtonUp += (s, e) =>
                {
                    this.Close();
                    if (captured.OnClick != null) captured.OnClick();
                };
                stack.Children.Add(row);
            }

            outer.Child = stack;
            this.Content = outer;

            this.Deactivated += (s, e) => { try { this.Close(); } catch { } };
            this.Loaded += (s, e) =>
            {
                // Position nicely above mouse cursor inside screen working area
                var mousePos = System.Windows.Forms.Control.MousePosition;
                var source = PresentationSource.FromVisual(this);
                double dpiX = source != null ? source.CompositionTarget.TransformToDevice.M11 : 1.0;
                double dpiY = source != null ? source.CompositionTarget.TransformToDevice.M22 : 1.0;
                double mx = mousePos.X / dpiX;
                double my = mousePos.Y / dpiY;

                var wa = SystemParameters.WorkArea;
                double left = mx - this.ActualWidth / 2;
                double top = my - this.ActualHeight + 6;
                if (left + this.ActualWidth > wa.Right) left = wa.Right - this.ActualWidth;
                if (left < wa.Left) left = wa.Left;
                if (top < wa.Top) top = my;
                if (top + this.ActualHeight > wa.Bottom) top = wa.Bottom - this.ActualHeight;

                this.Left = left;
                this.Top = top;
                Motion.FadeSlideIn(outer, 8, 150);
            };
        }
    }
}
