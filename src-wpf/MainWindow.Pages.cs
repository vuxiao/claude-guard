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
    public partial class MainWindow
    {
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

            // 1. Bespoke Silky Light-Wave Hero Card (2-row fluid responsive layout)
            var heroGrid = new Grid();
            heroGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            heroGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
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
            scoreArcRotate = new RotateTransform(0, 46, 46);
            scoreArcPath = new System.Windows.Shapes.Path
            {
                Stroke = BrushOf("#34C759"),
                StrokeThickness = 6.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 92,
                Height = 92,
                RenderTransform = scoreArcRotate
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
                FontSize = 21,
                FontWeight = FontWeights.Bold,
                Foreground = BrushOf("#1D1D1F"),
                TextWrapping = TextWrapping.Wrap
            };
            txtHeroMeta = new TextBlock
            {
                Text = "正在检测美区网络与安全环境...",
                FontSize = 12.5,
                Foreground = BrushOf("#636369"),
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            heroInfo.Children.Add(txtHeroLocation);
            heroInfo.Children.Add(txtHeroMeta);
            Grid.SetRow(heroInfo, 0);
            Grid.SetColumn(heroInfo, 1);
            heroGrid.Children.Add(heroInfo);

            heroActionsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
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
                MinWidth = 136,
                Content = "开启美区环境"
            };
            btnVpnToggle.Click += async (s, e) => await OnVpnToggleClickAsync();

            heroActionsPanel.Children.Add(btnDashRefresh);
            heroActionsPanel.Children.Add(btnVpnToggle);
            Grid.SetRow(heroActionsPanel, 0);
            Grid.SetColumn(heroActionsPanel, 2);
            heroGrid.Children.Add(heroActionsPanel);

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

            // 2. Clean Quick Launch Section (Claude-focused 3 tiles with live process status)
            stack.Children.Add(MakeAppleSectionTitle("快速启动"));
            launchGrid = new UniformGrid { Columns = 3, Margin = new Thickness(-7, 0, -7, 22) };
            launchGrid.Children.Add(MakeAppLaunchTile("Claude 桌面端", "安检启动 · 零代理透传", Icons.Rocket,   "#E07A57", out txtLaunchDesktopSub, () => OnLaunchClaudeClick()));
            launchGrid.Children.Add(MakeAppLaunchTile("Claude 网页版", "独立美区隔离浏览器",   Icons.Globe,    "#007AFF", out txtLaunchWebSub,     () => OnLaunchChromeClick()));
            launchGrid.Children.Add(MakeAppLaunchTile("Claude Code",   "美区隔离终端",         Icons.Terminal, "#2C2C2E", out txtLaunchCliSub,     () => OnLaunchCliClick()));
            stack.Children.Add(launchGrid);

            // 4. Unified Responsive Status Strip (3 cols wide -> 1 col narrow, zero clipping!)
            stack.Children.Add(MakeAppleSectionTitle("实时状态"));
            summaryBarGrid = new UniformGrid { Columns = 3 };
            var col1 = MakeSummaryCell("DNS 与出口", out txtSumNode, out txtSumNodeSub, null);
            var col2 = MakeSummaryCell("美西本地时间", out txtSumClock, out txtSumClockSub, null);
            var col3 = MakeSummaryCell("环境审计", out txtSumAudit, out txtSumAuditSub, () => { navAudit.IsChecked = true; });
            summaryBarGrid.Children.Add(col1);
            summaryBarGrid.Children.Add(col2);
            summaryBarGrid.Children.Add(col3);

            stack.Children.Add(MakeAppleCard(summaryBarGrid, new Thickness(12, 16, 12, 16), 16));
            return WrapPageContainer(stack);
        }

        private Border MakeAppLaunchTile(string title, string sub, string iconData, string badgeHex, out TextBlock subBlock, Action onClick)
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
            subBlock = new TextBlock
            {
                Text = sub,
                FontSize = 11.5,
                Foreground = BrushOf("#8E8E93"),
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            sp.Children.Add(subBlock);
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
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushOf("#1D1D1F"),
                Margin = new Thickness(0, 6, 0, 3),
                TextWrapping = TextWrapping.Wrap
            };
            subTxt = new TextBlock
            {
                Text = "等待检测",
                FontSize = 11.5,
                Foreground = BrushOf("#6E6E73"),
                TextWrapping = TextWrapping.Wrap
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
                Text = "支持 Clash YAML、Base64 与节点分享链接，自动融合 AI 与防泄露规则",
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
                Text = "左栏填名称（可选），右栏粘贴订阅或节点链接",
                FontSize = 11.5,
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

            stack.Children.Add(MakeAppleSectionTitle("分流规则与自定义"));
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
            txtNodesStatus = new TextBlock { Text = "点击节点立即切换并重置旧连接", FontSize = 12.5, Foreground = BrushOf("#6E6E73"), Margin = new Thickness(0, 4, 0, 0) };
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
                if (cachedGroups != null && cachedGroups.Count > 0)
                    liveActiveNodeName = cachedGroups[0].CurrentNode ?? "";
                RenderClashNodes();
                txtNodesStatus.Text = string.Format("共 {0} 个策略组 · 当前主力：{1} · 点击卡片秒切",
                    cachedGroups.Count, string.IsNullOrEmpty(liveActiveNodeName) ? "--" : liveActiveNodeName);
            }
            catch (Exception ex) { txtNodesStatus.Text = "等待内核就绪：" + ex.Message; }
        }

        private void RenderClashNodes()
        {
            nodesContainer.Children.Clear();
            nodeGrids.Clear();
            nodeDelayLabels.Clear();
            if (cachedGroups == null || cachedGroups.Count == 0) return;

            // Default to first priority group (Claude / AI Main) so we render ~30 cards instead of 1,600!
            if (string.IsNullOrEmpty(selectedNodeGroup) || !cachedGroups.Any(x => x.GroupName == selectedNodeGroup))
                selectedNodeGroup = cachedGroups[0].GroupName;

            // Sleek Group Filter Pill Bar
            var pillBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            foreach (var g in cachedGroups)
            {
                string gName = g.GroupName;
                bool active = (gName == selectedNodeGroup);
                var pill = new Button
                {
                    Style = (Style)FindResource(active ? "PrimaryButton" : "SecondaryButton"),
                    Content = gName.Trim(),
                    Padding = new Thickness(13, 6, 13, 6),
                    Margin = new Thickness(0, 0, 8, 8),
                    FontSize = 12
                };
                pill.Click += (s, e) =>
                {
                    if (selectedNodeGroup == gName) return;
                    selectedNodeGroup = gName;
                    RenderClashNodes();
                    Motion.FadeSlideIn(nodesContainer, 6, 140);
                };
                pillBar.Children.Add(pill);
            }
            nodesContainer.Children.Add(pillBar);

            var visibleGroups = cachedGroups.Where(x => x.GroupName == selectedNodeGroup).ToList();
            foreach (var g in visibleGroups)
            {
                var gRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 2, 0, 10) };
                gRow.Children.Add(new TextBlock { Text = g.GroupName.Trim(), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = BrushOf("#1D1D1F") });
                gRow.Children.Add(new TextBlock { Text = "· 当前：" + g.CurrentNode + "（共 " + g.Nodes.Count + " 个节点）", FontSize = 12, Foreground = BrushOf("#007AFF"), Margin = new Thickness(8, 1, 0, 0) });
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

            txtAuditMeta = new TextBlock { Text = string.Format("{0} 项并行检测，覆盖出口、DNS、风控头与本地环境", allChecks.Count), FontSize = 12.5, Foreground = BrushOf("#6E6E73"), Margin = new Thickness(0, 4, 12, 0), TextWrapping = TextWrapping.Wrap };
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
            stack.Children.Add(MakeAppleSectionTitle("网络与风控"));
            stack.Children.Add(BuildGroupedAuditCard(allChecks.Where(c => netKeys.Contains(c.Key)).ToList()));

            stack.Children.Add(MakeAppleSectionTitle("本地环境与客户端", 20));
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
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var titleTxt = new TextBlock { Text = chk.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = BrushOf("#1D1D1F"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(titleTxt, 0); g.Children.Add(titleTxt);

                var detailTxt = new TextBlock
                {
                    Text = "正在检测...",
                    FontSize = 12.2,
                    Foreground = BrushOf("#6E6E73"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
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
            tStack.Children.Add(new TextBlock { Text = "账号与日志", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = BrushOf("#1D1D1F") });
            txtAccountSub = new TextBlock
            {
                Text = "A–D 独立账号隔离切换，自动归档并保留配置",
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

            stack.Children.Add(MakeAppleSectionTitle("实时流量监控"));
            var trafficStack = new StackPanel();
            var trafficHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            txtTrafficSummary = new TextBlock
            {
                Text = "等待活跃连接 · 自动记录到 claude-traffic.log",
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = BrushOf("#1B8A3D"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            var trafficBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnOpenTrafficLog = new Button
            {
                Style = (Style)FindResource("SecondaryButton"),
                Padding = new Thickness(11, 5, 11, 5),
                Margin = new Thickness(8, 0, 6, 0),
                FontSize = 11.5,
                Content = "打开流量日志"
            };
            btnOpenTrafficLog.Click += (s, e) =>
            {
                try
                {
                    if (File.Exists(AuditEngine.ClaudeTrafficLogPath))
                        using (Process.Start(SecurityHelpers.ExplorerExe, "/select,\"" + AuditEngine.ClaudeTrafficLogPath + "\"")) { }
                    else
                        using (Process.Start(SecurityHelpers.ExplorerExe, AuditEngine.LogDir)) { }
                }
                catch { }
            };
            var btnClearTraffic = new Button
            {
                Style = (Style)FindResource("SecondaryButton"),
                Padding = new Thickness(11, 5, 11, 5),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 11.5,
                Content = "清空"
            };
            btnClearTraffic.Click += (s, e) =>
            {
                recentTrafficHistory.Clear();
                loggedTrafficConnIds.Clear();
                if (txtLiveTrafficBox != null) txtLiveTrafficBox.Text = "暂无连接记录（打开 Claude 后实时显示）";
                try { if (File.Exists(AuditEngine.ClaudeTrafficLogPath)) File.WriteAllText(AuditEngine.ClaudeTrafficLogPath, "", new UTF8Encoding(false)); } catch { }
                toast.Show("已清空流量监控记录", "info");
            };
            var btnResetConns = new Button
            {
                Style = (Style)FindResource("SecondaryButton"),
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 11.5,
                Content = "重置连接"
            };
            btnResetConns.Click += async (s, e) =>
            {
                bool ok = await ClashController.CloseAllConnectionsAsync();
                toast.Show(ok ? "已重置全部活跃连接" : "内核未在线，无法重置连接", ok ? "ok" : "warn");
            };
            trafficBtns.Children.Add(btnOpenTrafficLog);
            trafficBtns.Children.Add(btnClearTraffic);
            trafficBtns.Children.Add(btnResetConns);
            DockPanel.SetDock(trafficBtns, Dock.Right);
            trafficHeader.Children.Add(trafficBtns);
            trafficHeader.Children.Add(txtTrafficSummary);
            trafficStack.Children.Add(trafficHeader);

            txtLiveTrafficBox = new TextBox
            {
                IsReadOnly = true,
                Height = 135,
                Background = BrushOf("#F5F5F7"),
                Foreground = BrushOf("#1D1D1F"),
                BorderBrush = BrushOf("#EAECEF"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Text = "暂无连接记录（打开 Claude 后自动记录）"
            };
            trafficStack.Children.Add(txtLiveTrafficBox);
            var trafficCard = MakeAppleCard(trafficStack, new Thickness(18, 16, 18, 16), 16);
            trafficCard.Margin = new Thickness(0, 0, 0, 22);
            stack.Children.Add(trafficCard);

            stack.Children.Add(MakeAppleSectionTitle("运行日志"));
            var logStack = new StackPanel();
            var toolRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            toolRow.Children.Add(MakeDirLinkBtn("应用目录", CoreManager.AppRoot));
            toolRow.Children.Add(MakeDirLinkBtn("浏览器目录", AccountManager.GetWebBaseDir()));
            toolRow.Children.Add(MakeDirLinkBtn("日志目录", AuditEngine.LogDir));
            var btnCopy = new Button { Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 6), FontSize = 11.5, Content = "复制日志" };
            btnCopy.Click += (s, e) => { try { Clipboard.SetText(GetLogText()); toast.Show("运行日志已复制到剪贴板", "ok"); } catch { } };
            toolRow.Children.Add(btnCopy);
            var btnClearLog = new Button { Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 6), FontSize = 11.5, Content = "清空日志" };
            btnClearLog.Click += (s, e) =>
            {
                lock (logLines) { logLines.Clear(); }
                if (txtLogBox != null) txtLogBox.Text = "";
                try { if (File.Exists(AuditEngine.StudioLogPath)) File.WriteAllText(AuditEngine.StudioLogPath, "", new UTF8Encoding(false)); } catch { }
                toast.Show("已清空运行日志", "info");
            };
            toolRow.Children.Add(btnClearLog);
            logStack.Children.Add(toolRow);

            txtLogBox = new TextBox
            {
                IsReadOnly = true,
                Height = 155,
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
                    txtAccountSub.Text = "桌面端 A–D 登录快照切换，保留 MCP 与配置";
                else if (currentAccountPlatform == AccountPlatform.WebAllAi)
                    txtAccountSub.Text = "A–D 独立美区隔离浏览器，防 Cookie 关联";
                else
                    txtAccountSub.Text = "Claude Code 凭据切换，保留 skills 与项目配置";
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
                var bLine = AuditEngine.GetBaselineForSlot(AccountManager.PlatformKey(capturedPlat) + ":" + capturedSlot)
                            ?? AuditEngine.GetBaselineForSlot(capturedSlot);
                if (bLine != null && !string.IsNullOrEmpty(bLine.ExitIp))
                {
                    nStack.Children.Add(new TextBlock
                    {
                        Text = string.Format("基线：{0} · {1}", bLine.ExitIp, bLine.City),
                        FontSize = 11,
                        FontFamily = new FontFamily("Consolas"),
                        Foreground = BrushOf("#007AFF"),
                        Margin = new Thickness(0, 3, 0, 0),
                        TextWrapping = TextWrapping.Wrap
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
            if (heroActionsPanel != null)
            {
                if (w >= 680)
                {
                    Grid.SetRow(heroActionsPanel, 0);
                    Grid.SetColumn(heroActionsPanel, 2);
                    heroActionsPanel.Margin = new Thickness(16, 0, 0, 0);
                }
                else
                {
                    Grid.SetRow(heroActionsPanel, 1);
                    Grid.SetColumn(heroActionsPanel, 1);
                    heroActionsPanel.Margin = new Thickness(0, 14, 0, 0);
                }
            }
            if (summaryBarGrid != null) summaryBarGrid.Columns = w >= 660 ? 3 : 1;
            if (launchGrid != null)     launchGrid.Columns     = w >= 700 ? 3 : 1;
            if (subsGrid != null)       subsGrid.Columns       = w >= 640 ? 2 : 1;
            if (accountGrid != null)    accountGrid.Columns    = w >= 640 ? 2 : 1;
            foreach (var ng in nodeGrids) ng.Columns = w >= 780 ? 3 : (w >= 500 ? 2 : 1);
        }

    }
}
