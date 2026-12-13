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
        private double ringTargetScore = 0;
        private Color ringCurrentColor = Color.FromRgb(0, 122, 255);
        private Color ringTargetColor = Color.FromRgb(0, 122, 255);

        private void EnsureScoreRingLoopRunning()
        {
            if (scoreAnimTimer != null) return;
            scoreAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            scoreAnimTimer.Tick += (s, e) =>
            {
                // Smooth exponential ease-out (Apple spring feel) for BOTH score arc AND stroke color
                double diff = ringTargetScore - currentDisplayedScore;
                currentDisplayedScore += diff * 0.16;

                byte r = (byte)Math.Round(ringCurrentColor.R + (ringTargetColor.R - ringCurrentColor.R) * 0.14);
                byte g = (byte)Math.Round(ringCurrentColor.G + (ringTargetColor.G - ringCurrentColor.G) * 0.14);
                byte b = (byte)Math.Round(ringCurrentColor.B + (ringTargetColor.B - ringCurrentColor.B) * 0.14);
                ringCurrentColor = Color.FromRgb(r, g, b);

                if (Math.Abs(diff) < 0.25 &&
                    Math.Abs(ringTargetColor.R - ringCurrentColor.R) <= 1 &&
                    Math.Abs(ringTargetColor.G - ringCurrentColor.G) <= 1 &&
                    Math.Abs(ringTargetColor.B - ringCurrentColor.B) <= 1)
                {
                    currentDisplayedScore = ringTargetScore;
                    ringCurrentColor = ringTargetColor;
                    if (!isChecking && scoreAnimTimer != null)
                    {
                        scoreAnimTimer.Stop();
                        scoreAnimTimer = null;
                    }
                }

                if (scoreArcPath != null)
                {
                    var br = new SolidColorBrush(ringCurrentColor);
                    br.Freeze();
                    scoreArcPath.Stroke = br;
                    double angle = Math.Max(4.0, Math.Min(100.0, currentDisplayedScore)) / 100.0 * 359.5;
                    scoreArcPath.Data = BuildArcGeometry(46, 46, 42, angle);
                }
                if (txtScoreNum != null)
                {
                    txtScoreNum.Text = ((int)Math.Round(Math.Max(0, currentDisplayedScore))).ToString();
                }
            };
            scoreAnimTimer.Start();
        }

        // ==================== SMOOTH AUDIT & UNIFIED LIQUID SCORE RING ====================
        private async Task RunAuditAsync()
        {
            if (isChecking) return;
            isChecking = true;
            if (btnAuditRefresh != null) btnAuditRefresh.IsEnabled = false;
            if (btnDashRefresh != null) btnDashRefresh.IsEnabled = false;

            txtTopStatus.Text = "正在检测 0/18...";
            topStatusDot.Fill = BrushOf("#007AFF");
            Motion.StartBreath(topStatusDot);

            // Start ONE unified continuous ring smoothly from 0 -> live progress -> final score (zero jump!)
            currentDisplayedScore = 0;
            ringTargetScore = 10;
            ringCurrentColor = Color.FromRgb(0, 122, 255);
            ringTargetColor = Color.FromRgb(0, 122, 255);
            if (txtScoreLabel != null) txtScoreLabel.Text = "体检中";
            EnsureScoreRingLoopRunning();

            currentSnap = new AuditSnapshot();
            int doneCount = 0;
            int totalExpected = Math.Max(18, checkResults.Count);
            var sw = Stopwatch.StartNew();

            try
            {
                await AuditEngine.RunAllChecksAsync(currentSnap, res =>
                {
                    int curDone = Interlocked.Increment(ref doneCount);
                    this.Dispatcher.BeginInvoke((Action)(() =>
                    {
                        checkResults[res.Key] = res;
                        UpdateAuditRowUI(res);
                        if (isChecking)
                        {
                            double pct = Math.Min(92.0, (curDone * 92.0) / totalExpected);
                            if (pct > ringTargetScore) ringTargetScore = pct;
                            if (txtTopStatus != null) txtTopStatus.Text = "正在检测 " + curDone + "/" + totalExpected + "...";
                        }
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
            ringTargetScore = Math.Max(0, Math.Min(100, targetScore));
            ringTargetColor = strokeColor;
            EnsureScoreRingLoopRunning();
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
            lastLiveSyncUtc = DateTime.UtcNow;
            int ok = checkResults.Values.Count(c => c.Level == CheckLevel.Ok);
            int warn = checkResults.Values.Count(c => c.Level == CheckLevel.Warn);
            int fail = checkResults.Values.Count(c => c.Level == CheckLevel.Fail);

            int score = Math.Max(0, 100 - fail * 22 - warn * 6);
            Color arcCol = fail > 0
                ? Color.FromRgb(255, 59, 48)
                : (warn > 0 ? Color.FromRgb(255, 149, 0) : Color.FromRgb(52, 199, 89));
            AnimateScoreRing(score, arcCol);

            txtHeroLocation.Text = !string.IsNullOrEmpty(currentSnap.ExitCity)
                ? string.Format("{0}, {1}", currentSnap.ExitCity, currentSnap.ExitCountry)
                : (!string.IsNullOrEmpty(currentSnap.ExitIp) ? currentSnap.ExitIp : "未连接美区 VPN");

            RefreshLiveTelemetryUI(totalMs);
        }

        private void RefreshLiveTelemetryUI(long lastAuditMs = -1)
        {
            if (isChecking || checkResults.Count == 0) return;
            int ok = checkResults.Values.Count(c => c.Level == CheckLevel.Ok);
            int warn = checkResults.Values.Count(c => c.Level == CheckLevel.Warn);
            int fail = checkResults.Values.Count(c => c.Level == CheckLevel.Fail);
            int total = Math.Max(1, checkResults.Count);

            string pingPart = livePingMs > 0 ? (livePingMs + "ms") : "";
            string connPart = liveClaudeConns > 0 ? (liveClaudeConns + " 条连接") : "";
            string syncAge = FormatSyncAge(lastLiveSyncUtc);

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
                var pillParts = new List<string>();
                if (!string.IsNullOrEmpty(currentSnap.ExitCity))
                    pillParts.Add(string.Format("{0}, {1}", currentSnap.ExitCity, currentSnap.ExitCountry));
                else
                    pillParts.Add("美区已保护");
                if (!string.IsNullOrEmpty(pingPart)) pillParts.Add(pingPart);
                if (!string.IsNullOrEmpty(connPart)) pillParts.Add(connPart);
                else pillParts.Add("实时护航");
                txtTopStatus.Text = string.Join(" · ", pillParts.ToArray());
                txtTopStatus.Foreground = BrushOf("#1B8A3D");
            }

            var metaParts = new List<string>();
            metaParts.Add(string.IsNullOrEmpty(currentSnap.ExitIp) ? "--" : currentSnap.ExitIp);
            if (!string.IsNullOrEmpty(currentSnap.CfColo)) metaParts.Add("CF " + currentSnap.CfColo);
            if (!string.IsNullOrEmpty(pingPart)) metaParts.Add("延迟 " + pingPart);
            metaParts.Add(liveClaudeConns > 0 ? ("活跃 " + liveClaudeConns + " 条") : "WFP " + (KernelFirewallGuard.IsKernelLockActiveCached ? "ON" : "OFF"));
            txtHeroMeta.Text = string.Join(" · ", metaParts.ToArray());

            txtSumNode.Text = !string.IsNullOrEmpty(currentSnap.DnsGeo) && currentSnap.DnsGeo.IndexOf("United States", StringComparison.OrdinalIgnoreCase) >= 0
                ? "零泄露 · 美国"
                : (string.IsNullOrEmpty(currentSnap.DnsGeo) ? "检测中" : "需关注");
            string dnsBase = string.IsNullOrEmpty(currentSnap.DnsGeo) ? "--" : currentSnap.DnsGeo;
            txtSumNodeSub.Text = !string.IsNullOrEmpty(pingPart) ? (dnsBase + " · " + pingPart) : dnsBase;

            txtSumAudit.Text = string.Format("{0} / {1} 通过", ok, total);
            txtSumAuditSub.Text = fail > 0
                ? string.Format("{0} 项异常 · 点击查看 →", fail)
                : string.Format("实时守护中 · {0} →", syncAge);

            if (txtAuditMeta != null)
            {
                string extra = lastAuditMs > 0 ? string.Format("（全量 {0:F1}s）", lastAuditMs / 1000.0) : "";
                txtAuditMeta.Text = string.Format("实时守护中 · {0}{1} · 通过 {2} · 提示 {3} · 异常 {4}", syncAge, extra, ok, warn, fail);
            }
        }

        private static string FormatSyncAge(DateTime utc)
        {
            if (utc == DateTime.MinValue) return "等待同步";
            int sec = (int)Math.Max(0, (DateTime.UtcNow - utc).TotalSeconds);
            if (sec <= 2) return "刚刚同步";
            if (sec < 60) return sec + " 秒前同步";
            return (sec / 60) + " 分钟前同步";
        }

        private void UpdateQuickLaunchLiveBadges(AccountManager.LiveAppStates st, int claudeConns)
        {
            if (st == null) return;
            if (txtLaunchDesktopSub != null)
            {
                if (st.DesktopRunning)
                {
                    txtLaunchDesktopSub.Text = claudeConns > 0
                        ? string.Format("● 运行中 · {0} 条美区连接", claudeConns)
                        : "● 运行中 · L3 透明护航";
                    txtLaunchDesktopSub.Foreground = BrushOf("#1B8A3D");
                }
                else
                {
                    txtLaunchDesktopSub.Text = "未运行 · 安检启动";
                    txtLaunchDesktopSub.Foreground = BrushOf("#8E8E93");
                }
            }
            if (txtLaunchWebSub != null)
            {
                if (st.WebRunning)
                {
                    txtLaunchWebSub.Text = "● 隔离浏览器运行中";
                    txtLaunchWebSub.Foreground = BrushOf("#007AFF");
                }
                else
                {
                    txtLaunchWebSub.Text = "未运行 · 独立美区浏览器";
                    txtLaunchWebSub.Foreground = BrushOf("#8E8E93");
                }
            }
            if (txtLaunchCliSub != null)
            {
                if (st.CliRunning)
                {
                    txtLaunchCliSub.Text = string.Format("● 终端运行中 ({0})", Math.Max(1, st.CliProcessCount));
                    txtLaunchCliSub.Foreground = BrushOf("#1B8A3D");
                }
                else
                {
                    txtLaunchCliSub.Text = "未运行 · 美区隔离终端";
                    txtLaunchCliSub.Foreground = BrushOf("#8E8E93");
                }
            }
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
        private void ApplyVpnButtonUI(VpnRuntimeMode mode, WholePcStatus pc)
        {
            if (btnVpnToggle == null) return;
            btnVpnToggle.IsEnabled = true;
            if (mode == VpnRuntimeMode.BuiltInCore)
            {
                btnVpnToggle.Style = (Style)FindResource("ConnectedButton");
                btnVpnToggle.Content = (pc != null && pc.IsAllTakenOver) ? "已接管 · 还原" : "已连接 · 还原";
                txtSidebarVpnMode.Text = "● 内置美区 VPN";
                txtSidebarVpnMode.Foreground = BrushOf("#1B8A3D");
            }
            else if (mode == VpnRuntimeMode.ExternalClashVerge)
            {
                btnVpnToggle.Style = (Style)FindResource("PrimaryButton");
                btnVpnToggle.Content = "一键接管美区";
                txtSidebarVpnMode.Text = "● 外部 Clash 在线";
                txtSidebarVpnMode.Foreground = BrushOf("#007AFF");
            }
            else
            {
                btnVpnToggle.Style = (Style)FindResource("PrimaryButton");
                btnVpnToggle.Content = "开启美区环境";
                txtSidebarVpnMode.Text = "○ 未连接";
                txtSidebarVpnMode.Foreground = BrushOf("#8E8E93");
                txtSidebarSpeed.Text = "↑ 0 B/s   ↓ 0 B/s";
            }
        }

        private void UpdateVpnButtonUI(bool busy)
        {
            if (btnVpnToggle == null) return;
            if (busy)
            {
                btnVpnToggle.IsEnabled = false;
                btnVpnToggle.Style = (Style)FindResource("SecondaryButton");
                btnVpnToggle.Content = "正在配置...";
                txtSidebarVpnMode.Text = "正在切换环境...";
                txtSidebarVpnMode.Foreground = BrushOf("#FF9500");
                return;
            }
            var mode = CoreManager.GetCurrentMode();
            var pc = SystemEnvironmentManager.InspectStatus();
            ApplyVpnButtonUI(mode, pc);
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
                    AccountManager.SetRoutingMode(mode);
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
                            await this.Dispatcher.InvokeAsync((Action)(() =>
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
            clockTimer.Tick += (s, e) =>
            {
                UpdateUsClock();
                if (!isChecking && lastObservedTunnelUp && checkResults.Count > 0)
                    RefreshLiveTelemetryUI();
            };
            clockTimer.Start();
            UpdateUsClock();

            // 1-second real-time engine: live traffic, live OS kernel sockets, live app badges,
            // 2-second instant local audit sync (8 checks), and 15-second live CF/Ping/IP-drift heartbeat.
            killSwitchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            killSwitchTimer.Tick += async (s, e) =>
            {
                if (sentinelBusy) return;
                sentinelBusy = true;
                try
                {
                    bool ksOn = (chkKillSwitch != null && chkKillSwitch.IsChecked == true);
                    string modeNow = currentRoutingMode;
                    var liveProbe = await Task.Run(() =>
                    {
                        var m = CoreManager.GetCurrentMode();
                        var pc = SystemEnvironmentManager.InspectStatus();
                        string r;
                        bool ok = AuditEngine.QuickCheckProxyAndTun(out r);
                        var apps = AccountManager.GetLiveAppStates();
                        return Tuple.Create(m, pc, ok, r, apps);
                    });

                    VpnRuntimeMode liveMode = liveProbe.Item1;
                    WholePcStatus livePc = liveProbe.Item2;
                    bool tunOk = liveProbe.Item3;
                    string tunReason = liveProbe.Item4;
                    var appStates = liveProbe.Item5;

                    // Always keep Sidebar VPN Mode + Hero Button 100% live-synced!
                    if (btnVpnToggle != null && btnVpnToggle.IsEnabled)
                        ApplyVpnButtonUI(liveMode, livePc);

                    bool modeChanged = (liveMode != lastObservedMode);
                    bool tunnelRecovered = (!lastObservedTunnelUp && tunOk);
                    lastObservedMode = liveMode;
                    lastObservedTunnelUp = tunOk;

                    if (!tunOk)
                    {
                        livePingMs = 0;
                        liveClaudeConns = 0;
                        UpdateQuickLaunchLiveBadges(appStates, 0);
                        if (txtSidebarSentinel != null)
                        {
                            txtSidebarSentinel.Text = "● 隧道中断 · 哨兵警戒";
                            txtSidebarSentinel.Foreground = BrushOf("#D92D20");
                        }
                        if (!isChecking)
                        {
                            topStatusDot.Fill = BrushOf("#FF3B30");
                            txtTopStatus.Text = "代理已断开 · 已拦截";
                            txtTopStatus.Foreground = BrushOf("#D92D20");
                            if (currentDisplayedScore > 0)
                                AnimateScoreRing(0, Color.FromRgb(255, 59, 48));
                            txtScoreLabel.Text = "已断开";
                            txtHeroLocation.Text = "代理隧道已断开";
                            txtHeroMeta.Text = tunReason + " · 点击右侧按钮可一键开启内置美区 VPN";
                            txtSumNode.Text = "已断开";
                            txtSumNodeSub.Text = tunReason;
                            txtSumAudit.Text = "隧道中断";
                            txtSumAuditSub.Text = "安全门禁已拦截启动";
                        }

                        // BUG-01: Only fire auto kill-switch if the tunnel was actually UP before dropping (never kill Claude on cold launch without VPN!)
                        if (ksOn && tunnelEverArmed && !killSwitchTriggered)
                        {
                            killSwitchTriggered = true;
                            int killed = await Task.Run(() => AccountManager.StopClaudeProcesses());
                            string msg = killed > 0 ? string.Format("代理断开 ({0})，已急停 {1} 个 Claude 进程", tunReason, killed) : ("代理异常：" + tunReason);
                            AddLog("KILL-SWITCH", msg);
                            toast.Show(msg, "fail", 5000);
                        }
                        return;
                    }
                    else
                    {
                        tunnelEverArmed = true;
                        if (killSwitchTriggered || tunnelRecovered || modeChanged)
                        {
                            if (killSwitchTriggered)
                            {
                                killSwitchTriggered = false;
                                AddLog("KILL-SWITCH", "网络隧道已恢复");
                                toast.Show("网络隧道已恢复在线，正在自动复检...", "ok");
                            }
                            if (!isChecking)
                            {
                                await Task.WhenAll(RunAuditAsync(), LoadClashNodesAsync());
                            }
                        }
                    }

                    // 1-second real-time Mihomo /connections + Windows OS Kernel TCP/UDP Table audit
                    var tTraffic = ClashController.InspectClaudeConnectionsAsync();
                    var tOsSock  = Task.Run(() => KernelFirewallGuard.InspectOsClaudeTcpSockets());
                    await Task.WhenAll(tTraffic, tOsSock);
                    var traffic = tTraffic.Result;
                    var osSock  = tOsSock.Result;
                    liveClaudeConns = traffic.ApiOk ? traffic.LiveConnections.Count : 0;
                    UpdateQuickLaunchLiveBadges(appStates, liveClaudeConns);
                    if (traffic.ApiOk)
                        UpdateLiveTrafficPanel(traffic, osSock);

                    // 2-second instant local audit sync (8 zero-network checks: proxy, tun, tz, locale, ipv6, rules, proxysig, auth)
                    if (!isChecking && checkResults.Count > 0 && (DateTime.UtcNow - lastLocalAuditUtc).TotalSeconds >= 2.0)
                    {
                        lastLocalAuditUtc = DateTime.UtcNow;
                        var localChecks = await AuditEngine.RunLocalLiveChecksAsync(currentSnap);
                        bool scoreChanged = false;
                        foreach (var c in localChecks)
                        {
                            CheckResult prev;
                            if (!checkResults.TryGetValue(c.Key, out prev) || prev.Level != c.Level)
                                scoreChanged = true;
                            checkResults[c.Key] = c;
                            UpdateAuditRowUI(c);
                        }
                        lastLiveSyncUtc = DateTime.UtcNow;
                        if (scoreChanged)
                            UpdateHeroAndSummary(-1);
                        else
                            RefreshLiveTelemetryUI();
                    }

                    // 15-second lightweight network heartbeat (active node live ping + Cloudflare Trace + Exit IP drift detection)
                    if (!isChecking && !netHeartbeatBusy && (DateTime.UtcNow - lastNetHeartbeatUtc).TotalSeconds >= 15.0)
                    {
                        lastNetHeartbeatUtc = DateTime.UtcNow;
                        TriggerLiveNetworkHeartbeatAsync();
                    }

                    if (!traffic.ApiOk) return;

                    // BUG-07: Only treat OS public TCP sockets as a killable leak when corroborated by Mihomo DIRECT leak (avoids false positives on non-Fake-IP TUN routes)
                    if (osSock.DirectPublicSockets > 0 && traffic.DirectLeakConns > 0 && modeNow != "direct")
                    {
                        string targets = string.Join(", ", osSock.DirectPublicTargets.ToArray());
                        AddLog("OS-LEAK", "内核套接字与 Mihomo 双向确认 Claude 直连公网 IP：" + targets);
                        if (ksOn && (DateTime.UtcNow - lastSentinelKillUtc).TotalSeconds > 30)
                        {
                            lastSentinelKillUtc = DateTime.UtcNow;
                            int killed = await Task.Run(() => AccountManager.StopClaudeProcesses());
                            string msg = string.Format("拦截 Claude 公网直连 ({0})，已急停 {1} 个进程", targets, killed);
                            AddLog("LEAK-BLOCK", msg);
                            toast.Show(msg, "fail", 6000);
                        }
                    }

                    if (traffic.DirectLeakConns > 0)
                    {
                        string leaked = string.Join(", ", traffic.LeakedHosts.ToArray());
                        if (modeNow != "direct" && traffic.LeakedConnIds.Count > 0)
                        {
                            var severTasks = traffic.LeakedConnIds.Select(id => ClashController.CloseConnectionByIdAsync(id)).ToArray();
                            try { await Task.WhenAll(severTasks); } catch { }
                        }
                        if (txtSidebarSentinel != null)
                        {
                            txtSidebarSentinel.Text = string.Format("⚠ 拦截 {0} 条直连泄露！", traffic.DirectLeakConns);
                            txtSidebarSentinel.Foreground = BrushOf("#D92D20");
                        }
                        if (ksOn && modeNow != "direct" && (DateTime.UtcNow - lastSentinelKillUtc).TotalSeconds > 30)
                        {
                            lastSentinelKillUtc = DateTime.UtcNow;
                            int killed = await Task.Run(() => AccountManager.StopClaudeProcesses());
                            string msg = string.Format("已瞬断泄露连接 ({0}) 并急停 {1} 个 Claude 进程", leaked, killed);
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
                            txtSidebarSentinel.Text = appStates.DesktopRunning ? "● Claude 在线 · 全美区 L3 护航" : "● L3 TUN 透明哨兵 · 0 泄露";
                            txtSidebarSentinel.Foreground = appStates.DesktopRunning ? BrushOf("#1B8A3D") : BrushOf("#6E6E73");
                        }
                    }
                }
                catch { }
                finally { sentinelBusy = false; }
            };
            killSwitchTimer.Start();
        }

        private async void TriggerLiveNetworkHeartbeatAsync()
        {
            if (netHeartbeatBusy) return;
            netHeartbeatBusy = true;
            try
            {
                string nodeToPing = liveActiveNodeName;
                Task<int> tPing = !string.IsNullOrEmpty(nodeToPing)
                    ? ClashController.TestNodeDelayAsync(nodeToPing)
                    : Task.FromResult(0);
                var tCf = AuditEngine.RunLiveCfHeartbeatAsync(currentSnap);
                var tMode = ClashController.GetRoutingModeAsync();

                await Task.WhenAll(tPing, tCf, tMode);

                int ms = tPing.Result;
                var hb = tCf.Result;
                string remoteMode = tMode.Result;

                await this.Dispatcher.InvokeAsync((Action)(() =>
                {
                    if (ms > 0)
                    {
                        livePingMs = ms;
                        foreach (var kv in nodeDelayLabels)
                        {
                            if (!string.IsNullOrEmpty(nodeToPing) && kv.Key.EndsWith("||" + nodeToPing))
                            {
                                kv.Value.Text = FormatDelay(ms);
                                kv.Value.Foreground = DelayBrush(ms);
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(remoteMode) && remoteMode != currentRoutingMode)
                    {
                        currentRoutingMode = remoteMode;
                        UpdateRoutingModeButtonsUI();
                    }

                    if (hb != null && hb.TlsCheck != null)
                    {
                        checkResults["tls"] = hb.TlsCheck;
                        UpdateAuditRowUI(hb.TlsCheck);
                    }

                    lastLiveSyncUtc = DateTime.UtcNow;
                    RefreshLiveTelemetryUI();
                }));

                // Real-time Exit IP drift detection! If Cloudflare Trace sees a different IP, auto re-audit!
                if (hb != null && hb.Ok && !string.IsNullOrEmpty(hb.Ip) &&
                    !string.IsNullOrEmpty(currentSnap.ExitIp) &&
                    !string.Equals(hb.Ip, currentSnap.ExitIp, StringComparison.OrdinalIgnoreCase))
                {
                    string oldIp = currentSnap.ExitIp;
                    string newIp = hb.Ip;
                    await this.Dispatcher.InvokeAsync((Action)(() =>
                    {
                        AddLog("LIVE-DRIFT", string.Format("实时心跳检测到出口 IP 变化：{0} -> {1}，正在自动复检...", oldIp, newIp));
                        toast.Show(string.Format("检测到出口 IP 变化 ({0} → {1})，自动复检中...", oldIp, newIp), "warn", 5000);
                    }));
                    if (!isChecking)
                        await RunAuditAsync();
                }
            }
            catch { }
            finally { netHeartbeatBusy = false; }
        }

        private void UpdateLiveTrafficPanel(ClashController.ClaudeTrafficAudit traffic, KernelFirewallGuard.OsKernelSocketAudit osSock)
        {
            if (traffic == null) return;
            // Record every newly observed Claude connection to data\logs\claude-traffic.log AND in-memory feed
            foreach (var c in traffic.LiveConnections)
            {
                if (!string.IsNullOrEmpty(c.Id) && loggedTrafficConnIds.Add(c.Id))
                {
                    // RES-06: Bounded FIFO eviction (never wipe all 5000 active IDs at once!)
                    loggedTrafficConnOrder.Enqueue(c.Id);
                    while (loggedTrafficConnOrder.Count > 5000)
                        loggedTrafficConnIds.Remove(loggedTrafficConnOrder.Dequeue());
                    string tag = c.IsReject ? "REJECT" : (c.IsDirect ? "DIRECT-LEAK" : "PROXIED");
                    string entry = string.Format("[{0,-11}] {1}:{2} ({3}) | {4} | {5} | 出口:{6}",
                        tag, c.Host, c.DestPort, c.Network, c.Process, c.Rule, c.ExitNode);
                    AuditEngine.AppendClaudeTrafficLog(entry);
                    recentTrafficHistory.AddFirst(DateTime.Now.ToString("HH:mm:ss") + " " + entry);
                    while (recentTrafficHistory.Count > 60) recentTrafficHistory.RemoveLast();
                }
            }

            if (txtTrafficSummary == null || txtLiveTrafficBox == null) return;
            int osTun = osSock != null ? osSock.FakeIpTunSockets : 0;
            int osPub = osSock != null ? osSock.DirectPublicSockets : 0;
            int osUdp = osSock != null ? osSock.UdpEndpoints : 0;
            txtTrafficSummary.Text = string.Format("{0} · 活跃 {1} · 美区 {2} · 拦截 {3} · 内核(TUN {4} / UDP {5} / 直连 {6}) · WFP {7}",
                DateTime.Now.ToString("HH:mm:ss"),
                traffic.LiveConnections.Count, traffic.ProxiedConns, traffic.RejectedConns,
                osTun, osUdp, osPub,
                KernelFirewallGuard.IsKernelLockActiveCached ? "ON" : "OFF");
            txtTrafficSummary.Foreground = (traffic.DirectLeakConns > 0 || osPub > 0) ? BrushOf("#D92D20") : BrushOf("#1B8A3D");

            var sb = new StringBuilder();
            if (traffic.LiveConnections.Count > 0)
            {
                foreach (var c in traffic.LiveConnections)
                {
                    string status = c.IsReject ? "● [拦截]" : (c.IsDirect ? "● [泄露]" : "● [美区]");
                    sb.AppendLine(string.Format("{0} {1,-30} {2,-3} | {3,-14} | 出口:{4} | ↑{5} ↓{6}",
                        status,
                        c.Host + ":" + c.DestPort,
                        c.Network,
                        c.Process,
                        string.IsNullOrEmpty(c.ExitNode) ? "--" : c.ExitNode,
                        FormatBytesShort(c.UploadBytes),
                        FormatBytesShort(c.DownloadBytes)));
                }
            }
            if (recentTrafficHistory.Count > 0)
            {
                if (sb.Length > 0) sb.AppendLine("--- 最近接管记录 ---");
                int shown = 0;
                foreach (var h in recentTrafficHistory)
                {
                    sb.AppendLine("○ " + h);
                    if (++shown >= 30) break;
                }
            }
            txtLiveTrafficBox.Text = sb.Length > 0 ? sb.ToString().TrimEnd() : "暂无连接记录（打开 Claude 后自动记录）";
        }

        private static string FormatBytesShort(long b)
        {
            if (b < 1024) return b + "B";
            if (b < 1024 * 1024) return string.Format("{0:F1}KB", b / 1024.0);
            return string.Format("{0:F2}MB", b / (1024.0 * 1024.0));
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
                "启动前安检 · " + targetLabel,
                "正在核验美区出口、基线一致、DNS 零泄露与边缘风控...");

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
                    bool ksOn = (chkKillSwitch != null && chkKillSwitch.IsChecked == true);
                    bool fwOk = true;
                    string fwMsg = "";
                    await Task.Run(() =>
                    {
                        if (ksOn) fwOk = KernelFirewallGuard.EnableKernelLock(out fwMsg);
                        AccountManager.LaunchClaudeDesktopSafe();
                    });
                    if (ksOn && !fwOk)
                    {
                        AddLog("LAUNCH-WARN", "已安全启动 Claude 桌面端，但防火墙断网锁未生效：" + fwMsg);
                        toast.Show("已启动 Claude，但防火墙断网锁未生效：" + fwMsg, "warn", 6000);
                    }
                    else
                    {
                        AddLog("LAUNCH", "实时安检与基线比对通过 · 防火墙断网锁已就绪并去权启动 Claude 桌面端");
                        toast.Show(ksOn ? "防火墙断网锁生效 · 已安全启动 Claude 桌面端" : "已安全启动 Claude 桌面端", "ok");
                    }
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
            CoreManager.CleanupTemporaryFiles();
            KernelFirewallGuard.DisableKernelLock();
            CoreManager.RestoreExternalClashServiceIfStopped();

            // Clean up any dangling local proxy env vars we set so CLI tools never break after exit
            try
            {
                string hp = Environment.GetEnvironmentVariable("HTTP_PROXY", EnvironmentVariableTarget.User);
                if (!string.IsNullOrEmpty(hp) &&
                    (hp.IndexOf("127.0.0.1:" + CoreManager.BuiltInMixedPort, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     hp.IndexOf("127.0.0.1:" + CoreManager.ExternalMixedPort, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    Environment.SetEnvironmentVariable("HTTP_PROXY", null, EnvironmentVariableTarget.User);
                    Environment.SetEnvironmentVariable("HTTPS_PROXY", null, EnvironmentVariableTarget.User);
                }
            }
            catch { }

            if (trayIcon != null)
            {
                try
                {
                    trayIcon.Visible = false;
                    if (trayIcon.Icon != null) trayIcon.Icon.Dispose();
                    trayIcon.Dispose();
                }
                catch { }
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

        public void WakeUpFromSecondInstance()
        {
            this.Dispatcher.BeginInvoke((Action)(() =>
            {
                RestoreFromTray();
                this.Topmost = true;
                this.Topmost = false;
                this.Activate();
                this.Focus();
                if (toast != null)
                    toast.Show("Claude Guard 已在运行，已为你唤起窗口", "info");
            }));
        }

        private void MainWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            // BUG-18: Decouple close-to-tray from kill-switch; hide to tray whenever built-in VPN is active
            if (!allowRealExit && (CoreManager.GetCurrentMode() == VpnRuntimeMode.BuiltInCore || (chkKillSwitch != null && chkKillSwitch.IsChecked == true)))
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
