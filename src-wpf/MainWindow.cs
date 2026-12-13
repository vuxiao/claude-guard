using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace ClaudeGuardStudio
{
    public class MainWindow : Window
    {
        // Responsive grids
        private UniformGrid launchGrid;
        private UniformGrid subsGrid;
        private UniformGrid accountGrid;
        private Grid summaryBarGrid;
        private readonly List<UniformGrid> nodeGrids = new List<UniformGrid>();

        // Custom overlays (ZERO native MessageBox / ZERO native menus)
        private AppleModalHost modal;
        private AppleToastHost toast;
        private Grid modalOverlayGrid;

        // Navigation RadioButtons
        private RadioButton navDashboard;
        private RadioButton navSubs;
        private RadioButton navNodes;
        private RadioButton navAudit;
        private RadioButton navAccounts;

        // Pages
        private FrameworkElement pageDashboard;
        private FrameworkElement pageSubs;
        private FrameworkElement pageNodes;
        private FrameworkElement pageAudit;
        private FrameworkElement pageAccounts;
        private ContentControl pageHost;

        // Top & Sidebar live elements
        private Border topStatusPill;
        private Ellipse topStatusDot;
        private TextBlock txtTopStatus;
        private Button btnMaxRestore;
        private TextBlock txtSidebarVpnMode;
        private TextBlock txtSidebarSpeed;
        private TextBlock txtSidebarSentinel;
        private CheckBox chkAutoVpn;
        private CheckBox chkSyncCliEnv;
        private CheckBox chkKillSwitch;

        // Dashboard Hero & Summary
        private System.Windows.Shapes.Path scoreArcPath;
        private TextBlock txtScoreNum;
        private TextBlock txtScoreLabel;
        private double currentDisplayedScore = 0;
        private TextBlock txtHeroLocation;
        private TextBlock txtHeroMeta;
        private Button btnVpnToggle;
        private Button btnDashRefresh;
        private TextBlock txtSumNode;
        private TextBlock txtSumNodeSub;
        private TextBlock txtSumClock;
        private TextBlock txtSumClockSub;
        private TextBlock txtSumAudit;
        private TextBlock txtSumAuditSub;

        // Subscriptions page
        private TextBox txtSubName;
        private TextBox txtSubUrl;
        private CheckBox chkSubViaProxy;
        private Button btnAddSub;
        private TextBlock txtSubStatus;
        private TextBox txtCustomRules;
        private TextBlock txtRuleStats;

        // Nodes page
        private StackPanel nodesContainer;
        private Button btnTestDelays;
        private TextBlock txtNodesStatus;
        private Button btnModeRule;
        private Button btnModeGlobal;
        private Button btnModeDirect;
        private string currentRoutingMode = "rule";

        // Audit page
        private TextBlock txtAuditMeta;
        private Button btnAuditRefresh;
        private readonly Dictionary<string, AuditRowRef> auditRows = new Dictionary<string, AuditRowRef>();

        // Accounts platform switcher (Claude-focused)
        private AccountPlatform currentAccountPlatform = AccountPlatform.ClaudeDesktop;
        private Button btnPlatClaude;
        private Button btnPlatWeb;
        private Button btnPlatCode;
        private Button btnKillPlatform;
        private TextBlock txtAccountSub;

        // Logs box (bounded ring buffer)
        private TextBox txtLogBox;
        private readonly Queue<string> logLines = new Queue<string>();
        private const int MaxLogLines = 400;

        // State
        private readonly Dictionary<string, CheckResult> checkResults = new Dictionary<string, CheckResult>();
        private List<ClashGroupInfo> cachedGroups = new List<ClashGroupInfo>();
        private readonly Dictionary<string, TextBlock> nodeDelayLabels = new Dictionary<string, TextBlock>();
        private AuditSnapshot currentSnap = new AuditSnapshot();
        private bool isChecking = false;
        private bool isLaunching = false;
        private bool sentinelBusy = false;
        private DateTime lastSentinelKillUtc = DateTime.MinValue;
        private int accountRefreshGen = 0;
        private bool allowRealExit = false;
        private bool killSwitchTriggered = false;

        private DispatcherTimer clockTimer;
        private DispatcherTimer killSwitchTimer;
        private DispatcherTimer scoreAnimTimer;
        private WinForms.NotifyIcon trayIcon;
        private AppleTrayMenuWindow activeTrayMenu;

        private class AuditRowRef
        {
            public Border RowContainer;
            public Border PillBg;
            public TextBlock PillText;
            public TextBlock DetailText;
            public TextBlock TimeText;
        }

        public MainWindow()
        {
            this.Title = "Claude Guard";
            this.Width = 1090;
            this.Height = 720;
            this.MinWidth = 780;
            this.MinHeight = 540;
            this.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            this.Background = BrushOf("#F5F5F7");
            this.Foreground = BrushOf("#1D1D1F");
            this.FontFamily = new FontFamily("Microsoft YaHei UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

            var chrome = new WindowChrome
            {
                CaptionHeight = 48,
                ResizeBorderThickness = new Thickness(6),
                CornerRadius = new CornerRadius(14),
                GlassFrameThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(this, chrome);
            this.WindowStyle = WindowStyle.None;
            this.ResizeMode = ResizeMode.CanResize;
            this.Opacity = 0; // Smooth Apple launch fade-in

            BuildRootLayout();
            SetupTray();
            SetupTimers();

            this.StateChanged += (s, e) =>
            {
                this.Padding = (this.WindowState == WindowState.Maximized) ? new Thickness(7) : new Thickness(0);
                if (btnMaxRestore != null)
                    btnMaxRestore.Content = (this.WindowState == WindowState.Maximized) ? "❐" : "▢";
            };
            this.SizeChanged += (s, e) => UpdateResponsiveColumns();
            this.Closing += MainWindow_Closing;
            this.Loaded += async (s, e) =>
            {
                // Smooth window entrance animation
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                this.BeginAnimation(Window.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
                Motion.FadeSlideIn(pageHost, 12, 260);

                UpdateResponsiveColumns();
                string hist = AuditEngine.LoadRecentPersistentLogs(80);
                if (!string.IsNullOrEmpty(hist))
                {
                    foreach (var line in hist.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        logLines.Enqueue(line);
                        while (logLines.Count > MaxLogLines) logLines.Dequeue();
                    }
                    if (txtLogBox != null)
                    {
                        txtLogBox.Text = GetLogText();
                        txtLogBox.ScrollToEnd();
                    }
                }
                AddLog("INFO", "Claude Guard 已启动（整机美区 AI 环境引擎）");

                // Zero-config auto-bootstrap: download Mihomo + GeoData + MRS rulesets automatically if missing
                if (!CoreManager.AreCoreAssetsComplete())
                {
                    AddLog("INIT", "首次运行检测到缺少内置内核或规则库，正在自动下载配置...");
                    modal.ShowLoading("正在首次自动配置内核与规则库", "正在自动下载 Mihomo 内核、GeoData 与 AI 防泄露规则集（支持国内镜像加速）...");
                    var bootRes = await CoreManager.EnsureCoreReadyAsync((msg, pct) =>
                    {
                        this.Dispatcher.BeginInvoke((Action)(() => modal.UpdateLoading(msg + " (" + pct + "%)")));
                    });
                    modal.HideLoading();
                    AddLog(bootRes.Item1 ? "INIT" : "INIT-ERR", bootRes.Item2);
                    if (!bootRes.Item1)
                    {
                        await modal.ShowAlertAsync("自动初始化未完成", bootRes.Item2 + "\n\n你也可以在网络通畅后点击主界面的连接按钮重试。");
                    }
                    else
                    {
                        toast.Show("内置内核与规则库自动配置完成", "ok");
                    }
                }

                await Task.Run(() => SubscriptionManager.EnsureInitialized());
                RefreshSubsPage();
                RefreshAccountsPage();

                if (SubscriptionManager.LoadAll().Count == 0 && CoreManager.GetCurrentMode() == VpnRuntimeMode.Disconnected)
                {
                    navSubs.IsChecked = true;
                    toast.Show("内核已就绪！请先粘贴你的订阅链接或导入 YAML", "info", 5000);
                }

                if (AccountManager.GetAutoConnectVpn() && CoreManager.IsBuiltInCoreAvailable() && CoreManager.GetCurrentMode() == VpnRuntimeMode.Disconnected)
                {
                    AddLog("VPN", "自动接管整机美区 AI 环境...");
                    UpdateVpnButtonUI(true);
                    var res = await SystemEnvironmentManager.EnableUsAiTakeoverAsync(false, chkSyncCliEnv.IsChecked == true);
                    AddLog(res.Item1 ? "VPN" : "VPN-ERR", res.Item2.Replace("\r\n", " | "));
                    if (res.Item1) toast.Show("已自动连接内置美国 VPN 并接管美区环境", "ok");
                }

                UpdateVpnButtonUI(false);
                StartLiveTrafficFeed();
                currentRoutingMode = await ClashController.GetRoutingModeAsync();
                UpdateRoutingModeButtonsUI();
                await RunAuditAsync();
                await LoadClashNodesAsync();
            };
        }

        private static ImageSource LoadEmbeddedImage(string resName)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var s = asm.GetManifestResourceStream(resName))
                {
                    if (s == null) return null;
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = s;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch { return null; }
        }

        // ==================== ROOT SHELL + CUSTOM OVERLAYS ====================
        private void BuildRootLayout()
        {
            var outer = new Border
            {
                Background = BrushOf("#F5F5F7"),
                BorderBrush = BrushOf("#DCDFE6"),
                BorderThickness = new Thickness(1)
            };

            // Layer container: Base App Grid + Floating Toast + Modal Dialog Overlay
            var layers = new Grid();

            var rootGrid = new Grid();
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(222) });
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Left Clean Sidebar (NO macOS traffic lights!)
            var sidebar = BuildSidebar();
            Grid.SetColumn(sidebar, 0);
            rootGrid.Children.Add(sidebar);

            // Right Main Canvas: Minimal Top Bar + Scrollable Centered Page Host
            var rightGrid = new Grid { Background = BrushOf("#F5F5F7") };
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(50) });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var topBar = BuildTopBar();
            Grid.SetRow(topBar, 0);
            rightGrid.Children.Add(topBar);

            pageDashboard = BuildDashboardPage();
            pageSubs      = BuildSubsPage();
            pageNodes     = BuildNodesPage();
            pageAudit     = BuildAuditPage();
            pageAccounts  = BuildAccountsPage();

            pageHost = new ContentControl { Content = pageDashboard };
            Grid.SetRow(pageHost, 1);
            rightGrid.Children.Add(pageHost);

            Grid.SetColumn(rightGrid, 1);
            rootGrid.Children.Add(rightGrid);
            layers.Children.Add(rootGrid);

            // Layer 2: Floating Apple Toast Pill (Bottom Center)
            var toastDot = new Ellipse { Width = 8, Height = 8, Fill = BrushOf("#34C759"), Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
            var toastText = new TextBlock { Text = "", FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = BrushOf("#1D1D1F"), VerticalAlignment = VerticalAlignment.Center };
            var toastSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            toastSp.Children.Add(toastDot);
            toastSp.Children.Add(toastText);
            var toastPill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 24),
                Padding = new Thickness(16, 10, 18, 10),
                CornerRadius = new CornerRadius(20),
                Background = new SolidColorBrush(Color.FromArgb(248, 255, 255, 255)),
                BorderBrush = BrushOf("#E2E4EC"),
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 4, Direction = 270, Opacity = 0.12 },
                Child = toastSp
            };
            toast = new AppleToastHost(toastPill, toastDot, toastText);
            layers.Children.Add(toastPill);

            // Layer 3: Custom Modal Dialog Overlay (replaces ALL MessageBox)
            modalOverlayGrid = new Grid { Visibility = Visibility.Collapsed };
            modal = new AppleModalHost(this, modalOverlayGrid);
            layers.Children.Add(modalOverlayGrid);

            outer.Child = layers;
            this.Content = outer;
        }

        private UIElement BuildSidebar()
        {
            var sb = new Border
            {
                Background = BrushOf("#ECEEF2"),
                BorderBrush = BrushOf("#E1E3E9"),
                BorderThickness = new Thickness(0, 0, 1, 0)
            };

            var dock = new DockPanel();

            // Clean Bespoke Brand Header (with AI-generated glass shield icon!)
            var brandRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(18, 20, 16, 20),
                VerticalAlignment = VerticalAlignment.Center
            };

            UIElement iconVisual;
            var bespokeImg = LoadEmbeddedImage("app-icon.png");
            if (bespokeImg != null)
            {
                iconVisual = new Image
                {
                    Source = bespokeImg,
                    Width = 34,
                    Height = 34,
                    Stretch = Stretch.UniformToFill
                };
            }
            else
            {
                iconVisual = new Border
                {
                    Width = 34,
                    Height = 34,
                    CornerRadius = new CornerRadius(9),
                    Background = BrushOf("#007AFF"),
                    Child = Icons.Make(Icons.Shield, 17, Brushes.White)
                };
            }

            var brandStack = new StackPanel { Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            brandStack.Children.Add(new TextBlock
            {
                Text = "Claude Guard",
                FontSize = 14.5,
                FontWeight = FontWeights.Bold,
                Foreground = BrushOf("#1D1D1F")
            });
            brandStack.Children.Add(new TextBlock
            {
                Text = "AI Pure Environment",
                FontSize = 10.5,
                Foreground = BrushOf("#8E8E93")
            });
            brandRow.Children.Add(iconVisual);
            brandRow.Children.Add(brandStack);
            DockPanel.SetDock(brandRow, Dock.Top);
            dock.Children.Add(brandRow);

            // Bottom Compact Glassy Status & Switches Card
            var bottomCard = new Border
            {
                Margin = new Thickness(12, 8, 12, 14),
                Padding = new Thickness(14, 13, 14, 13),
                CornerRadius = new CornerRadius(14),
                Background = BrushOf("#F8F9FB"),
                BorderBrush = BrushOf("#E2E4EB"),
                BorderThickness = new Thickness(1)
            };
            var bStack = new StackPanel();
            txtSidebarVpnMode = new TextBlock
            {
                Text = "正在检测内核...",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushOf("#6E6E73")
            };
            txtSidebarSpeed = new TextBlock
            {
                Text = "↑ 0 B/s   ↓ 0 B/s",
                FontSize = 10.5,
                FontFamily = new FontFamily("Consolas"),
                Foreground = BrushOf("#8E8E93"),
                Margin = new Thickness(0, 3, 0, 5)
            };
            txtSidebarSentinel = new TextBlock
            {
                Text = "● L3 TUN 透明哨兵待命",
                FontSize = 10.5,
                Foreground = BrushOf("#6E6E73"),
                Margin = new Thickness(0, 0, 0, 10),
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var divLine = new Border { Height = 1, Background = BrushOf("#EAECEF"), Margin = new Thickness(0, 0, 0, 11) };

            chkAutoVpn = new CheckBox
            {
                Style = (Style)FindResource("ToggleSwitch"),
                IsChecked = AccountManager.GetAutoConnectVpn(),
                Margin = new Thickness(0, 0, 0, 9),
                Content = new TextBlock { Text = "自动连美区", FontSize = 11.5, Foreground = BrushOf("#3A3A3C") }
            };
            chkAutoVpn.Checked += (s, e) => { AccountManager.SetAutoConnectVpn(true); toast.Show("已开启启动自动连接美区环境", "info"); };
            chkAutoVpn.Unchecked += (s, e) => { AccountManager.SetAutoConnectVpn(false); toast.Show("已关闭自动连接", "info"); };

            chkSyncCliEnv = new CheckBox
            {
                Style = (Style)FindResource("ToggleSwitch"),
                IsChecked = false,
                Margin = new Thickness(0, 0, 0, 9),
                Content = new TextBlock { Text = "同步终端代理", FontSize = 11.5, Foreground = BrushOf("#3A3A3C") }
            };

            chkKillSwitch = new CheckBox
            {
                Style = (Style)FindResource("ToggleSwitch"),
                IsChecked = true,
                Content = new TextBlock { Text = "断网急停", FontSize = 11.5, Foreground = BrushOf("#3A3A3C") }
            };
            chkKillSwitch.Checked += (s, e) => { killSwitchTriggered = false; toast.Show("断网急停守护已开启", "ok"); };
            chkKillSwitch.Unchecked += (s, e) => { killSwitchTriggered = false; toast.Show("断网急停守护已暂停", "warn"); };

            bStack.Children.Add(txtSidebarVpnMode);
            bStack.Children.Add(txtSidebarSpeed);
            bStack.Children.Add(txtSidebarSentinel);
            bStack.Children.Add(divLine);
            bStack.Children.Add(chkAutoVpn);
            bStack.Children.Add(chkSyncCliEnv);
            bStack.Children.Add(chkKillSwitch);
            bottomCard.Child = bStack;
            DockPanel.SetDock(bottomCard, Dock.Bottom);
            dock.Children.Add(bottomCard);

            // Clean 5-Item Navigation List
            var navStack = new StackPanel();
            navDashboard = MakeNavItem("概览", Icons.Dashboard, true, () => SwitchPage(pageDashboard));
            navSubs      = MakeNavItem("订阅与规则", Icons.Link, false, () => { RefreshSubsPage(); SwitchPage(pageSubs); });
            navNodes     = MakeNavItem("节点", Icons.Globe, false, async () =>
            {
                SwitchPage(pageNodes);
                currentRoutingMode = await ClashController.GetRoutingModeAsync();
                UpdateRoutingModeButtonsUI();
                await LoadClashNodesAsync();
            });
            navAudit     = MakeNavItem("环境体检", Icons.Audit, false, () => SwitchPage(pageAudit));
            navAccounts  = MakeNavItem("账号与日志", Icons.Users, false, () => { RefreshAccountsPage(); SwitchPage(pageAccounts); });

            navStack.Children.Add(navDashboard);
            navStack.Children.Add(navSubs);
            navStack.Children.Add(navNodes);
            navStack.Children.Add(navAudit);
            navStack.Children.Add(navAccounts);

            dock.Children.Add(navStack);
            sb.Child = dock;
            return sb;
        }

        private UIElement BuildTopBar()
        {
            var bar = new Grid { Background = Brushes.Transparent };
            var rightWrap = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };

            // Minimal Breathing Status Pill
            topStatusDot = new Ellipse { Width = 7, Height = 7, Fill = BrushOf("#8E8E93"), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            txtTopStatus = new TextBlock
            {
                Text = "正在检测环境...",
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = BrushOf("#6E6E73"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var pillSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            pillSp.Children.Add(topStatusDot);
            pillSp.Children.Add(txtTopStatus);

            topStatusPill = new Border
            {
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 0, 12, 0),
                CornerRadius = new CornerRadius(14),
                Background = BrushOf("#FFFFFF"),
                BorderBrush = BrushOf("#E5E7EB"),
                BorderThickness = new Thickness(1),
                Effect = (Effect)FindResource("CardShadow"),
                Child = pillSp
            };
            WindowChrome.SetIsHitTestVisibleInChrome(topStatusPill, true);

            // Refined Minimal Top-Right Window Controls (native ergonomic placement, Apple crispness)
            var btnMin = new Button { Content = "—", FontSize = 10.5, Style = (Style)FindResource("WinCtrlBtn"), ToolTip = "最小化" };
            btnMin.Click += (s, e) => this.WindowState = WindowState.Minimized;
            WindowChrome.SetIsHitTestVisibleInChrome(btnMin, true);

            btnMaxRestore = new Button { Content = "▢", FontSize = 11.5, Style = (Style)FindResource("WinCtrlBtn"), ToolTip = "最大化 / 还原" };
            btnMaxRestore.Click += (s, e) => this.WindowState = (this.WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
            WindowChrome.SetIsHitTestVisibleInChrome(btnMaxRestore, true);

            var btnClose = new Button { Content = "✕", FontSize = 11, Style = (Style)FindResource("WinCtrlCloseBtn"), ToolTip = "关闭 / 托盘守护" };
            btnClose.Click += (s, e) => this.Close();
            WindowChrome.SetIsHitTestVisibleInChrome(btnClose, true);

            rightWrap.Children.Add(topStatusPill);
            rightWrap.Children.Add(btnMin);
            rightWrap.Children.Add(btnMaxRestore);
            rightWrap.Children.Add(btnClose);

            bar.Children.Add(rightWrap);
            return bar;
        }

        private RadioButton MakeNavItem(string title, string iconData, bool isChecked, Action onSelect)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(Icons.Make(iconData, 15.5, BrushOf("#6E6E73")));
            sp.Children.Add(new TextBlock
            {
                Text = title,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var rb = new RadioButton
            {
                GroupName = "AppleNav",
                Style = (Style)FindResource("NavButton"),
                Content = sp,
                IsChecked = isChecked
            };
            rb.Checked += (s, e) => onSelect();
            return rb;
        }

        private void SwitchPage(FrameworkElement page)
        {
            if (pageHost == null || pageHost.Content == page) return;
            pageHost.Content = page;
            UpdateResponsiveColumns();
            // Silky Apple page transition
            Motion.FadeSlideIn(page, 10, 210);
        }

        private ScrollViewer WrapPageContainer(UIElement body)
        {
            var inner = new Border
            {
                MaxWidth = 980,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(32, 6, 32, 34),
                Child = body
            };
            return new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = inner
            };
        }

        private Border MakeAppleCard(UIElement child, Thickness? padding = null, double radius = 16)
        {
            return new Border
            {
                Background = BrushOf("#FFFFFF"),
                BorderBrush = BrushOf("#EAECEF"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(radius),
                Padding = padding ?? new Thickness(22, 18, 22, 18),
                Effect = (Effect)FindResource("CardShadow"),
                Child = child
            };
        }

        // ==================== PAGE 1: DASHBOARD ====================
        private FrameworkElement BuildDashboardPage()
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "概览",
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = BrushOf("#1D1D1F"),
                Margin = new Thickness(2, 0, 0, 16)
            });

            // 1. Bespoke Silky Light-Wave Hero Card
            var heroGrid = new Grid();
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var ringGrid = new Grid { Width = 92, Height = 92, Margin = new Thickness(0, 0, 24, 0) };
            ringGrid.Children.Add(new Ellipse
            {
                Width = 84,
                Height = 84,
                Stroke = BrushOf("#E8EBF0"),
                StrokeThickness = 6.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            scoreArcPath = new System.Windows.Shapes.Path
            {
                Stroke = BrushOf("#34C759"),
                StrokeThickness = 6.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 92,
                Height = 92
            };
            var ringCenter = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            txtScoreNum = new TextBlock
            {
                Text = "--",
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = BrushOf("#1D1D1F"),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            txtScoreLabel = new TextBlock
            {
                Text = "检测中",
                FontSize = 10,
                Foreground = BrushOf("#8E8E93"),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            ringCenter.Children.Add(txtScoreNum);
            ringCenter.Children.Add(txtScoreLabel);
            ringGrid.Children.Add(scoreArcPath);
            ringGrid.Children.Add(ringCenter);
            Grid.SetColumn(ringGrid, 0);
            heroGrid.Children.Add(ringGrid);

            var heroInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txtHeroLocation = new TextBlock
            {
                Text = "正在连接美区网络...",
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                Foreground = BrushOf("#1D1D1F"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            txtHeroMeta = new TextBlock
            {
                Text = string.Format("正在进行 {0} 项 Claude 深度审计、边缘风控头检测与基线校验", AuditEngine.CreateInitialChecks().Count),
                FontSize = 12.5,
                Foreground = BrushOf("#636369"),
                Margin = new Thickness(0, 6, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            heroInfo.Children.Add(txtHeroLocation);
            heroInfo.Children.Add(txtHeroMeta);
            Grid.SetColumn(heroInfo, 1);
            heroGrid.Children.Add(heroInfo);

            var heroActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            btnDashRefresh = new Button
            {
                Style = (Style)FindResource("SecondaryButton"),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 10, 0),
                ToolTip = "重新体检",
                Content = Icons.Make(Icons.Refresh, 15, BrushOf("#3A3A3C"))
            };
            btnDashRefresh.Click += async (s, e) => await RunAuditAsync();

            btnVpnToggle = new Button
            {
                Style = (Style)FindResource("PrimaryButton"),
                MinWidth = 150,
                Content = "一键开启美区 AI 环境"
            };
            btnVpnToggle.Click += async (s, e) => await OnVpnToggleClickAsync();

            heroActions.Children.Add(btnDashRefresh);
            heroActions.Children.Add(btnVpnToggle);
            Grid.SetColumn(heroActions, 2);
            heroGrid.Children.Add(heroActions);

            var heroCard = MakeAppleCard(heroGrid, new Thickness(26, 24, 26, 24), 18);
            var heroBgImg = LoadEmbeddedImage("hero-bg.jpg");
            if (heroBgImg != null)
            {
                heroCard.Background = new ImageBrush(heroBgImg)
                {
                    Stretch = Stretch.UniformToFill,
                    Opacity = 0.92
                };
            }
            heroCard.Margin = new Thickness(0, 0, 0, 22);
            stack.Children.Add(heroCard);

            // 2. Clean Quick Launch Section (Claude-focused 3 tiles)
            stack.Children.Add(MakeAppleSectionTitle("快速启动"));
            launchGrid = new UniformGrid { Columns = 3, Margin = new Thickness(-7, 0, -7, 22) };
            launchGrid.Children.Add(MakeAppLaunchTile("Claude 桌面端", "安全门禁启动官方应用", Icons.Rocket,   "#E07A57", () => OnLaunchClaudeClick()));
            launchGrid.Children.Add(MakeAppLaunchTile("Claude 网页版", "独立防泄露 US-Chrome", Icons.Globe,    "#007AFF", () => OnLaunchChromeClick()));
            launchGrid.Children.Add(MakeAppLaunchTile("Claude Code",   "美西代理隔离终端",     Icons.Terminal, "#2C2C2E", () => OnLaunchCliClick()));
            stack.Children.Add(launchGrid);

            // 4. Unified 3-Column Status Strip
            stack.Children.Add(MakeAppleSectionTitle("实时状态"));
            summaryBarGrid = new Grid();
            summaryBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            summaryBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
            summaryBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            summaryBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
            summaryBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var col1 = MakeSummaryCell("DNS 与出口", out txtSumNode, out txtSumNodeSub, null);
            var div1 = new Border { Background = BrushOf("#EFEFF4"), Margin = new Thickness(0, 6, 0, 6) };
            var col2 = MakeSummaryCell("美西本地时间", out txtSumClock, out txtSumClockSub, null);
            var div2 = new Border { Background = BrushOf("#EFEFF4"), Margin = new Thickness(0, 6, 0, 6) };
            var col3 = MakeSummaryCell("环境审计", out txtSumAudit, out txtSumAuditSub, () => { navAudit.IsChecked = true; });

            Grid.SetColumn(col1, 0); Grid.SetColumn(div1, 1);
            Grid.SetColumn(col2, 2); Grid.SetColumn(div2, 3);
            Grid.SetColumn(col3, 4);
            summaryBarGrid.Children.Add(col1); summaryBarGrid.Children.Add(div1);
            summaryBarGrid.Children.Add(col2); summaryBarGrid.Children.Add(div2);
            summaryBarGrid.Children.Add(col3);

            stack.Children.Add(MakeAppleCard(summaryBarGrid, new Thickness(12, 16, 12, 16), 16));
            return WrapPageContainer(stack);
        }

        private Border MakeAppLaunchTile(string title, string sub, string iconData, string badgeHex, Action onClick)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var iconBox = new Border
            {
                Width = 42,
                Height = 42,
                CornerRadius = new CornerRadius(11),
                Background = BrushOf(badgeHex),
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = Icons.Make(iconData, 19, Brushes.White)
            };
            Grid.SetColumn(iconBox, 0);
            g.Children.Add(iconBox);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = title, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = BrushOf("#1D1D1F") });
            sp.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 11.5,
                Foreground = BrushOf("#8E8E93"),
                Margin = new Thickness(0, 3, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);

            var card = MakeAppleCard(g, new Thickness(18, 16, 18, 16), 15);
            card.Margin = new Thickness(7);
            card.Cursor = Cursors.Hand;
            card.RenderTransformOrigin = new Point(0.5, 0.5);
            var st = new ScaleTransform(1, 1);
            card.RenderTransform = st;

            card.MouseEnter += (s, e) => { card.Background = BrushOf("#FAFBFD"); card.BorderBrush = BrushOf("#CFD6E4"); };
            card.MouseLeave += (s, e) => { card.Background = BrushOf("#FFFFFF"); card.BorderBrush = BrushOf("#EAECEF"); st.ScaleX = 1; st.ScaleY = 1; };
            card.MouseLeftButtonDown += (s, e) => { st.ScaleX = 0.98; st.ScaleY = 0.98; };
            card.MouseLeftButtonUp += (s, e) => { st.ScaleX = 1; st.ScaleY = 1; onClick(); };
            return card;
        }

        private Border MakeSummaryCell(string label, out TextBlock valTxt, out TextBlock subTxt, Action onClick)
        {
            var sp = new StackPanel { Margin = new Thickness(16, 2, 16, 2) };
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = BrushOf("#8E8E93") });
            valTxt = new TextBlock
            {
                Text = "--",
                FontSize = 16.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushOf("#1D1D1F"),
                Margin = new Thickness(0, 6, 0, 3),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            subTxt = new TextBlock
            {
                Text = "等待检测",
                FontSize = 11.5,
                Foreground = BrushOf("#6E6E73"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            sp.Children.Add(valTxt);
            sp.Children.Add(subTxt);

            var wrap = new Border { Background = Brushes.Transparent, Child = sp };
            if (onClick != null)
            {
                wrap.Cursor = Cursors.Hand;
                wrap.MouseLeftButtonUp += (s, e) => onClick();
            }
            return wrap;
        }

        // ==================== PAGE 2: SUBSCRIPTIONS & AI RULES ====================
        private FrameworkElement BuildSubsPage()
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "订阅与规则", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = BrushOf("#1D1D1F"), Margin = new Thickness(2, 0, 0, 6) });
            txtSubStatus = new TextBlock
            {
                Text = "内置 Mihomo 独立解析 Clash YAML / Base64 / 节点链接，强制融合 2026 全 AI 生态规则与零泄露栈",
                FontSize = 12.5,
                Foreground = BrushOf("#6E6E73"),
                Margin = new Thickness(2, 0, 0, 18),
                TextWrapping = TextWrapping.Wrap
            };
            stack.Children.Add(txtSubStatus);

            var addStack = new StackPanel();
            var inputGrid = new Grid();
            inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            txtSubName = new TextBox { Style = (Style)FindResource("AppleTextBox"), Margin = new Thickness(0, 0, 10, 0), ToolTip = "名称（选填）" };
            txtSubUrl  = new TextBox { Style = (Style)FindResource("AppleTextBox"), ToolTip = "订阅链接或节点分享链接" };
            Grid.SetColumn(txtSubName, 0); Grid.SetColumn(txtSubUrl, 1);
            inputGrid.Children.Add(txtSubName); inputGrid.Children.Add(txtSubUrl);
            addStack.Children.Add(inputGrid);

            addStack.Children.Add(new TextBlock
            {
                Text = "左栏填写名称（可选），右栏粘贴 Clash / Base64 订阅链接或 vless·vmess·trojan·ss·hy2 节点",
                FontSize = 11,
                Foreground = BrushOf("#8E8E93"),
                Margin = new Thickness(2, 7, 0, 12)
            });

            var addBar = new DockPanel();
            chkSubViaProxy = new CheckBox
            {
                Style = (Style)FindResource("ToggleSwitch"),
                IsChecked = true,
                Content = new TextBlock { Text = "优先走代理下载", FontSize = 12, Foreground = BrushOf("#48484A") }
            };
            DockPanel.SetDock(chkSubViaProxy, Dock.Left);
            addBar.Children.Add(chkSubViaProxy);

            var addBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnLocal = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "导入 YAML", Margin = new Thickness(0, 0, 8, 0) };
            btnLocal.Click += async (s, e) => await OnImportLocalYamlClickAsync();
            btnAddSub = new Button { Style = (Style)FindResource("PrimaryButton"), Content = "添加订阅" };
            btnAddSub.Click += async (s, e) => await OnAddSubscriptionClickAsync();
            addBtns.Children.Add(btnLocal); addBtns.Children.Add(btnAddSub);
            addBar.Children.Add(addBtns);
            addStack.Children.Add(addBar);

            var addCard = MakeAppleCard(addStack, new Thickness(20, 18, 20, 18), 16);
            addCard.Margin = new Thickness(0, 0, 0, 22);
            stack.Children.Add(addCard);

            stack.Children.Add(MakeAppleSectionTitle("已保存的订阅"));
            subsGrid = new UniformGrid { Columns = 2, Margin = new Thickness(-7, 0, -7, 22) };
            stack.Children.Add(subsGrid);

            stack.Children.Add(MakeAppleSectionTitle("内置 2026 全 AI 生态规则引擎"));
            var ruleStack = new StackPanel();
            txtRuleStats = new TextBlock
            {
                Text = "",
                FontSize = 12.5,
                Foreground = BrushOf("#1B8A3D"),
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            ruleStack.Children.Add(txtRuleStats);

            ruleStack.Children.Add(new TextBlock
            {
                Text = "自定义高优先级规则（每行一条，例如 DOMAIN-SUFFIX,example.com,DIRECT）",
                FontSize = 11.5,
                Foreground = BrushOf("#8E8E93"),
                Margin = new Thickness(0, 0, 0, 8)
            });

            txtCustomRules = new TextBox
            {
                Style = (Style)FindResource("AppleTextBox"),
                Height = 88,
                AcceptsReturn = true,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            if (File.Exists(RuleEngine.CustomRulesFile))
            {
                try { txtCustomRules.Text = File.ReadAllText(RuleEngine.CustomRulesFile, Encoding.UTF8); } catch { }
            }
            ruleStack.Children.Add(txtCustomRules);

            var rBtnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var btnSaveRules = new Button { Style = (Style)FindResource("PrimaryButton"), Content = "保存并热重载" };
            btnSaveRules.Click += async (s, e) => await OnSaveCustomRulesClickAsync();
            rBtnRow.Children.Add(btnSaveRules);
            ruleStack.Children.Add(rBtnRow);

            stack.Children.Add(MakeAppleCard(ruleStack, new Thickness(20, 18, 20, 18), 16));
            return WrapPageContainer(stack);
        }

        private void RefreshSubsPage()
        {
            if (subsGrid == null) return;
            subsGrid.Children.Clear();
            var subs = SubscriptionManager.LoadAll();

            var st = RuleEngine.GetStats();
            if (txtRuleStats != null)
            {
                txtRuleStats.Text = string.Format(
                    "已内置 {0} 个 MetaCubeX 官方实时 .mrs 规则集 + {1} 条精细规则（Claude {2} · Antigravity/Gemini {3} · OpenAI/Sora {4} · Grok/xAI {5} · 编程/创作 AI {6} · 反泄露 {7} · 自定义 {8}）",
                    st.MrsRuleSetCount, st.TotalRules, st.ClaudePinnedCount, st.AntigravityGeminiCount,
                    st.OpenAiCount, st.GrokCount, st.CodingAiCount, st.AntiLeakRejectCount, st.CustomRulesCount);
            }

            foreach (var sub in subs)
            {
                SubscriptionItem captured = sub;
                var sp = new StackPanel();
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameTxt = new TextBlock { Text = sub.Name, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = BrushOf("#1D1D1F"), TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(nameTxt, 0); top.Children.Add(nameTxt);

                var badge = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(9, 3, 9, 3),
                    Background = sub.IsActive ? BrushOf("#E9F8EE") : BrushOf("#F2F2F7"),
                    Child = new TextBlock
                    {
                        Text = sub.IsActive ? "使用中" : (string.IsNullOrEmpty(sub.Format) ? "YAML" : sub.Format),
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = sub.IsActive ? BrushOf("#1B8A3D") : BrushOf("#6E6E73")
                    }
                };
                Grid.SetColumn(badge, 1); top.Children.Add(badge);
                sp.Children.Add(top);

                sp.Children.Add(new TextBlock
                {
                    Text = string.Format("{0} 个节点（美国 {1} 个） · {2}", sub.NodeCount, sub.UsNodeCount, sub.UpdatedAt),
                    FontSize = 12,
                    Foreground = BrushOf("#6E6E73"),
                    Margin = new Thickness(0, 6, 0, 0)
                });

                if (sub.TotalBytes > 0)
                {
                    double usedGb = sub.UsedBytes / (1024.0 * 1024.0 * 1024.0);
                    double totGb = sub.TotalBytes / (1024.0 * 1024.0 * 1024.0);
                    sp.Children.Add(new TextBlock
                    {
                        Text = string.Format("流量 {0:F1} / {1:F1} GB{2}", usedGb, totGb, string.IsNullOrEmpty(sub.ExpireDate) ? "" : (" · 到期 " + sub.ExpireDate)),
                        FontSize = 11.5,
                        Foreground = BrushOf("#007AFF"),
                        Margin = new Thickness(0, 4, 0, 0)
                    });
                }

                var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
                if (!sub.IsActive)
                {
                    var bUse = new Button { Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(12, 6, 12, 6), FontSize = 11.5, Content = "启用" };
                    bUse.Click += async (s, e) => await ActivateSubscriptionAndReloadAsync(captured);
                    btns.Children.Add(bUse);
                }
                if (!string.IsNullOrEmpty(sub.Url))
                {
                    var bUpd = new Button
                    {
                        Style = (Style)FindResource("SecondaryButton"),
                        Padding = new Thickness(12, 6, 12, 6),
                        Margin = new Thickness(sub.IsActive ? 0 : 8, 0, 0, 0),
                        FontSize = 11.5,
                        Content = "更新"
                    };
                    bUpd.Click += async (s, e) => await OnUpdateSubscriptionClickAsync(captured);
                    btns.Children.Add(bUpd);
                }
                if (!sub.IsActive)
                {
                    var bDel = new Button
                    {
                        Style = (Style)FindResource("DangerButton"),
                        Padding = new Thickness(12, 6, 12, 6),
                        Margin = new Thickness(8, 0, 0, 0),
                        FontSize = 11.5,
                        Content = "删除"
                    };
                    bDel.Click += async (s, e) =>
                    {
                        bool yes = await modal.ShowConfirmAsync(
                            "删除订阅",
                            "确认删除订阅「" + captured.Name + "」？此操作不可撤销。",
                            "确认删除", "取消", true);
                        if (!yes) return;
                        string err;
                        if (SubscriptionManager.DeleteSubscription(captured.Id, out err))
                        {
                            AddLog("SUB", "删除订阅: " + captured.Name);
                            toast.Show("已删除订阅 " + captured.Name, "info");
                            RefreshSubsPage();
                        }
                        else await modal.ShowAlertAsync("无法删除", err);
                    };
                    btns.Children.Add(bDel);
                }
                sp.Children.Add(btns);

                var card = MakeAppleCard(sp, new Thickness(18, 16, 18, 16), 15);
                card.Margin = new Thickness(7);
                if (sub.IsActive) card.BorderBrush = BrushOf("#9CE0B1");
                subsGrid.Children.Add(card);
            }
            UpdateResponsiveColumns();
        }

        // ==================== PAGE 3: NODES ====================
        private FrameworkElement BuildNodesPage()
        {
            var stack = new StackPanel();
            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 18) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tStack = new StackPanel();
            tStack.Children.Add(new TextBlock { Text = "节点", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = BrushOf("#1D1D1F") });
            txtNodesStatus = new TextBlock { Text = "点击任意节点秒切，自动同步出口检测", FontSize = 12.5, Foreground = BrushOf("#6E6E73"), Margin = new Thickness(0, 4, 0, 0) };
            tStack.Children.Add(txtNodesStatus);
            Grid.SetColumn(tStack, 0); topGrid.Children.Add(tStack);

            var rightRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var segWrap = new Border
            {
                Background = BrushOf("#E6E8EE"),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 10, 0)
            };
            var segStack = new StackPanel { Orientation = Orientation.Horizontal };
            btnModeRule   = MakeRoutingModeBtn("规则", "rule");
            btnModeGlobal = MakeRoutingModeBtn("全局", "global");
            btnModeDirect = MakeRoutingModeBtn("直连", "direct");
            segStack.Children.Add(btnModeRule); segStack.Children.Add(btnModeGlobal); segStack.Children.Add(btnModeDirect);
            segWrap.Child = segStack;

            btnTestDelays = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "全部测速" };
            btnTestDelays.Click += async (s, e) => await TestAllNodeDelaysAsync();

            rightRow.Children.Add(segWrap); rightRow.Children.Add(btnTestDelays);
            Grid.SetColumn(rightRow, 1); topGrid.Children.Add(rightRow);

            stack.Children.Add(topGrid);
            nodesContainer = new StackPanel();
            stack.Children.Add(nodesContainer);
            return WrapPageContainer(stack);
        }

        private async Task LoadClashNodesAsync()
        {
            try
            {
                cachedGroups = await ClashController.GetProxyGroupsAsync();
                RenderClashNodes();
                txtNodesStatus.Text = string.Format("共 {0} 个策略组 · 点击卡片秒切节点", cachedGroups.Count);
            }
            catch (Exception ex) { txtNodesStatus.Text = "等待内核就绪：" + ex.Message; }
        }

        private void RenderClashNodes()
        {
            nodesContainer.Children.Clear();
            nodeGrids.Clear();
            nodeDelayLabels.Clear();

            foreach (var g in cachedGroups)
            {
                var gRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 10) };
                gRow.Children.Add(new TextBlock { Text = g.GroupName.Trim(), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = BrushOf("#48484A") });
                gRow.Children.Add(new TextBlock { Text = "· " + g.CurrentNode, FontSize = 12, Foreground = BrushOf("#007AFF"), Margin = new Thickness(8, 1, 0, 0) });
                nodesContainer.Children.Add(gRow);

                var grid = new UniformGrid { Columns = 3, Margin = new Thickness(-6, 0, -6, 18) };
                nodeGrids.Add(grid);

                foreach (var n in g.Nodes)
                {
                    string capturedGroup = g.GroupName;
                    string capturedNode = n.Name;
                    bool isSel = n.IsSelected;

                    var row = new Grid();
                    row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                    var nameTxt = new TextBlock
                    {
                        Text = n.Name,
                        FontSize = 13,
                        FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = isSel ? BrushOf("#007AFF") : BrushOf("#1D1D1F"),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Grid.SetRow(nameTxt, 0); row.Children.Add(nameTxt);

                    var meta = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                    meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    meta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var typeTxt = new TextBlock { Text = string.IsNullOrEmpty(n.Type) ? "Node" : n.Type, FontSize = 11, Foreground = BrushOf("#8E8E93") };
                    var delayTxt = new TextBlock
                    {
                        Text = FormatDelay(n.DelayMs),
                        FontSize = 11,
                        FontFamily = new FontFamily("Consolas"),
                        FontWeight = FontWeights.SemiBold,
                        Foreground = DelayBrush(n.DelayMs)
                    };
                    nodeDelayLabels[capturedGroup + "||" + capturedNode] = delayTxt;

                    Grid.SetColumn(typeTxt, 0); Grid.SetColumn(delayTxt, 1);
                    meta.Children.Add(typeTxt); meta.Children.Add(delayTxt);
                    Grid.SetRow(meta, 1); row.Children.Add(meta);

                    var card = MakeAppleCard(row, new Thickness(15, 13, 15, 13), 13);
                    card.Margin = new Thickness(6);
                    card.Cursor = Cursors.Hand;
                    if (isSel) { card.Background = BrushOf("#F0F7FF"); card.BorderBrush = BrushOf("#8CC4FF"); }
                    card.MouseEnter += (s, e) => { if (!isSel) card.BorderBrush = BrushOf("#C7CBD6"); };
                    card.MouseLeave += (s, e) => { if (!isSel) card.BorderBrush = BrushOf("#EAECEF"); };
                    card.MouseLeftButtonUp += async (s, e) =>
                    {
                        try
                        {
                            if (await ClashController.SelectNodeAsync(capturedGroup, capturedNode, true))
                            {
                                AddLog("NODE", string.Format("切换 [{0}] -> {1}（已重置旧连接防 IP 漂移）", capturedGroup, capturedNode));
                                toast.Show("已切换节点并重置旧连接：" + capturedNode, "ok");
                                await LoadClashNodesAsync();
                                await RunAuditAsync();
                            }
                            else
                            {
                                toast.Show("切换节点失败，请检查内核是否在线", "fail");
                            }
                        }
                        catch (Exception ex)
                        {
                            AddLog("NODE-ERR", "切换节点异常：" + ex.Message);
                            toast.Show("切换节点异常：" + ex.Message, "fail");
                        }
                    };
                    grid.Children.Add(card);
                }
                nodesContainer.Children.Add(grid);
            }
            UpdateResponsiveColumns();
        }

        // ==================== PAGE 4: AUDIT (APPLE GROUPED LIST) ====================
        private FrameworkElement BuildAuditPage()
        {
            var stack = new StackPanel();
            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 18) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tStack = new StackPanel();
            tStack.Children.Add(new TextBlock { Text = "环境体检", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = BrushOf("#1D1D1F") });
            var allChecks = AuditEngine.CreateInitialChecks();
            foreach (var c in allChecks) checkResults[c.Key] = c;

            txtAuditMeta = new TextBlock { Text = string.Format("{0} 项 2026-12 标准全并行检测（含边缘风控头、DIRECT 透传与版本指纹面）", allChecks.Count), FontSize = 12.5, Foreground = BrushOf("#6E6E73"), Margin = new Thickness(0, 4, 0, 0) };
            tStack.Children.Add(txtAuditMeta);
            Grid.SetColumn(tStack, 0); topGrid.Children.Add(tStack);

            var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var btnFix = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "一键修复", Margin = new Thickness(0, 0, 8, 0) };
            btnFix.Click += async (s, e) => await OnFixEnvAsync();

            var btnExp = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "导出报告", Margin = new Thickness(0, 0, 8, 0) };
            btnExp.Click += async (s, e) => await OnExportReportClickAsync();

            btnAuditRefresh = new Button { Style = (Style)FindResource("PrimaryButton"), Content = "重新体检" };
            btnAuditRefresh.Click += async (s, e) => await RunAuditAsync();

            acts.Children.Add(btnFix); acts.Children.Add(btnExp); acts.Children.Add(btnAuditRefresh);
            Grid.SetColumn(acts, 1); topGrid.Children.Add(acts);
            stack.Children.Add(topGrid);

            var netKeys = new HashSet<string> { "proxy", "tun", "ip", "baseline", "multiip", "iprep", "dns", "webrtc", "tls", "edge" };
            stack.Children.Add(MakeAppleSectionTitle("网络出口、基线与边缘风控"));
            stack.Children.Add(BuildGroupedAuditCard(allChecks.Where(c => netKeys.Contains(c.Key)).ToList()));

            stack.Children.Add(MakeAppleSectionTitle("本地指纹、零代理透传与客户端版本", 20));
            stack.Children.Add(BuildGroupedAuditCard(allChecks.Where(c => !netKeys.Contains(c.Key)).ToList()));

            return WrapPageContainer(stack);
        }

        private Border BuildGroupedAuditCard(List<CheckResult> items)
        {
            var listStack = new StackPanel();
            for (int i = 0; i < items.Count; i++)
            {
                var chk = items[i];
                var rowWrap = new Border
                {
                    Padding = new Thickness(20, 13, 20, 13),
                    BorderBrush = BrushOf("#F0F1F5"),
                    BorderThickness = new Thickness(0, 0, 0, i == items.Count - 1 ? 0 : 1)
                };

                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(188) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var titleTxt = new TextBlock { Text = chk.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = BrushOf("#1D1D1F"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(titleTxt, 0); g.Children.Add(titleTxt);

                var detailTxt = new TextBlock
                {
                    Text = "正在检测...",
                    FontSize = 12.2,
                    Foreground = BrushOf("#6E6E73"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(8, 0, 12, 0)
                };
                Grid.SetColumn(detailTxt, 1); g.Children.Add(detailTxt);

                var rightSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var timeTxt = new TextBlock { Text = "--", FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = BrushOf("#AEAEB2"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                var pillBg = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 9, 3), Background = BrushOf("#F2F2F7"), MinWidth = 50 };
                var pillTxt = new TextBlock { Text = "检测中", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = BrushOf("#8E8E93"), HorizontalAlignment = HorizontalAlignment.Center };
                pillBg.Child = pillTxt;
                rightSp.Children.Add(timeTxt); rightSp.Children.Add(pillBg);
                Grid.SetColumn(rightSp, 2); g.Children.Add(rightSp);

                rowWrap.Child = g;
                rowWrap.Cursor = Cursors.Hand;
                string capturedKey = chk.Key;
                rowWrap.MouseEnter += (s, e) => { rowWrap.Background = BrushOf("#F7F9FC"); };
                rowWrap.MouseLeave += (s, e) => { rowWrap.Background = Brushes.Transparent; };
                rowWrap.MouseLeftButtonUp += async (s, e) =>
                {
                    CheckResult curRes;
                    if (checkResults.TryGetValue(capturedKey, out curRes))
                    {
                        string lv = curRes.Level == CheckLevel.Ok ? "通过" : (curRes.Level == CheckLevel.Warn ? "提示" : "拦截");
                        string body = string.Format("状态：{0}（耗时 {1} ms）\n\n检测详情：\n{2}", lv, curRes.ElapsedMs, curRes.Detail);
                        await modal.ShowAlertAsync(curRes.Title, body, "关闭");
                    }
                };
                listStack.Children.Add(rowWrap);

                auditRows[chk.Key] = new AuditRowRef { RowContainer = rowWrap, PillBg = pillBg, PillText = pillTxt, DetailText = detailTxt, TimeText = timeTxt };
            }
            return MakeAppleCard(listStack, new Thickness(0), 16);
        }

        // ==================== PAGE 5: MULTI-AI ACCOUNTS & LOGS ====================
        private FrameworkElement BuildAccountsPage()
        {
            var stack = new StackPanel();
            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tStack = new StackPanel();
            tStack.Children.Add(new TextBlock { Text = "Claude 账号与日志", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = BrushOf("#1D1D1F") });
            txtAccountSub = new TextBlock
            {
                Text = "专注 Claude 桌面端、网页版与 Claude Code 的 A–D 物理隔离账号切换",
                FontSize = 12.5,
                Foreground = BrushOf("#6E6E73"),
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            tStack.Children.Add(txtAccountSub);
            Grid.SetColumn(tStack, 0); topGrid.Children.Add(tStack);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var btnArch = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "归档当前槽位", Margin = new Thickness(0, 0, 8, 0) };
            btnArch.Click += async (s, e) =>
            {
                btnArch.IsEnabled = false;
                AccountPlatform plat = currentAccountPlatform;
                string act = AccountManager.GetActiveSlot(plat);
                string err = null;
                try
                {
                    await Task.Run(() => AccountManager.SaveCurrentToSlot(plat, act));
                    AddLog("ACCOUNT", string.Format("已归档 [{0}] 当前登录态到槽位 {1}", plat, act));
                    toast.Show("已将当前 Claude 登录归档至槽位 " + act, "ok");
                    RefreshAccountsPage();
                }
                catch (Exception ex) { err = ex.Message; }
                finally { btnArch.IsEnabled = true; }
                if (err != null) await modal.ShowAlertAsync("归档失败", err);
            };
            btnKillPlatform = new Button { Style = (Style)FindResource("DangerButton"), Content = "关闭 Claude" };
            btnKillPlatform.Click += async (s, e) =>
            {
                AccountPlatform plat = currentAccountPlatform;
                string label = plat == AccountPlatform.ClaudeDesktop ? "Claude 桌面端"
                    : (plat == AccountPlatform.WebAllAi ? "Claude 隔离浏览器" : "Claude Code");
                int n = await Task.Run(() => AccountManager.StopPlatformProcesses(plat));
                toast.Show(n > 0 ? string.Format("已关闭 {0} 个 {1} 进程", n, label) : ("当前没有运行中的 " + label), "info");
            };
            btns.Children.Add(btnArch); btns.Children.Add(btnKillPlatform);
            Grid.SetColumn(btns, 1); topGrid.Children.Add(btns);
            stack.Children.Add(topGrid);

            // Clean Claude-Only Segmented Control (Claude Desktop | Claude Web | Claude Code)
            var platSegWrap = new Border
            {
                Background = BrushOf("#E6E8EE"),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 16)
            };
            var platSeg = new StackPanel { Orientation = Orientation.Horizontal };
            btnPlatClaude = MakePlatformTabBtn("Claude 桌面", AccountPlatform.ClaudeDesktop);
            btnPlatWeb    = MakePlatformTabBtn("Claude 网页", AccountPlatform.WebAllAi);
            btnPlatCode   = MakePlatformTabBtn("Claude Code", AccountPlatform.ClaudeCode);
            platSeg.Children.Add(btnPlatClaude);
            platSeg.Children.Add(btnPlatWeb);
            platSeg.Children.Add(btnPlatCode);
            platSegWrap.Child = platSeg;
            stack.Children.Add(platSegWrap);

            accountGrid = new UniformGrid { Columns = 2, Margin = new Thickness(-7, 0, -7, 24) };
            stack.Children.Add(accountGrid);
            UpdatePlatformTabsUI();

            stack.Children.Add(MakeAppleSectionTitle("运行日志与目录"));
            var logStack = new StackPanel();
            var toolRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            toolRow.Children.Add(MakeDirLinkBtn("应用目录", CoreManager.AppRoot));
            toolRow.Children.Add(MakeDirLinkBtn("浏览器目录", AccountManager.GetWebBaseDir()));
            toolRow.Children.Add(MakeDirLinkBtn("日志目录", AuditEngine.LogDir));
            var btnCopy = new Button { Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(12, 6, 12, 6), FontSize = 11.5, Content = "复制日志" };
            btnCopy.Click += (s, e) => { try { Clipboard.SetText(GetLogText()); toast.Show("运行日志已复制到剪贴板", "ok"); } catch { } };
            toolRow.Children.Add(btnCopy);
            logStack.Children.Add(toolRow);

            txtLogBox = new TextBox
            {
                IsReadOnly = true,
                Height = 190,
                Background = BrushOf("#F5F5F7"),
                Foreground = BrushOf("#3A3A3C"),
                BorderBrush = BrushOf("#EAECEF"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            logStack.Children.Add(txtLogBox);

            stack.Children.Add(MakeAppleCard(logStack, new Thickness(18, 16, 18, 16), 16));
            return WrapPageContainer(stack);
        }

        private Button MakePlatformTabBtn(string label, AccountPlatform platform)
        {
            var b = new Button { Content = label, Style = (Style)FindResource("SegmentButton") };
            b.Click += (s, e) =>
            {
                if (currentAccountPlatform == platform) return;
                currentAccountPlatform = platform;
                UpdatePlatformTabsUI();
                RefreshAccountsPage();
                Motion.FadeSlideIn(accountGrid, 8, 180);
            };
            return b;
        }

        private void UpdatePlatformTabsUI()
        {
            if (btnPlatClaude == null) return;
            btnPlatClaude.Style = (Style)FindResource(currentAccountPlatform == AccountPlatform.ClaudeDesktop ? "SegmentButtonActive" : "SegmentButton");
            btnPlatWeb.Style    = (Style)FindResource(currentAccountPlatform == AccountPlatform.WebAllAi      ? "SegmentButtonActive" : "SegmentButton");
            btnPlatCode.Style   = (Style)FindResource(currentAccountPlatform == AccountPlatform.ClaudeCode    ? "SegmentButtonActive" : "SegmentButton");

            if (btnKillPlatform != null)
            {
                if (currentAccountPlatform == AccountPlatform.ClaudeDesktop)
                    btnKillPlatform.Content = "关闭 Claude";
                else if (currentAccountPlatform == AccountPlatform.WebAllAi)
                    btnKillPlatform.Content = "关闭隔离浏览器";
                else
                    btnKillPlatform.Content = "关闭 Claude Code";
            }

            if (txtAccountSub != null)
            {
                if (currentAccountPlatform == AccountPlatform.ClaudeDesktop)
                    txtAccountSub.Text = "Claude 桌面端（MSIX）A–D 独立登录态快照切换，自动归档当前账号并保留 MCP 与语言配置";
                else if (currentAccountPlatform == AccountPlatform.WebAllAi)
                    txtAccountSub.Text = "A–D 四个物理隔离的 US-Chrome 环境（独立 Profile、Cookie 与防泄露配置），可并排登录多个 Claude 网页账号，彻底防 Cookie 关联";
                else
                    txtAccountSub.Text = "Claude Code CLI 独立凭据快照（仅切换登录认证，完好保留你的 skills、CLAUDE.md 与项目历史）";
            }
        }

        private void RefreshAccountsPage()
        {
            if (accountGrid == null) return;
            int gen = Interlocked.Increment(ref accountRefreshGen);
            AccountPlatform capturedPlat = currentAccountPlatform;
            Task.Run(() =>
            {
                List<AccountSlotInfo> slots;
                try
                {
                    slots = AccountManager.GetSlotsInfo(capturedPlat);
                }
                catch { return; }
                this.Dispatcher.BeginInvoke((Action)(() =>
                {
                    if (gen != accountRefreshGen || accountGrid == null) return;
                    RenderAccountSlots(capturedPlat, slots);
                }));
            });
        }

        private void RenderAccountSlots(AccountPlatform capturedPlat, List<AccountSlotInfo> slots)
        {
            accountGrid.Children.Clear();
            string[] avatarHex = new string[] { "#007AFF", "#34C759", "#FF9500", "#AF52DE" };

            for (int i = 0; i < slots.Count; i++)
            {
                var info = slots[i];
                string capturedSlot = info.Slot;

                var sp = new StackPanel();
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var av = new Border
                {
                    Width = 38,
                    Height = 38,
                    CornerRadius = new CornerRadius(19),
                    Background = BrushOf(avatarHex[i % avatarHex.Length]),
                    Margin = new Thickness(0, 0, 12, 0),
                    Child = new TextBlock { Text = info.Slot, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                };
                Grid.SetColumn(av, 0); top.Children.Add(av);

                var nStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                nStack.Children.Add(new TextBlock { Text = info.Label, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = BrushOf("#1D1D1F") });
                double mb = info.SizeBytes / (1024.0 * 1024.0);
                string subDesc = info.HasSnapshot
                    ? string.Format("{0} · {1:F1} MB", info.LastSaved, mb)
                    : (info.IsActive ? "当前活跃" : (capturedPlat == AccountPlatform.WebAllAi ? "全新隔离浏览器 · 点击直达" : "空槽位"));
                nStack.Children.Add(new TextBlock
                {
                    Text = subDesc,
                    FontSize = 11.5,
                    Foreground = BrushOf("#8E8E93"),
                    Margin = new Thickness(0, 2, 0, 0)
                });
                var bLine = AuditEngine.GetBaselineForSlot(capturedSlot);
                if (bLine != null && !string.IsNullOrEmpty(bLine.ExitIp))
                {
                    nStack.Children.Add(new TextBlock
                    {
                        Text = string.Format("绑定基线：{0} · {1} · {2}", bLine.ExitIp, bLine.City, bLine.Asn),
                        FontSize = 10.5,
                        FontFamily = new FontFamily("Consolas"),
                        Foreground = BrushOf("#007AFF"),
                        Margin = new Thickness(0, 3, 0, 0),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }
                Grid.SetColumn(nStack, 1); top.Children.Add(nStack);

                if (info.IsActive && capturedPlat != AccountPlatform.WebAllAi)
                {
                    var pill = new Border
                    {
                        Background = BrushOf("#E9F8EE"),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(9, 3, 9, 3),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock { Text = "当前", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = BrushOf("#1B8A3D") }
                    };
                    Grid.SetColumn(pill, 2); top.Children.Add(pill);
                }
                sp.Children.Add(top);

                if (capturedPlat == AccountPlatform.WebAllAi)
                {
                    var webRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
                    var bOpen = MakeWebAiSlotBtn("打开 Claude 网页", capturedSlot, "https://claude.ai");
                    bOpen.Style = (Style)FindResource("PrimaryButton");
                    bOpen.Padding = new Thickness(12, 6, 12, 6);
                    bOpen.Margin = new Thickness(0, 0, 8, 0);
                    bOpen.FontSize = 11.5;

                    var bRen = new Button
                    {
                        Style = (Style)FindResource("SecondaryButton"),
                        Padding = new Thickness(12, 6, 12, 6),
                        FontSize = 11.5,
                        Content = "改备注"
                    };
                    bRen.Click += async (s, e) => await OnRenameSlotAsync(capturedPlat, capturedSlot, info.Label);
                    webRow.Children.Add(bOpen);
                    webRow.Children.Add(bRen);
                    sp.Children.Add(webRow);
                }
                else
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
                    var bUse = new Button
                    {
                        Style = (Style)FindResource(info.IsActive ? "PrimaryButton" : "SecondaryButton"),
                        Padding = new Thickness(12, 6, 12, 6),
                        FontSize = 11.5,
                        Content = info.IsActive ? "安全启动" : "切换到 " + info.Slot
                    };
                    bUse.Click += async (s, e) => await OnSwitchSlotClickAsync(capturedPlat, capturedSlot);

                    var bRen = new Button
                    {
                        Style = (Style)FindResource("SecondaryButton"),
                        Padding = new Thickness(12, 6, 12, 6),
                        Margin = new Thickness(8, 0, 0, 0),
                        FontSize = 11.5,
                        Content = "改备注"
                    };
                    bRen.Click += async (s, e) => await OnRenameSlotAsync(capturedPlat, capturedSlot, info.Label);

                    row.Children.Add(bUse); row.Children.Add(bRen);
                    sp.Children.Add(row);
                }

                var card = MakeAppleCard(sp, new Thickness(18, 16, 18, 16), 15);
                card.Margin = new Thickness(7);
                if (info.IsActive && capturedPlat != AccountPlatform.WebAllAi) card.BorderBrush = BrushOf("#9CE0B1");
                accountGrid.Children.Add(card);
            }
        }

        private Button MakeWebAiSlotBtn(string aiName, string slot, string url)
        {
            var b = new Button
            {
                Style = (Style)FindResource("SecondaryButton"),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 4),
                FontSize = 11,
                Content = aiName
            };
            b.Click += async (s, e) =>
            {
                if (!await RunLivePreLaunchGateAsync("Claude 网页版（槽位 " + slot + "）", slot)) return;
                string err = null;
                try
                {
                    await Task.Run(() =>
                    {
                        AccountManager.SwitchToSlot(AccountPlatform.WebAllAi, slot);
                        AccountManager.LaunchUsChrome(slot, url);
                    });
                    AddLog("LAUNCH", string.Format("通过实时安检 · 独立环境 {0} 打开 {1}", slot, aiName));
                    toast.Show(string.Format("安检通过 · 已在独立环境 {0} 打开 {1}", slot, aiName), "ok");
                    RefreshAccountsPage();
                }
                catch (Exception ex) { err = ex.Message; }
                if (err != null) await modal.ShowAlertAsync("打开失败", err);
            };
            return b;
        }

        // ==================== RESPONSIVE ENGINE ====================
        private void UpdateResponsiveColumns()
        {
            double w = Math.Max(320, this.ActualWidth - 222);
            if (launchGrid != null)   launchGrid.Columns   = w >= 720 ? 3 : 1;
            if (subsGrid != null)     subsGrid.Columns     = w >= 660 ? 2 : 1;
            if (accountGrid != null)  accountGrid.Columns  = w >= 660 ? 2 : 1;
            foreach (var ng in nodeGrids) ng.Columns = w >= 780 ? 3 : (w >= 500 ? 2 : 1);
        }

        // ==================== SMOOTH AUDIT & ANIMATED SCORE RING ====================
        private async Task RunAuditAsync()
        {
            if (isChecking) return;
            isChecking = true;
            if (btnAuditRefresh != null) btnAuditRefresh.IsEnabled = false;
            if (btnDashRefresh != null) btnDashRefresh.IsEnabled = false;

            txtTopStatus.Text = "正在检测...";
            topStatusDot.Fill = BrushOf("#007AFF");
            Motion.StartBreath(topStatusDot);
            txtScoreLabel.Text = "检测中";

            currentSnap = new AuditSnapshot();
            var sw = Stopwatch.StartNew();

            try
            {
                await AuditEngine.RunAllChecksAsync(currentSnap, res =>
                {
                    this.Dispatcher.BeginInvoke((Action)(() =>
                    {
                        checkResults[res.Key] = res;
                        UpdateAuditRowUI(res);
                    }));
                });
                sw.Stop();
                UpdateHeroAndSummary(sw.ElapsedMilliseconds);
                AddLog("AUDIT", string.Format("{0} 项体检完成（{1:F2}s）| 出口: {2} ({3}, CF:{4}) | DNS: {5}",
                    checkResults.Count, sw.ElapsedMilliseconds / 1000.0, currentSnap.ExitIp, currentSnap.ExitCountry, currentSnap.CfColo, currentSnap.DnsGeo));
            }
            catch (Exception ex)
            {
                AddLog("AUDIT-ERR", "体检异常：" + ex.Message);
            }
            finally
            {
                Motion.StopBreath(topStatusDot);
                if (btnAuditRefresh != null) btnAuditRefresh.IsEnabled = true;
                if (btnDashRefresh != null) btnDashRefresh.IsEnabled = true;
                isChecking = false;
            }
        }

        private void AnimateScoreRing(int targetScore, Color strokeColor)
        {
            if (scoreAnimTimer != null)
            {
                scoreAnimTimer.Stop();
                scoreAnimTimer = null;
            }
            scoreArcPath.Stroke = new SolidColorBrush(strokeColor);
            double startScore = currentDisplayedScore;
            currentDisplayedScore = targetScore;
            int frames = 22;
            int step = 0;
            scoreAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            scoreAnimTimer.Tick += (s, e) =>
            {
                step++;
                double t = Math.Min(1.0, (double)step / frames);
                double eased = 1.0 - Math.Pow(1.0 - t, 3);
                double cur = startScore + (targetScore - startScore) * eased;
                txtScoreNum.Text = ((int)Math.Round(cur)).ToString();
                scoreArcPath.Data = BuildArcGeometry(46, 46, 42, Math.Max(4, cur) / 100.0 * 359.5);
                if (step >= frames && scoreAnimTimer != null) { scoreAnimTimer.Stop(); scoreAnimTimer = null; }
            };
            scoreAnimTimer.Start();
        }

        private void UpdateAuditRowUI(CheckResult res)
        {
            AuditRowRef r;
            if (!auditRows.TryGetValue(res.Key, out r)) return;
            r.DetailText.Text = res.Detail;
            r.DetailText.ToolTip = res.Detail;
            r.RowContainer.ToolTip = res.Title + "：" + res.Detail + "（点击查看完整说明）";
            r.TimeText.Text = res.ElapsedMs + " ms";

            if (res.Level == CheckLevel.Ok)
            {
                r.PillText.Text = "通过"; r.PillText.Foreground = BrushOf("#1B8A3D"); r.PillBg.Background = BrushOf("#E9F8EE");
            }
            else if (res.Level == CheckLevel.Warn)
            {
                r.PillText.Text = "提示"; r.PillText.Foreground = BrushOf("#B86B00"); r.PillBg.Background = BrushOf("#FFF4E5");
            }
            else
            {
                r.PillText.Text = "拦截"; r.PillText.Foreground = BrushOf("#D92D20"); r.PillBg.Background = BrushOf("#FFECEB");
            }
        }

        private void UpdateHeroAndSummary(long totalMs)
        {
            int ok = checkResults.Values.Count(c => c.Level == CheckLevel.Ok);
            int warn = checkResults.Values.Count(c => c.Level == CheckLevel.Warn);
            int fail = checkResults.Values.Count(c => c.Level == CheckLevel.Fail);
            int total = Math.Max(1, checkResults.Count);

            int score = Math.Max(0, 100 - fail * 22 - warn * 6);
            Color arcCol = fail > 0
                ? Color.FromRgb(255, 59, 48)
                : (warn > 0 ? Color.FromRgb(255, 149, 0) : Color.FromRgb(52, 199, 89));
            AnimateScoreRing(score, arcCol);

            double sec = totalMs / 1000.0;
            if (fail > 0)
            {
                txtScoreLabel.Text = "需处理";
                topStatusDot.Fill = BrushOf("#FF3B30");
                txtTopStatus.Text = string.Format("{0} 项异常 · 已拦截", fail);
                txtTopStatus.Foreground = BrushOf("#D92D20");
            }
            else
            {
                txtScoreLabel.Text = (warn > 0) ? "已保护" : "纯净满分";
                topStatusDot.Fill = BrushOf("#34C759");
                txtTopStatus.Text = string.Format("{0}, {1} · 已保护", currentSnap.ExitCity, currentSnap.ExitCountry);
                txtTopStatus.Foreground = BrushOf("#1B8A3D");
            }

            txtHeroLocation.Text = !string.IsNullOrEmpty(currentSnap.ExitCity)
                ? string.Format("{0}, {1}", currentSnap.ExitCity, currentSnap.ExitCountry)
                : (!string.IsNullOrEmpty(currentSnap.ExitIp) ? currentSnap.ExitIp : "未连接美区 VPN");
            txtHeroMeta.Text = string.Format("{0} · {1} · Cloudflare {2} · 耗时 {3:F1}s",
                string.IsNullOrEmpty(currentSnap.ExitIp) ? "--" : currentSnap.ExitIp,
                string.IsNullOrEmpty(currentSnap.ExitOrg) ? "待探测" : currentSnap.ExitOrg,
                string.IsNullOrEmpty(currentSnap.CfColo) ? "--" : currentSnap.CfColo,
                sec);

            txtSumNode.Text = !string.IsNullOrEmpty(currentSnap.DnsGeo) && currentSnap.DnsGeo.IndexOf("United States", StringComparison.OrdinalIgnoreCase) >= 0
                ? "零泄露 · 美国"
                : (string.IsNullOrEmpty(currentSnap.DnsGeo) ? "检测中" : "需关注");
            txtSumNodeSub.Text = string.IsNullOrEmpty(currentSnap.DnsGeo) ? "--" : currentSnap.DnsGeo;

            txtSumAudit.Text = string.Format("{0} / {1} 通过", ok, total);
            txtSumAuditSub.Text = fail > 0
                ? string.Format("{0} 项异常 · 点击查看 →", fail)
                : string.Format("查看全部 {0} 项详情 →", total);

            if (txtAuditMeta != null)
                txtAuditMeta.Text = string.Format("最近体检耗时 {0:F2} 秒 · 通过 {1} · 提示 {2} · 异常 {3}", sec, ok, warn, fail);
        }

        private Geometry BuildArcGeometry(double cx, double cy, double r, double angleDeg)
        {
            double startRad = -Math.PI / 2.0;
            double endRad = startRad + angleDeg * Math.PI / 180.0;
            Point p1 = new Point(cx + r * Math.Cos(startRad), cy + r * Math.Sin(startRad));
            Point p2 = new Point(cx + r * Math.Cos(endRad), cy + r * Math.Sin(endRad));
            var fig = new PathFigure { StartPoint = p1, IsClosed = false };
            fig.Segments.Add(new ArcSegment(p2, new Size(r, r), 0, angleDeg > 180.0, SweepDirection.Clockwise, true));
            var geo = new PathGeometry();
            geo.Figures.Add(fig);
            return geo;
        }

        // ==================== VPN & CUSTOM INTERACTIONS ====================
        private void UpdateVpnButtonUI(bool busy)
        {
            if (btnVpnToggle == null) return;
            var mode = CoreManager.GetCurrentMode();
            if (busy)
            {
                btnVpnToggle.IsEnabled = false;
                btnVpnToggle.Style = (Style)FindResource("SecondaryButton");
                btnVpnToggle.Content = "正在配置...";
                txtSidebarVpnMode.Text = "正在切换环境...";
                txtSidebarVpnMode.Foreground = BrushOf("#FF9500");
                return;
            }
            btnVpnToggle.IsEnabled = true;
            var pc = SystemEnvironmentManager.InspectStatus();
            if (mode == VpnRuntimeMode.BuiltInCore)
            {
                btnVpnToggle.Style = (Style)FindResource("ConnectedButton");
                btnVpnToggle.Content = pc.IsAllTakenOver ? "整机已接管 · 还原" : "已连接 · 一键还原";
                txtSidebarVpnMode.Text = "● 内置 VPN · 整机接管中";
                txtSidebarVpnMode.Foreground = BrushOf("#1B8A3D");
            }
            else if (mode == VpnRuntimeMode.ExternalClashVerge)
            {
                btnVpnToggle.Style = (Style)FindResource("PrimaryButton");
                btnVpnToggle.Content = "一键接管整机环境";
                txtSidebarVpnMode.Text = "● 外部 Clash 在线";
                txtSidebarVpnMode.Foreground = BrushOf("#007AFF");
            }
            else
            {
                btnVpnToggle.Style = (Style)FindResource("PrimaryButton");
                btnVpnToggle.Content = "一键开启美区 AI 环境";
                txtSidebarVpnMode.Text = "○ 国内日常模式";
                txtSidebarVpnMode.Foreground = BrushOf("#8E8E93");
                txtSidebarSpeed.Text = "↑ 0 B/s   ↓ 0 B/s";
            }
        }

        private void StartLiveTrafficFeed()
        {
            CoreManager.StartTrafficMonitor((up, down) =>
            {
                if (txtSidebarSpeed == null) return;
                this.Dispatcher.BeginInvoke((Action)(() =>
                {
                    txtSidebarSpeed.Text = string.Format("↑ {0}   ↓ {1}", CoreManager.FormatSpeed(up), CoreManager.FormatSpeed(down));
                }));
            });
        }

        private async Task OnVpnToggleClickAsync()
        {
            var mode = CoreManager.GetCurrentMode();
            if (mode == VpnRuntimeMode.BuiltInCore)
            {
                bool yes = await modal.ShowConfirmAsync(
                    "一键还原为国内日常环境？",
                    "将安全关闭内置美国 VPN，并把整台电脑恢复为北京时间（UTC+8）、中文区域格式（zh-CN），同时清理终端代理变量。",
                    "立即还原", "继续保持美区", true);
                if (!yes) return;

                UpdateVpnButtonUI(true);
                string report = await SystemEnvironmentManager.RestoreNormalCnEnvironmentAsync();
                AddLog("PC-RESTORE", report.Replace("\r\n", " | "));
                UpdateVpnButtonUI(false);
                await RunAuditAsync();
                toast.Show("已一键还原为国内日常环境", "info");
                return;
            }

            bool takeOver = (mode == VpnRuntimeMode.ExternalClashVerge);
            if (takeOver)
            {
                bool yes = await modal.ShowConfirmAsync(
                    "接管整台电脑为纯美区 AI 环境？",
                    "将停止外部 Clash Verge，由本软件内置 Mihomo 核心独立接管（内置美国 VPN + 美西时区 + en-US + 禁 SMHNR/IPv6 + 6 大 AI 全生态分流）。",
                    "一键接管", "暂不切换", false);
                if (!yes) return;
            }

            // Auto-download core if missing before takeover
            if (!CoreManager.IsCoreBinaryPresent())
            {
                modal.ShowLoading("正在下载 Mihomo 内核与规则库", "首次连接将自动下载内核、GeoData 与规则集...");
                var bootRes = await CoreManager.EnsureCoreReadyAsync((msg, pct) =>
                {
                    this.Dispatcher.BeginInvoke((Action)(() => modal.UpdateLoading(msg + " (" + pct + "%)")));
                });
                modal.HideLoading();
                if (!bootRes.Item1)
                {
                    await modal.ShowAlertAsync("内核初始化失败", bootRes.Item2);
                    return;
                }
            }

            if (!CoreManager.IsBuiltInCoreAvailable() && SubscriptionManager.LoadAll().Count == 0 && !takeOver)
            {
                navSubs.IsChecked = true;
                await modal.ShowAlertAsync("请先导入订阅", "内置 Mihomo 内核已就绪，请先在「订阅与规则」页粘贴你的订阅链接或导入本地 YAML，再点击一键开启。");
                return;
            }

            UpdateVpnButtonUI(true);
            bool syncCli = (chkSyncCliEnv != null && chkSyncCliEnv.IsChecked == true);
            var res = await SystemEnvironmentManager.EnableUsAiTakeoverAsync(takeOver, syncCli);
            AddLog(res.Item1 ? "PC-TAKEOVER" : "VPN-ERR", res.Item2.Replace("\r\n", " | "));
            UpdateVpnButtonUI(false);

            if (!res.Item1)
            {
                await modal.ShowAlertAsync("接管遇到异常", res.Item2);
                return;
            }
            toast.Show("整机已切换为纯美区 AI 环境", "ok");
            StartLiveTrafficFeed();
            currentRoutingMode = await ClashController.GetRoutingModeAsync();
            UpdateRoutingModeButtonsUI();
            await RunAuditAsync();
            await LoadClashNodesAsync();
        }

        private async Task OnAddSubscriptionClickAsync()
        {
            btnAddSub.IsEnabled = false;
            txtSubStatus.Text = "正在下载并用内置 Mihomo 校验节点...";
            Tuple<bool, string, SubscriptionItem> res;
            try
            {
                res = await SubscriptionManager.AddOrUpdateSubscriptionAsync(txtSubName.Text, txtSubUrl.Text, chkSubViaProxy.IsChecked == true);
            }
            catch (Exception ex)
            {
                res = Tuple.Create<bool, string, SubscriptionItem>(false, "导入异常：" + ex.Message, null);
            }
            finally
            {
                btnAddSub.IsEnabled = true;
            }

            if (!res.Item1)
            {
                txtSubStatus.Text = res.Item2;
                await modal.ShowAlertAsync("导入失败", res.Item2);
                return;
            }

            txtSubName.Text = "";
            txtSubUrl.Text = "";
            txtSubStatus.Text = res.Item2;
            AddLog("SUB", "导入订阅 [" + res.Item3.Name + "]: " + res.Item2);
            RefreshSubsPage();

            bool applyNow = await modal.ShowConfirmAsync("订阅导入成功", res.Item2 + "\n\n是否立即启用此订阅并套用内置全 AI 规则？", "立即启用", "稍后");
            if (applyNow) await ActivateSubscriptionAndReloadAsync(res.Item3);
        }

        private async Task OnImportLocalYamlClickAsync()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "选择 YAML 配置文件", Filter = "YAML (*.yaml;*.yml)|*.yaml;*.yml|所有文件 (*.*)|*.*" };
            if (dlg.ShowDialog() != true) return;
            string subName = txtSubName.Text;
            string filePath = dlg.FileName;
            modal.ShowLoading("正在校验本地 YAML", "正在解析节点并用内置 Mihomo 进行语法验证...");
            var res = await Task.Run(() => SubscriptionManager.ImportLocalYaml(subName, filePath));
            modal.HideLoading();
            if (!res.Item1) { await modal.ShowAlertAsync("导入失败", res.Item2); return; }
            AddLog("SUB", "导入本地 YAML [" + res.Item3.Name + "]");
            RefreshSubsPage();
            toast.Show(res.Item2, "ok");
        }

        private async Task OnUpdateSubscriptionClickAsync(SubscriptionItem sub)
        {
            txtSubStatus.Text = "正在更新订阅 " + sub.Name + "...";
            var res = await SubscriptionManager.AddOrUpdateSubscriptionAsync(sub.Name, sub.Url, chkSubViaProxy.IsChecked == true, sub.Id);
            if (!res.Item1) { await modal.ShowAlertAsync("更新失败", res.Item2); return; }
            txtSubStatus.Text = "更新完成：" + res.Item2;
            AddLog("SUB", "更新订阅 [" + sub.Name + "]: " + res.Item2);
            RefreshSubsPage();
            toast.Show("订阅更新完成：" + sub.Name, "ok");
            if (sub.IsActive) await ActivateSubscriptionAndReloadAsync(res.Item3);
        }

        private async Task ActivateSubscriptionAndReloadAsync(SubscriptionItem sub)
        {
            string modeCopy = currentRoutingMode;
            var applyRes = await Task.Run(() =>
            {
                string err;
                bool ok = SubscriptionManager.ApplySubscriptionToCore(sub, modeCopy, out err);
                return Tuple.Create(ok, err);
            });
            if (!applyRes.Item1)
            {
                await modal.ShowAlertAsync("应用失败", applyRes.Item2);
                return;
            }
            RefreshSubsPage();
            AddLog("SUB", "已切换订阅为 [" + sub.Name + "]");
            if (CoreManager.IsBuiltInCoreRunning())
            {
                bool ok = await ClashController.ReloadCoreConfigAsync(CoreManager.CoreConfig);
                if (!ok) { CoreManager.StopBuiltInVpn(); await CoreManager.StartBuiltInVpnAsync(false); }
            }
            else
            {
                bool takeOver = CoreManager.IsExternalClashRunning();
                if (takeOver)
                {
                    bool yes = await modal.ShowConfirmAsync(
                        "接管外部 Clash Verge？",
                        "检测到外部 Clash Verge 正在运行。启用此订阅将关闭外部 Clash 并由内置 Mihomo 接管，是否继续？",
                        "接管并启用", "取消");
                    if (!yes) return;
                }
                await CoreManager.StartBuiltInVpnAsync(takeOver);
                UpdateVpnButtonUI(false);
            }
            toast.Show("已启用订阅：" + sub.Name, "ok");
            StartLiveTrafficFeed();
            await LoadClashNodesAsync();
            await RunAuditAsync();
        }

        private async Task OnSaveCustomRulesClickAsync()
        {
            string ruleText = txtCustomRules.Text ?? "";
            string syntaxErr;
            if (!RuleEngine.ValidateCustomRules(ruleText, out syntaxErr))
            {
                await modal.ShowAlertAsync("自定义规则校验未通过", syntaxErr);
                return;
            }

            string prevRules = File.Exists(RuleEngine.CustomRulesFile) ? File.ReadAllText(RuleEngine.CustomRulesFile, Encoding.UTF8) : "";
            RuleEngine.SaveCustomRules(ruleText);
            string modeCopy = currentRoutingMode;
            var rebuildRes = await Task.Run(() =>
            {
                string err;
                bool ok = SubscriptionManager.RebuildActiveCoreConfig(modeCopy, out err);
                return Tuple.Create(ok, err);
            });
            if (!rebuildRes.Item1)
            {
                RuleEngine.SaveCustomRules(prevRules); // rollback invalid rules
                await modal.ShowAlertAsync("Mihomo 规则校验未通过（已自动回滚）", rebuildRes.Item2);
                return;
            }
            RefreshSubsPage();
            if (CoreManager.IsBuiltInCoreRunning())
            {
                await ClashController.ReloadCoreConfigAsync(CoreManager.CoreConfig);
                await RunAuditAsync();
            }
            AddLog("RULE", "已保存自定义规则并热重载内核");
            toast.Show("自定义规则已保存并热重载生效", "ok");
        }

        private Button MakeRoutingModeBtn(string text, string mode)
        {
            var b = new Button { Content = text, Style = (Style)FindResource("SegmentButton") };
            b.Click += async (s, e) =>
            {
                if (await ClashController.SetRoutingModeAsync(mode))
                {
                    currentRoutingMode = mode;
                    UpdateRoutingModeButtonsUI();
                    AddLog("MODE", "切换路由模式 -> " + mode.ToUpperInvariant());
                    toast.Show("路由模式已切换为 " + text, "info");
                    await RunAuditAsync();
                }
            };
            return b;
        }

        private void UpdateRoutingModeButtonsUI()
        {
            if (btnModeRule == null) return;
            btnModeRule.Style   = (Style)FindResource(currentRoutingMode == "rule"   ? "SegmentButtonActive" : "SegmentButton");
            btnModeGlobal.Style = (Style)FindResource(currentRoutingMode == "global" ? "SegmentButtonActive" : "SegmentButton");
            btnModeDirect.Style = (Style)FindResource(currentRoutingMode == "direct" ? "SegmentButtonActive" : "SegmentButton");
        }

        private async Task TestAllNodeDelaysAsync()
        {
            btnTestDelays.IsEnabled = false;
            txtNodesStatus.Text = "正在并发测速...";
            try
            {
                var unique = new HashSet<string>();
                foreach (var g in cachedGroups)
                    foreach (var n in g.Nodes) unique.Add(n.Name);

                using (var sem = new SemaphoreSlim(16, 16))
                {
                    await Task.WhenAll(unique.Select(async nodeName =>
                    {
                        await sem.WaitAsync();
                        try
                        {
                            int ms = await ClashController.TestNodeDelayAsync(nodeName);
                            this.Dispatcher.BeginInvoke((Action)(() =>
                            {
                                foreach (var kv in nodeDelayLabels)
                                    if (kv.Key.EndsWith("||" + nodeName)) { kv.Value.Text = FormatDelay(ms); kv.Value.Foreground = DelayBrush(ms); }
                            }));
                        }
                        finally { sem.Release(); }
                    }).ToArray());
                }
                txtNodesStatus.Text = "测速完成";
                toast.Show("全部节点并发测速完成", "ok");
            }
            catch (Exception ex)
            {
                txtNodesStatus.Text = "测速异常：" + ex.Message;
            }
            finally
            {
                btnTestDelays.IsEnabled = true;
            }
        }

        private void SetupTimers()
        {
            clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            clockTimer.Tick += (s, e) => UpdateUsClock();
            clockTimer.Start();
            UpdateUsClock();

            killSwitchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            killSwitchTimer.Tick += async (s, e) =>
            {
                if (sentinelBusy) return;
                sentinelBusy = true;
                try
                {
                    bool ksOn = (chkKillSwitch != null && chkKillSwitch.IsChecked == true);
                    string modeNow = currentRoutingMode;
                    var tunCheck = await Task.Run(() =>
                    {
                        string r;
                        bool ok = AuditEngine.QuickCheckProxyAndTun(out r);
                        return Tuple.Create(ok, r);
                    });

                    if (!tunCheck.Item1)
                    {
                        if (txtSidebarSentinel != null)
                        {
                            txtSidebarSentinel.Text = "● 隧道中断 · 哨兵警戒";
                            txtSidebarSentinel.Foreground = BrushOf("#D92D20");
                        }
                        if (ksOn && !killSwitchTriggered)
                        {
                            killSwitchTriggered = true;
                            int killed = await Task.Run(() => AccountManager.StopClaudeProcesses());
                            string msg = killed > 0 ? string.Format("代理断开 ({0})，已急停 {1} 个 Claude 进程", tunCheck.Item2, killed) : ("代理异常：" + tunCheck.Item2);
                            AddLog("KILL-SWITCH", msg);
                            toast.Show(msg, "fail", 5000);
                        }
                        return;
                    }
                    else if (killSwitchTriggered)
                    {
                        killSwitchTriggered = false;
                        AddLog("KILL-SWITCH", "网络隧道已恢复");
                        toast.Show("网络隧道已恢复在线", "ok");
                    }

                    // Real-time Mihomo /connections sentinel (off UI thread)
                    var traffic = await ClashController.InspectClaudeConnectionsAsync();
                    if (!traffic.ApiOk) return;

                    if (traffic.DirectLeakConns > 0)
                    {
                        string leaked = string.Join(", ", traffic.LeakedHosts.ToArray());
                        if (txtSidebarSentinel != null)
                        {
                            txtSidebarSentinel.Text = string.Format("⚠ 检测到 {0} 条直连泄露！", traffic.DirectLeakConns);
                            txtSidebarSentinel.Foreground = BrushOf("#D92D20");
                        }
                        if (ksOn && modeNow != "direct" && (DateTime.UtcNow - lastSentinelKillUtc).TotalSeconds > 30)
                        {
                            lastSentinelKillUtc = DateTime.UtcNow;
                            int killed = await Task.Run(() => AccountManager.StopClaudeProcesses());
                            string msg = string.Format("拦截 Claude 直连泄露 ({0})，已急停 {1} 个进程", leaked, killed);
                            AddLog("LEAK-BLOCK", msg);
                            toast.Show(msg, "fail", 6000);
                        }
                    }
                    else if (traffic.TotalClaudeConns > 0)
                    {
                        if (txtSidebarSentinel != null)
                        {
                            txtSidebarSentinel.Text = string.Format("● Claude 托管 · {0} 条美区 · 0 泄露", traffic.ProxiedConns);
                            txtSidebarSentinel.Foreground = BrushOf("#1B8A3D");
                        }
                    }
                    else
                    {
                        if (txtSidebarSentinel != null)
                        {
                            bool claudeUp = await Task.Run(() => AccountManager.IsClaudeRunning());
                            txtSidebarSentinel.Text = claudeUp ? "● Claude 在线 · 全美区 L3 护航" : "● L3 TUN 透明哨兵 · 0 泄露";
                            txtSidebarSentinel.Foreground = claudeUp ? BrushOf("#1B8A3D") : BrushOf("#6E6E73");
                        }
                    }
                }
                catch { }
                finally { sentinelBusy = false; }
            };
            killSwitchTimer.Start();
        }

        private void UpdateUsClock()
        {
            if (txtSumClock == null) return;
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
                var nowUs = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);
                txtSumClock.Text = nowUs.ToString("HH:mm:ss");
                txtSumClockSub.Text = string.Format("{0} ({1})", nowUs.ToString("yyyy-MM-dd"), tz.IsDaylightSavingTime(nowUs) ? "PDT" : "PST");
            }
            catch { txtSumClock.Text = DateTime.Now.ToString("HH:mm:ss"); }
        }

        private async Task<bool> RunLivePreLaunchGateAsync(string targetLabel, string baseKey)
        {
            if (!this.IsVisible || this.WindowState == WindowState.Minimized)
                RestoreFromTray();
            if (string.IsNullOrEmpty(baseKey)) baseKey = "claude:" + AccountManager.GetActiveSlot(AccountPlatform.ClaudeDesktop);
            modal.ShowLoading(
                "启动前实时安检与风控头校验 · " + targetLabel,
                "正在现场复核 VPN/TUN · 出口 IP · 上次基线 · 边缘风控头(region/CF) · DNS 零泄露 · 时区 · IPv6...");

            AuditEngine.PreLaunchGateResult gate;
            try
            {
                gate = await AuditEngine.RunPreLaunchLiveGateAsync(baseKey);
            }
            finally
            {
                modal.HideLoading();
            }

            foreach (var c in gate.Checks)
            {
                checkResults[c.Key] = c;
                UpdateAuditRowUI(c);
            }

            if (!gate.Passed)
            {
                AddLog("BLOCK", string.Format("实时安检拦截 [{0}]：{1}", targetLabel, gate.FailureSummary.Replace("\n", " | ")));
                await modal.ShowAlertAsync(
                    "实时安检未通过 · 已拦截启动",
                    string.Format("为保护账号安全，已阻止启动 {0}：\n\n{1}\n\n请先修复或切回原节点后再重试。", targetLabel, gate.FailureSummary),
                    "我知道了");
                return false;
            }

            // Explicit Drift Confirmation Gate: Claude tracks environment changes (IP / City / ASN / CF PoP)!
            if (gate.BaselineDiff != null && gate.BaselineDiff.HasSoftDrift)
            {
                string diffLines = string.Join("\n", gate.BaselineDiff.Diffs.Select(d => "• " + d));
                AddLog("DRIFT-WARN", string.Format("[{0}] 检测到环境与上次不一致：{1}", baseKey, string.Join(" ; ", gate.BaselineDiff.Diffs)));

                bool acceptNew = await modal.ShowConfirmAsync(
                    "检测到环境与上次不一致（" + targetLabel + "）",
                    "Claude 会识别账号的历史登录环境，检测到本次与上次锁定的基线存在差异：\n\n" +
                    diffLines +
                    "\n\n建议取消启动并在「节点」页切回原固定节点；如你确实已更换新的固定节点，可选择更新基线并继续。",
                    "更新基线并继续",
                    "取消（去切回原节点）",
                    true);

                if (!acceptNew)
                {
                    AddLog("BLOCK", "用户因环境基线变动主动取消启动");
                    toast.Show("已取消启动，建议在「节点」页切回原节点", "warn");
                    return false;
                }

                AuditEngine.SaveBaselineForSlot(baseKey, gate.BaselineDiff.Current);
                var updatedChk = AuditEngine.BuildBaselineCheckResult(baseKey, AuditEngine.CompareWithBaseline(baseKey, new AuditSnapshot
                {
                    ExitIp = gate.BaselineDiff.Current.ExitIp,
                    ExitCountry = gate.BaselineDiff.Current.Country,
                    ExitCity = gate.BaselineDiff.Current.City,
                    ExitAsn = gate.BaselineDiff.Current.Asn,
                    CfColo = gate.BaselineDiff.Current.CfColo,
                    DnsGeo = gate.BaselineDiff.Current.DnsCountry
                }));
                checkResults["baseline"] = updatedChk;
                UpdateAuditRowUI(updatedChk);
                RefreshAccountsPage();
                AddLog("BASELINE", string.Format("用户确认更新 [{0}] 黄金基线 -> {1} ({2}, {3})",
                    baseKey, gate.BaselineDiff.Current.ExitIp, gate.BaselineDiff.Current.City, gate.BaselineDiff.Current.Asn));
            }

            AddLog("PRE-GATE", string.Format("实时安检 {0}/{0} 项通过 ({1}ms) · {2}", gate.Checks.Count, gate.ElapsedMs, gate.ExitSummary));
            return true;
        }

        private async void OnLaunchClaudeClick()
        {
            if (isLaunching) return;
            isLaunching = true;
            try
            {
                string slot = AccountManager.GetActiveSlot(AccountPlatform.ClaudeDesktop);
                if (!await RunLivePreLaunchGateAsync("Claude 桌面端（槽位 " + slot + "）", "claude:" + slot)) return;
                string err = null;
                try
                {
                    await Task.Run(() => AccountManager.LaunchClaudeDesktopSafe());
                    AddLog("LAUNCH", "实时安检与基线比对通过 · 已去权启动 Claude 桌面端");
                    toast.Show("实时安检与基线比对通过 · 已安全启动 Claude 桌面端", "ok");
                    RefreshAccountsPage();
                }
                catch (Exception ex) { err = ex.Message; }
                if (err != null) await modal.ShowAlertAsync("启动失败", err);
            }
            finally { isLaunching = false; }
        }

        private async void OnLaunchChromeClick()
        {
            if (isLaunching) return;
            isLaunching = true;
            try
            {
                string slot = AccountManager.GetActiveSlot(AccountPlatform.WebAllAi);
                if (!await RunLivePreLaunchGateAsync("Claude 网页版（槽位 " + slot + "）", "web:" + slot)) return;
                string err = null;
                try
                {
                    await Task.Run(() => AccountManager.LaunchUsChrome(slot, "https://claude.ai"));
                    AddLog("LAUNCH", "实时安检与基线比对通过 · 已启动 Claude 网页版");
                    toast.Show("实时安检与基线比对通过 · 已安全启动 Claude 网页版", "ok");
                    RefreshAccountsPage();
                }
                catch (Exception ex) { err = ex.Message; }
                if (err != null) await modal.ShowAlertAsync("启动失败", err);
            }
            finally { isLaunching = false; }
        }

        private async void OnLaunchCliClick()
        {
            if (isLaunching) return;
            isLaunching = true;
            try
            {
                string slot = AccountManager.GetActiveSlot(AccountPlatform.ClaudeCode);
                if (!await RunLivePreLaunchGateAsync("Claude Code（槽位 " + slot + "）", "claudecode:" + slot)) return;
                string err = null;
                try
                {
                    await Task.Run(() => AccountManager.LaunchUsClaudeCliTerminal());
                    AddLog("LAUNCH", "实时安检与基线比对通过 · 已打开 Claude Code 美区终端");
                    toast.Show("实时安检与基线比对通过 · 已安全打开 Claude Code 终端", "ok");
                    RefreshAccountsPage();
                }
                catch (Exception ex) { err = ex.Message; }
                if (err != null) await modal.ShowAlertAsync("打开失败", err);
            }
            finally { isLaunching = false; }
        }

        private async Task OnFixEnvAsync()
        {
            toast.Show("正在修复系统时区、区域与防泄露策略...", "info");
            var res = await SystemEnvironmentManager.EnableUsAiTakeoverAsync(false, chkSyncCliEnv.IsChecked == true);
            AddLog("FIX", res.Item2.Replace("\r\n", " | "));
            await RunAuditAsync();
            toast.Show("系统环境一键修复完成", "ok");
        }

        private async Task OnExportReportClickAsync()
        {
            string err = null;
            try
            {
                string p = AuditEngine.ExportDiagnosticsReport(currentSnap, checkResults);
                AddLog("EXPORT", "导出诊断报告: " + p);
                toast.Show("诊断报告已导出到日志目录", "ok");
                using (Process.Start(SecurityHelpers.ExplorerExe, "/select,\"" + p + "\"")) { }
            }
            catch (Exception ex) { err = ex.Message; }
            if (err != null) await modal.ShowAlertAsync("导出失败", err);
        }

        private async Task OnSwitchSlotClickAsync(AccountPlatform platform, string slot)
        {
            if (isLaunching) return;
            isLaunching = true;
            try
            {
                string cur = AccountManager.GetActiveSlot(platform);
                string pName = platform == AccountPlatform.ClaudeDesktop ? "Claude 桌面端" : "Claude Code";

                if (cur != slot)
                {
                    string msg = string.Format("将自动归档 {0} 当前槽位 {1}，切换到槽位 {2}，并执行实时安检后安全启动。", pName, cur, slot);
                    if (!await modal.ShowConfirmAsync("账号切换 · " + pName, msg, "继续并安检启动", "取消")) return;
                }

                string baseKey = AccountManager.PlatformKey(platform) + ":" + slot;
                if (!await RunLivePreLaunchGateAsync(pName + "（槽位 " + slot + "）", baseKey)) return;

                string err = null;
                try
                {
                    await Task.Run(() =>
                    {
                        if (cur != slot)
                            AccountManager.SwitchToSlot(platform, slot);
                        if (platform == AccountPlatform.ClaudeDesktop)
                            AccountManager.LaunchClaudeDesktopSafe();
                        else
                            AccountManager.LaunchUsClaudeCliTerminal();
                    });
                    RefreshAccountsPage();
                    AddLog("ACCOUNT", string.Format("[{0}] 槽位 {1} 通过 8 项实时安检并安全启动", pName, slot));
                    toast.Show(string.Format("实时安检全部通过 · {0}（槽位 {1}）已以零代理特征启动", pName, slot), "ok");
                }
                catch (Exception ex) { err = ex.Message; }
                if (err != null) await modal.ShowAlertAsync("启动失败", err);
            }
            finally { isLaunching = false; }
        }

        private async Task OnRenameSlotAsync(AccountPlatform platform, string slot, string oldLabel)
        {
            string newName = await modal.ShowInputAsync("修改槽位 " + slot + " 备注", "为这个独立账号槽位起一个易识别的名字", oldLabel, "保存");
            if (!string.IsNullOrWhiteSpace(newName))
            {
                AccountManager.SetSlotLabel(platform, slot, newName);
                RefreshAccountsPage();
                toast.Show("备注已更新为 " + newName.Trim(), "ok");
            }
        }

        // Custom WPF Tray Popup Menu (ZERO native WinForms ContextMenuStrip! Self-contained EXE icon!)
        private void SetupTray()
        {
            System.Drawing.Icon ico = System.Drawing.SystemIcons.Shield;
            try
            {
                var exeIco = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
                if (exeIco != null) ico = exeIco;
            }
            catch { }

            trayIcon = new WinForms.NotifyIcon
            {
                Icon = ico,
                Text = "Claude Guard · AI 纯净美区环境",
                Visible = true
            };
            trayIcon.MouseUp += (s, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left)
                    this.Dispatcher.Invoke(RestoreFromTray);
                else if (e.Button == WinForms.MouseButtons.Right)
                    this.Dispatcher.Invoke(ShowCustomTrayMenu);
            };
        }

        private void ShutdownCleanly()
        {
            allowRealExit = true;
            try { if (clockTimer != null) clockTimer.Stop(); } catch { }
            try { if (killSwitchTimer != null) killSwitchTimer.Stop(); } catch { }
            try { if (scoreAnimTimer != null) scoreAnimTimer.Stop(); } catch { }
            CoreManager.StopBuiltInVpn();
            // Clean up dangling local proxy env vars if we set them so CLI tools don't break after exit (fixes X2)
            try
            {
                string hp = Environment.GetEnvironmentVariable("HTTP_PROXY", EnvironmentVariableTarget.User);
                if (!string.IsNullOrEmpty(hp) && hp.IndexOf("127.0.0.1:" + CoreManager.MixedPort, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Environment.SetEnvironmentVariable("HTTP_PROXY", null, EnvironmentVariableTarget.User);
                    Environment.SetEnvironmentVariable("HTTPS_PROXY", null, EnvironmentVariableTarget.User);
                }
            }
            catch { }
            if (trayIcon != null)
            {
                try { trayIcon.Visible = false; trayIcon.Dispose(); } catch { }
                trayIcon = null;
            }
            Application.Current.Shutdown();
        }

        private void ShowCustomTrayMenu()
        {
            try { if (activeTrayMenu != null) activeTrayMenu.Close(); } catch { }
            var items = new List<AppleTrayMenuWindow.MenuItemDef>
            {
                new AppleTrayMenuWindow.MenuItemDef { Label = "打开 Claude Guard", IconPath = Icons.Dashboard, OnClick = RestoreFromTray },
                new AppleTrayMenuWindow.MenuItemDef { IsSeparator = true },
                new AppleTrayMenuWindow.MenuItemDef { Label = "安全启动 Claude 桌面", IconPath = Icons.Rocket, OnClick = OnLaunchClaudeClick },
                new AppleTrayMenuWindow.MenuItemDef { Label = "打开 Claude 网页版", IconPath = Icons.Globe, OnClick = OnLaunchChromeClick },
                new AppleTrayMenuWindow.MenuItemDef { Label = "打开 Claude Code 终端", IconPath = Icons.Terminal, OnClick = OnLaunchCliClick },
                new AppleTrayMenuWindow.MenuItemDef { IsSeparator = true },
                new AppleTrayMenuWindow.MenuItemDef
                {
                    Label = "彻底退出（关闭内置 VPN）",
                    IconPath = Icons.XIcon,
                    IsDanger = true,
                    OnClick = ShutdownCleanly
                }
            };
            activeTrayMenu = new AppleTrayMenuWindow(items);
            activeTrayMenu.Show();
            activeTrayMenu.Activate();
        }

        private void RestoreFromTray()
        {
            this.Show();
            if (this.WindowState == WindowState.Minimized) this.WindowState = WindowState.Normal;
            this.Activate();
            Motion.FadeSlideIn(pageHost, 8, 180);
        }

        private void MainWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!allowRealExit && chkKillSwitch != null && chkKillSwitch.IsChecked == true)
            {
                e.Cancel = true;
                this.Hide();
            }
            else
            {
                ShutdownCleanly();
            }
        }

        private string GetLogText()
        {
            lock (logLines) { return string.Join(Environment.NewLine, logLines.ToArray()); }
        }

        private void AddLog(string tag, string msg)
        {
            AuditEngine.AppendPersistentLog(tag, msg);
            string line = string.Format("[{0}] [{1,-9}] {2}", DateTime.Now.ToString("HH:mm:ss"), tag, msg);
            lock (logLines)
            {
                logLines.Enqueue(line);
                while (logLines.Count > MaxLogLines) logLines.Dequeue();
            }
            if (txtLogBox != null)
            {
                this.Dispatcher.BeginInvoke((Action)(() =>
                {
                    txtLogBox.Text = GetLogText();
                    txtLogBox.ScrollToEnd();
                }));
            }
        }

        private TextBlock MakeAppleSectionTitle(string text, double top = 0)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushOf("#6E6E73"),
                Margin = new Thickness(4, top, 0, 10)
            };
        }

        private Button MakeDirLinkBtn(string label, string dir)
        {
            var b = new Button
            {
                Style = (Style)FindResource("SecondaryButton"),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 8, 6),
                FontSize = 11.5,
                Content = label
            };
            b.Click += (s, e) => { try { using (Process.Start(SecurityHelpers.ExplorerExe, dir)) { } } catch { } };
            return b;
        }

        private static string FormatDelay(int ms)
        {
            if (ms < 0) return "超时";
            if (ms == 0) return "--";
            return ms + " ms";
        }

        private static Brush DelayBrush(int ms)
        {
            if (ms < 0) return BrushOf("#FF3B30");
            if (ms == 0) return BrushOf("#AEAEB2");
            if (ms < 260) return BrushOf("#1B8A3D");
            if (ms < 600) return BrushOf("#B86B00");
            return BrushOf("#FF3B30");
        }

        private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache =
            new ConcurrentDictionary<string, SolidColorBrush>(StringComparer.OrdinalIgnoreCase);

        private static SolidColorBrush BrushOf(string hex)
        {
            return BrushCache.GetOrAdd(hex, h =>
            {
                var b = (SolidColorBrush)(new BrushConverter().ConvertFromString(h));
                b.Freeze();
                return b;
            });
        }
    }
}
