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
    public partial class MainWindow : Window
    {
        // Responsive grids
        private UniformGrid launchGrid;
        private UniformGrid subsGrid;
        private UniformGrid accountGrid;
        private UniformGrid summaryBarGrid;
        private StackPanel heroActionsPanel;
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
        private RotateTransform scoreArcRotate;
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
        private TextBlock txtLaunchDesktopSub;
        private TextBlock txtLaunchWebSub;
        private TextBlock txtLaunchCliSub;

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
        private string selectedNodeGroup = null;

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

        // Logs & Live Claude Traffic monitor
        private TextBox txtLogBox;
        private TextBlock txtTrafficSummary;
        private TextBox txtLiveTrafficBox;
        private readonly HashSet<string> loggedTrafficConnIds = new HashSet<string>();
        private readonly Queue<string> loggedTrafficConnOrder = new Queue<string>();
        private readonly LinkedList<string> recentTrafficHistory = new LinkedList<string>();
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
        private VpnRuntimeMode lastObservedMode = VpnRuntimeMode.Disconnected;
        private bool lastObservedTunnelUp = false;
        private DateTime lastSentinelKillUtc = DateTime.MinValue;
        private int accountRefreshGen = 0;
        private bool allowRealExit = false;
        private bool killSwitchTriggered = false;
        private bool tunnelEverArmed = false;
        private int livePingMs = 0;
        private int liveClaudeConns = 0;
        private string liveActiveNodeName = "";
        private DateTime lastLiveSyncUtc = DateTime.MinValue;
        private DateTime lastLocalAuditUtc = DateTime.MinValue;
        private DateTime lastNetHeartbeatUtc = DateTime.MinValue;
        private bool netHeartbeatBusy = false;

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
                // Always start each session with a clean, current-session-only log & traffic view (history stays in data\logs)
                AddLog("INFO", "Claude Guard 已启动");

                // Subscribe to 0ms kernel unexpected-exit event (instant kill-switch without waiting for 5s timer!)
                CoreManager.OnCoreUnexpectedExit += killed =>
                {
                    this.Dispatcher.BeginInvoke((Action)(() =>
                    {
                        killSwitchTriggered = true;
                        string msg = string.Format("内置内核意外退出！已 0ms 瞬杀 {0} 个 Claude 进程（WFP 防火墙硬锁已阻断全部公网直连）", killed);
                        AddLog("0MS-KILL", msg);
                        toast.Show(msg, "fail", 7000);
                        UpdateVpnButtonUI(false);
                    }));
                };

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

                await Task.Run(() =>
                {
                    AccountManager.RecoverPendingSwitchBackups();
                    SubscriptionManager.EnsureInitialized();
                });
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

                // Crash-recovery check: warn if previous session crashed while PC was in takeover mode
                string preTakeoverFile = System.IO.Path.Combine(CoreManager.AppRoot, "data", "pre-takeover-state.json");
                if (File.Exists(preTakeoverFile) && CoreManager.GetCurrentMode() == VpnRuntimeMode.Disconnected)
                {
                    AddLog("RECOVERY", "检测到上次异常退出时系统处于美区接管状态，可点击「一键开启」恢复或「一键还原」恢复原系统设置");
                    toast.Show("检测到上次异常退出，可一键重连或一键还原原系统环境", "warn", 6000);
                }

                // Parallel startup: routing mode + 18-point audit + node list all run concurrently!
                lastObservedMode = CoreManager.GetCurrentMode();
                string initReason;
                lastObservedTunnelUp = AuditEngine.QuickCheckProxyAndTun(out initReason);
                var tMode = ClashController.GetRoutingModeAsync();
                var tAudit = RunAuditAsync();
                var tNodes = LoadClashNodesAsync();
                currentRoutingMode = await tMode;
                UpdateRoutingModeButtonsUI();
                await Task.WhenAll(tAudit, tNodes);
                lastNetHeartbeatUtc = DateTime.UtcNow;
                TriggerLiveNetworkHeartbeatAsync();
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
                IsChecked = AccountManager.GetKillSwitchEnabled(),
                Content = new TextBlock { Text = "断网急停", FontSize = 11.5, Foreground = BrushOf("#3A3A3C") }
            };
            chkKillSwitch.Checked += (s, e) => { AccountManager.SetKillSwitchEnabled(true); killSwitchTriggered = false; toast.Show("断网急停守护已开启（隧道建立后自动武装）", "ok"); };
            chkKillSwitch.Unchecked += (s, e) => { AccountManager.SetKillSwitchEnabled(false); killSwitchTriggered = false; toast.Show("断网急停守护已暂停", "warn"); };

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
                Focusable = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = inner
            };
        }

        private Border MakeAppleCard(UIElement child, Thickness? padding = null, double radius = 16)
        {
            // No DropShadowEffect on text-containing container -> preserves razor-sharp ClearType & zero GPU offscreen passes
            return new Border
            {
                Background = BrushOf("#FFFFFF"),
                BorderBrush = BrushOf("#E5E7EB"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(radius),
                Padding = padding ?? new Thickness(22, 18, 22, 18),
                Child = child
            };
        }

    }
}
