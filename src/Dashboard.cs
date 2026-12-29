using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace AppUsage
{
    internal static class Palette
    {
        internal static readonly Brush Page = Make(0xF6F5F0);
        internal static readonly Brush Surface = Make(0xFFFEFA);
        internal static readonly Brush Ink = Make(0x172C26);
        internal static readonly Brush Muted = Make(0x53665D);
        internal static readonly Brush Accent = Make(0x18594B);
        internal static readonly Brush AccentSoft = Make(0xE1EAE1);
        internal static readonly Brush Line = Make(0xDCE3D8);
        internal static readonly Brush Warning = Make(0x8C462E);
        internal static readonly Brush WarningSoft = Make(0xF3E6D9);

        internal static Brush Make(int rgb)
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            return brush;
        }
    }

    internal sealed class Dashboard : Window
    {
        private readonly UsageLog log;
        private readonly ApplicationIcons icons;
        private readonly TextBlock dateText;
        private readonly DatePicker datePicker;
        private readonly Button previousPeriod;
        private readonly Button nextPeriod;
        private readonly Button currentPeriod;
        private readonly Button clearFilter;
        private readonly Button clearRankingFilter;
        private readonly TextBlock filterText;
        private readonly TextBlock totalText;
        private readonly TextBlock countText;
        private readonly TextBlock periodUnit;
        private readonly TextBlock trendTitle;
        private readonly TextBlock statusText;
        private readonly Border statusPill;
        private readonly TextBlock note;
        private readonly TrendChart chart;
        private readonly WrapPanel chartLegend = new WrapPanel { Margin = new Thickness(0, 3, 0, 3) };
        private readonly Dictionary<string, Brush> appColors = new Dictionary<string, Brush>(StringComparer.Ordinal);
        private readonly Border timelineCard;
        private readonly TextBlock timelineTitle;
        private readonly TextBlock timelineNote;
        private readonly ListView timelineList;
        private readonly ObservableCollection<TimelineRow> timelineRows = new ObservableCollection<TimelineRow>();
        private readonly StackPanel appRows = new StackPanel();
        private readonly Button[] tabs = new Button[3];
        private static readonly string[] CurrentTabs = { "今天", "本周", "本月" };
        private static readonly string[] HistoricalTabs = { "按日", "按周", "按月" };
        private static readonly string[] PreviousLabels = { "前一天", "上周", "上月" };
        private static readonly string[] NextLabels = { "后一天", "下周", "下月" };
        private static readonly string[] CurrentLabels = { "回到今天", "回到本周", "回到本月" };
        private DateTime lastRender = DateTime.MinValue;
        private DateTime renderedPeriodEnd;
        private DateTime appColorDay = DateTime.MinValue;
        private int selectedRange;
        private DateTime? historyDate;
        private string filteredAppId;
        private bool updatingDatePicker;
        private string previousStatus;
        private string previousError;

        internal int SelectedRange { get { return selectedRange; } }

        internal Dashboard(UsageLog log, StartupSetting startup, ApplicationIcons icons, int initialRange,
            Action showModern = null)
        {
            this.log = log;
            this.icons = icons;
            chart = new TrendChart(icons);
            chart.DaySelected += SelectDay;
            selectedRange = initialRange;
            Title = "应用使用情况";
            Width = Math.Min(1000, SystemParameters.WorkArea.Width * 0.94);
            Height = Math.Min(820, SystemParameters.WorkArea.Height * 0.94);
            MinWidth = 575;
            MinHeight = 470;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Palette.Page;
            Foreground = Palette.Ink;
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");

            var root = new DockPanel { LastChildFill = true };
            Content = root;

            note = Text(TrackingNote, 12, Palette.Muted);
            note.TextWrapping = TextWrapping.Wrap;
            var footer = new Border
            {
                BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(32, 10, 32, 10), Child = note
            };
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(32, 25, 32, 30),
                Focusable = false
            };
            root.Children.Add(scroll);

            var body = new StackPanel { MaxWidth = 1030 };
            scroll.Content = body;
            var header = TwoColumns();
            body.Children.Add(header);

            var title = Text("应用使用情况", 34, Palette.Ink, FontWeights.SemiBold);
            header.Children.Add(title);

            var headerActions = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(headerActions, 1);
            header.Children.Add(headerActions);
            statusText = Text("正在记录", 12, Palette.Accent, FontWeights.SemiBold);
            statusPill = new Border
            {
                Background = Palette.AccentSoft, CornerRadius = new CornerRadius(12),
                Padding = new Thickness(11, 4, 11, 4),
                HorizontalAlignment = HorizontalAlignment.Right, Child = statusText
            };
            headerActions.Children.Add(statusPill);

            var startupToggle = new CheckBox
            {
                Content = "登录 Windows 后自动记录", Foreground = Palette.Muted, FontSize = 12,
                Cursor = System.Windows.Input.Cursors.Hand, Margin = new Thickness(0, 8, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            bool enabled = false;
            try { enabled = startup.IsEnabled(); }
            catch (System.Security.SecurityException) { startupToggle.IsEnabled = false; }
            catch (UnauthorizedAccessException) { startupToggle.IsEnabled = false; }
            startupToggle.IsEnabled = startupToggle.IsEnabled && startup.Editable;
            startupToggle.IsChecked = enabled;
            startupToggle.ToolTip = "登录后在通知区域自动开始记录应用用时";
            startupToggle.Click += delegate
            {
                bool requested = startupToggle.IsChecked == true;
                try { startup.SetEnabled(requested); }
                catch (Exception e)
                {
                    if (!(e is System.Security.SecurityException) && !(e is UnauthorizedAccessException) &&
                        !(e is System.IO.IOException))
                        throw;

                    startupToggle.IsChecked = !requested;
                    MessageBox.Show(this, "Windows 未能更新自动记录设置。", Title,
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            headerActions.Children.Add(startupToggle);
            if (showModern != null)
            {
                var modernButton = new Button { Content = "返回新界面", Margin = new Thickness(0, 8, 0, 0) };
                modernButton.Click += delegate { showModern(); };
                headerActions.Children.Add(modernButton);
            }

            var headingLine = TwoColumns();
            headingLine.Margin = new Thickness(0, 23, 0, 0);
            body.Children.Add(headingLine);
            var tabPanel = new StackPanel { Orientation = Orientation.Horizontal };
            headingLine.Children.Add(tabPanel);
            var tabStyle = (Style)XamlReader.Parse(
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>" +
                "<Border x:Name='Frame' Padding='{TemplateBinding Padding}' BorderThickness='1' BorderBrush='{TemplateBinding BorderBrush}' " +
                "Background='{TemplateBinding Background}' CornerRadius='8'>" +
                "<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
                "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Frame' " +
                "Property='Opacity' Value='0.84'/></Trigger></ControlTemplate.Triggers>" +
                "</ControlTemplate></Setter.Value></Setter></Style>");
            for (int i = 0; i < CurrentTabs.Length; i++)
            {
                int range = i;
                var tab = new Button
                {
                    Style = tabStyle, Content = CurrentTabs[i], MinWidth = 66, FontSize = 14,
                    Padding = new Thickness(11, 6, 11, 6), Margin = new Thickness(0, 0, 7, 0),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                tab.Click += delegate
                {
                    if (selectedRange == range)
                        return;
                    selectedRange = range;
                    filteredAppId = null;
                    Refresh();
                };
                tabs[i] = tab;
                tabPanel.Children.Add(tab);
            }

            dateText = Text("", 13, Palette.Muted);
            dateText.VerticalAlignment = VerticalAlignment.Center;
            dateText.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(dateText, 1);
            headingLine.Children.Add(dateText);

            var navigation = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
            body.Children.Add(navigation);
            previousPeriod = NavigationButton();
            previousPeriod.FontWeight = FontWeights.SemiBold;
            previousPeriod.Click += delegate { MovePeriod(-1); };
            navigation.Children.Add(previousPeriod);
            nextPeriod = NavigationButton();
            nextPeriod.Click += delegate { MovePeriod(1); };
            navigation.Children.Add(nextPeriod);
            currentPeriod = NavigationButton();
            currentPeriod.Click += delegate { SetDate(null); };
            navigation.Children.Add(currentPeriod);
            datePicker = new DatePicker
            {
                Width = 130, Margin = new Thickness(0, 0, 8, 4), DisplayDateEnd = DateTime.Today,
                SelectedDateFormat = DatePickerFormat.Short, ToolTip = "选择日期并查看当天记录"
            };
            AutomationProperties.SetName(datePicker, "选择日期");
            datePicker.SelectedDateChanged += delegate
            {
                if (!updatingDatePicker && datePicker.SelectedDate.HasValue)
                    SelectDay(datePicker.SelectedDate.Value);
            };
            navigation.Children.Add(datePicker);
            var openDate = NavigationButton();
            openDate.Content = "查看当天";
            openDate.Click += delegate
            {
                if (datePicker.SelectedDate.HasValue)
                    SelectDay(datePicker.SelectedDate.Value);
            };
            navigation.Children.Add(openDate);

            var overview = TwoColumns(2, 1);
            overview.Margin = new Thickness(0, 14, 0, 0);
            body.Children.Add(overview);

            var timeMetric = new StackPanel();
            timeMetric.Children.Add(Text("总使用时长", 13, Palette.Accent, FontWeights.Medium));
            totalText = Text("0 分钟", 37, Palette.Ink, FontWeights.SemiBold);
            totalText.Margin = new Thickness(0, 4, 0, 0);
            timeMetric.Children.Add(totalText);

            var countMetric = new StackPanel();
            countMetric.Children.Add(Text("软件、网站与分组", 13, Palette.Muted, FontWeights.Medium));
            countText = Text("0 项", 37, Palette.Ink, FontWeights.SemiBold);
            countText.Margin = new Thickness(0, 4, 0, 0);
            countMetric.Children.Add(countText);

            Border timeMetricPanel = Panel(timeMetric, Palette.AccentSoft, new Thickness(19, 12, 19, 13));
            timeMetricPanel.Margin = new Thickness(0, 0, 10, 0);
            overview.Children.Add(timeMetricPanel);
            Border countMetricPanel = Panel(countMetric, Palette.Surface, new Thickness(19, 12, 19, 13));
            Grid.SetColumn(countMetricPanel, 1);
            overview.Children.Add(countMetricPanel);

            var trendPanel = new StackPanel();
            var trendHeading = TwoColumns();
            trendPanel.Children.Add(trendHeading);
            trendTitle = Text("使用趋势", 17, Palette.Ink, FontWeights.SemiBold);
            trendHeading.Children.Add(trendTitle);
            periodUnit = Text("", 12, Palette.Muted);
            periodUnit.VerticalAlignment = VerticalAlignment.Center;
            periodUnit.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(periodUnit, 1);
            trendHeading.Children.Add(periodUnit);
            var filterPanel = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
            trendPanel.Children.Add(filterPanel);
            filterText = Text("", 13, Palette.Accent, FontWeights.SemiBold);
            filterText.TextWrapping = TextWrapping.Wrap;
            filterText.MaxWidth = 320;
            filterText.VerticalAlignment = VerticalAlignment.Center;
            filterText.Margin = new Thickness(0, 0, 10, 4);
            filterPanel.Children.Add(filterText);
            clearFilter = CreateClearFilterButton();
            filterPanel.Children.Add(clearFilter);
            chart.Height = 125;
            chart.Margin = new Thickness(0, 8, 0, 0);
            trendPanel.Children.Add(chart);
            trendPanel.Children.Add(chartLegend);
            Border trendCard = Panel(trendPanel, Palette.Surface, new Thickness(19, 13, 19, 8));
            trendCard.Margin = new Thickness(0, 12, 0, 0);
            body.Children.Add(trendCard);

            var timelinePanel = new StackPanel();
            timelineTitle = Text("今日活动时间线", 17, Palette.Ink, FontWeights.SemiBold);
            timelinePanel.Children.Add(timelineTitle);
            timelineNote = Text("", 12, Palette.Muted);
            timelineNote.TextWrapping = TextWrapping.Wrap;
            timelineNote.Margin = new Thickness(0, 6, 0, 6);
            timelinePanel.Children.Add(timelineNote);
            timelineList = new ListView
            {
                ItemsSource = timelineRows, MaxHeight = 216, FontSize = 13,
                Background = Palette.Surface, Foreground = Palette.Ink, BorderThickness = new Thickness(0)
            };
            ScrollViewer.SetCanContentScroll(timelineList, true);
            ScrollViewer.SetHorizontalScrollBarVisibility(timelineList, ScrollBarVisibility.Auto);
            VirtualizingPanel.SetIsVirtualizing(timelineList, true);
            VirtualizingPanel.SetVirtualizationMode(timelineList, VirtualizationMode.Recycling);
            AutomationProperties.SetName(timelineList, "今日活动时间线");
            var columns = new GridView();
            columns.Columns.Add(TimelineColumn("开始 – 结束", "Time", double.NaN));
            columns.Columns.Add(TimelineColumn("应用", "Name", double.NaN));
            columns.Columns.Add(TimelineColumn("时长", "Duration", 115));
            timelineList.View = columns;
            timelinePanel.Children.Add(timelineList);
            timelineCard = Panel(timelinePanel, Palette.Surface, new Thickness(19, 13, 19, 9));
            timelineCard.Margin = new Thickness(0, 12, 0, 0);
            body.Children.Add(timelineCard);

            var list = new StackPanel();
            var rankingHeading = TwoColumns();
            rankingHeading.Children.Add(Text("使用排行", 17, Palette.Ink, FontWeights.SemiBold));
            clearRankingFilter = CreateClearFilterButton();
            Grid.SetColumn(clearRankingFilter, 1);
            rankingHeading.Children.Add(clearRankingFilter);
            list.Children.Add(rankingHeading);
            appRows.Margin = new Thickness(0, 6, 0, 0);
            list.Children.Add(appRows);
            Border listCard = Panel(list, Palette.Surface, new Thickness(19, 13, 19, 9));
            listCard.Margin = new Thickness(0, 12, 0, 0);
            body.Children.Add(listCard);

            Refresh();
        }

        private static Button NavigationButton()
        {
            return new Button
            {
                MinWidth = 66, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 8, 4)
            };
        }

        private Button CreateClearFilterButton()
        {
            Button button = NavigationButton();
            button.Content = "清除筛选";
            button.Click += delegate
            {
                filteredAppId = null;
                Refresh();
            };
            return button;
        }

        private void SetDate(DateTime? date)
        {
            historyDate = date;
            filteredAppId = null;
            Refresh();
        }

        private void SelectDay(DateTime date)
        {
            DateTime today = DateTime.Today;
            if (date.Date > today)
                return;
            selectedRange = 0;
            SetDate(date.Date == today ? (DateTime?)null : date.Date);
        }

        private void MovePeriod(int offset)
        {
            DateTime today = DateTime.Today;
            DateTime start = UsageLog.PeriodStart(historyDate ?? today, selectedRange);
            if (offset < 0 && start == DateTime.MinValue)
                return;
            DateTime target = UsageLog.OffsetPeriod(start, selectedRange, offset);
            DateTime current = UsageLog.PeriodStart(today, selectedRange);
            if (target <= current)
                SetDate(target == current ? (DateTime?)null : target);
        }

        private void UpdateNavigation(DateTime anchor, DateTime today, DateTime start)
        {
            bool browsing = historyDate.HasValue;
            previousPeriod.Content = PreviousLabels[selectedRange];
            previousPeriod.IsEnabled = start != DateTime.MinValue;
            nextPeriod.Content = NextLabels[selectedRange];
            nextPeriod.IsEnabled = start < UsageLog.PeriodStart(today, selectedRange);
            currentPeriod.Content = CurrentLabels[selectedRange];
            currentPeriod.IsEnabled = browsing;
            updatingDatePicker = true;
            if (datePicker.DisplayDateEnd != today)
                datePicker.DisplayDateEnd = today;
            if (datePicker.SelectedDate != anchor && !datePicker.IsKeyboardFocusWithin)
                datePicker.SelectedDate = anchor;
            updatingDatePicker = false;
        }

        internal void UpdateStatus(string status, string error)
        {
            bool storageChanged = error != previousError;
            if (status != previousStatus || error != previousError)
            {
                bool attention = error != null || status != "正在记录";
                statusText.Text = error != null ? "记录异常" : status ?? "正在记录";
                statusText.Foreground = attention ? Palette.Warning : Palette.Accent;
                statusPill.Background = attention ? Palette.WarningSoft : Palette.AccentSoft;
                note.Foreground = error != null ? Palette.Warning : Palette.Muted;
                note.Text = error ?? TrackingNote;
                previousStatus = status;
                previousError = error;
            }

            DateTime now = DateTime.Now;
            if (storageChanged || now.Date != lastRender.Date ||
                (renderedPeriodEnd > now.Date && (now - lastRender).Duration().TotalSeconds >= 5))
                Refresh(now);
        }

        internal void Refresh()
        {
            Refresh(DateTime.Now);
        }

        internal void Refresh(DateTime now)
        {
            lastRender = now;
            DateTime today = now.Date;
            DateTime anchor = historyDate ?? today;
            UsageReport report = log.GetReport(anchor, selectedRange);
            renderedPeriodEnd = report.End;
            UpdateNavigation(anchor, today, report.Start);
            const string shortDate = "M月d日";
            const string fullDate = "yyyy年M月d日";
            var dateCulture = CultureInfo.InvariantCulture;
            var lastDate = report.End.AddDays(-1);
            var rangeFormat = report.Start.Year == today.Year && lastDate.Year == today.Year ? shortDate : fullDate;
            dateText.Text = selectedRange == 0
                ? report.Start.ToString(fullDate, dateCulture)
                : report.Start.ToString(rangeFormat, dateCulture) + " – " + lastDate.ToString(rangeFormat, dateCulture);
            totalText.Text = FormatTime(report.Seconds);
            var mixed = MixedRanking.Build(report, log.Sites.Report(report, "classic"), log.Rules, "known");
            var ranked = mixed.Select(x => new AppTotal {
                Id = x.kind == "app" ? x.icon : x.id, Name = x.name + (x.estimated > 0 ? " · 含估算" : ""), Seconds = x.seconds
            }).ToArray();
            countText.Text = ranked.Length.ToString("N0") + " 项";
            bool daily = selectedRange == 0;
            AppTotal filteredApp = daily && filteredAppId != null
                ? report.Apps.FirstOrDefault(app => app.Id == filteredAppId) : null;
            UsageReport detailReport = filteredApp == null ? report : report.ForApp(filteredApp.Id);
            filterText.Visibility = clearFilter.Visibility = clearRankingFilter.Visibility =
                filteredApp == null ? Visibility.Collapsed : Visibility.Visible;
            filterText.Text = filteredApp == null ? "" : "当前筛选　" + filteredApp.Name;
            trendTitle.Text = daily ? "每小时应用用时" : "使用趋势";
            periodUnit.Text = daily ? "悬停查看小时明细" : "点击日期查看当天明细";
            UpdateChartLegend(report, detailReport, daily);
            chart.SetData(detailReport, selectedRange, daily ? appColors : null, today);
            timelineCard.Visibility = daily ? Visibility.Visible : Visibility.Collapsed;
            if (daily)
                UpdateTimeline(detailReport);

            for (int i = 0; i < tabs.Length; i++)
            {
                bool selected = selectedRange == i;
                tabs[i].Content = (historyDate.HasValue ? HistoricalTabs : CurrentTabs)[i];
                tabs[i].Background = selected ? Palette.Accent : Palette.Surface;
                tabs[i].BorderBrush = selected ? Palette.Accent : Palette.Line;
                tabs[i].Foreground = selected ? Brushes.White : Palette.Muted;
                tabs[i].FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
                AutomationProperties.SetHelpText(tabs[i], selected ? "当前选定的日期范围" : "切换日期范围");
            }

            appRows.Children.Clear();
            if (ranked.Length == 0)
            {
                var empty = Text("这段时间还没有使用记录", 15, Palette.Ink, FontWeights.Medium);
                empty.Margin = new Thickness(0, 7, 0, 3);
                appRows.Children.Add(empty);
                if (!historyDate.HasValue)
                {
                    var detail = Text("前台应用的使用时长会陆续显示。", 13, Palette.Muted);
                    detail.TextWrapping = TextWrapping.Wrap;
                    detail.Margin = new Thickness(0, 0, 0, 6);
                    appRows.Children.Add(detail);
                }
                return;
            }

            AppTotal[] otherApps = daily ? new AppTotal[0] : FindOtherApps(new UsageReport { Apps = ranked, Seconds = report.Seconds });
            var filterable = new HashSet<string>(report.Apps.Select(app => app.Id), StringComparer.Ordinal);
            foreach (var app in ranked.Take(ranked.Length - otherApps.Length))
                AddRankingRow(app, report.Seconds, daily && filterable.Contains(app.Id));
            if (otherApps.Length > 0)
            {
                var other = new AppTotal { Name = "其他", Seconds = otherApps.Sum(app => app.Seconds) };
                string detail = "单项用时占比低于 1%，共 " + otherApps.Length + " 项\n" +
                    string.Join("、", otherApps.Take(6).Select(app => app.Name));
                if (otherApps.Length > 6)
                    detail += " 等";
                AddRankingRow(other, report.Seconds, daily, detail);
            }
        }

        internal static AppTotal[] FindOtherApps(UsageReport report)
        {
            double threshold = report.Seconds / 100;
            return report.Apps.Skip(1).Where(app => app.Seconds < threshold).ToArray();
        }

        private void AddRankingRow(AppTotal app, double totalSeconds, bool daily, string detail = null)
        {
            // A single combined row can differ from the accumulated total by one floating-point bit.
            // A negative remainder is not a valid WPF column width.
            double share = totalSeconds > 0 ? Math.Max(0, Math.Min(1, app.Seconds / totalSeconds)) : 0;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(77) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(152) });
            var identification = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
            FrameworkElement appIcon;
            if (app.Id != null && app.Id.StartsWith("site:", StringComparison.Ordinal))
            {
                string host = app.Id.Substring(5);
                if (host.StartsWith("www.", StringComparison.Ordinal)) host = host.Substring(4);
                var letter = Text(host.Substring(0, 1).ToUpperInvariant(), 13, Brushes.White, FontWeights.SemiBold);
                letter.HorizontalAlignment = HorizontalAlignment.Center;
                letter.VerticalAlignment = VerticalAlignment.Center;
                appIcon = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(5),
                    Background = Palette.Accent, Child = letter };
            }
            else appIcon = AppIcon(app.Id == null ? null : icons.Get(app.Id));
            appIcon.Margin = new Thickness(0, 0, 9, 0);
            DockPanel.SetDock(appIcon, Dock.Left);
            identification.Children.Add(appIcon);
            if (daily)
            {
                Border legend = Swatch(app.Id == null ? Palette.Line : appColors[app.Id]);
                DockPanel.SetDock(legend, Dock.Left);
                identification.Children.Add(legend);
            }
            var name = Text(app.Name, 14, Palette.Ink, FontWeights.Medium);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            if (detail == null)
                name.ToolTip = app.Name;
            else
            {
                row.Background = Brushes.Transparent;
                row.ToolTip = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
                AutomationProperties.SetHelpText(row, detail);
            }
            identification.Children.Add(name);
            row.Children.Add(identification);

            var proportion = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center };
            proportion.Children.Add(new Border { Background = Palette.AccentSoft, CornerRadius = new CornerRadius(2.5) });
            proportion.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            proportion.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
            Grid.SetColumnSpan(proportion.Children[0], 2);
            proportion.Children.Add(new Border { Background = Palette.Accent, CornerRadius = new CornerRadius(2.5) });
            Grid.SetColumn(proportion, 1);
            row.Children.Add(proportion);

            var percent = Text(share.ToString("0.#%"), 12, Palette.Muted);
            percent.HorizontalAlignment = HorizontalAlignment.Right;
            percent.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(percent, 2);
            row.Children.Add(percent);

            var duration = Text(FormatTime(app.Seconds), 13, Palette.Ink, FontWeights.SemiBold);
            duration.HorizontalAlignment = HorizontalAlignment.Right;
            duration.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(duration, 3);
            row.Children.Add(duration);

            UIElement content = row;
            if (daily)
            {
                bool selected = app.Id == filteredAppId;
                var button = new Button
                {
                    Content = row,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    BorderThickness = new Thickness(0), Padding = new Thickness(1, 0, 1, 0),
                    Background = selected ? Palette.AccentSoft : Brushes.Transparent,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "只看 " + app.Name + " 的小时图和时间线"
                };
                AutomationProperties.SetName(button, app.Name + "，" + duration.Text +
                    (selected ? "，已筛选" : "，选为筛选条件"));
                button.Click += delegate
                {
                    filteredAppId = app.Id;
                    Refresh();
                };
                content = button;
            }
            appRows.Children.Add(new Border
            {
                BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 9, 0, 9), Child = content
            });
        }

        private void UpdateChartLegend(UsageReport report, UsageReport detailReport, bool daily)
        {
            chartLegend.Children.Clear();
            if (!daily)
                return;
            if (appColorDay != report.Start)
            {
                appColors.Clear();
                appColorDay = report.Start;
            }
            TrendChart.AddAppColors(report.Apps, appColors);
            foreach (AppTotal app in detailReport.Apps.Take(4))
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 2) };
                item.ToolTip = SiteLog.IsChrome(app.Name) ? "网页浏览" : app.Name;
                item.Children.Add(Swatch(appColors[app.Id]));
                var name = Text(SiteLog.IsChrome(app.Name) ? "网页浏览" : app.Name, 12, Palette.Muted);
                name.MaxWidth = 150;
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                item.Children.Add(name);
                chartLegend.Children.Add(item);
            }
        }

        private static Border Swatch(Brush color)
        {
            return new Border
            {
                Width = 9, Height = 9, CornerRadius = new CornerRadius(2),
                Background = color, Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private static GridViewColumn TimelineColumn(string header, string property, double width)
        {
            return new GridViewColumn
            {
                Header = header, Width = width,
                DisplayMemberBinding = new System.Windows.Data.Binding(property)
            };
        }

        private void UpdateTimeline(UsageReport report)
        {
            timelineTitle.Text = historyDate.HasValue ? "当日活动时间线" : "今日活动时间线";
            AutomationProperties.SetName(timelineList, timelineTitle.Text);
            timelineNote.Text = report.HasTotalsWithoutTimeline
                ? "升级前的记录只有按小时汇总。以下时间段来自升级后的记录。"
                : report.Timeline.Length == 0 ? "这一天没有前台活动记录。" : "按开始时间排列，时间显示到秒。";
            timelineList.Visibility = report.Timeline.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            for (int i = 0; i < report.Timeline.Length; i++)
            {
                var item = report.Timeline[i];
                if (i >= timelineRows.Count)
                    timelineRows.Add(new TimelineRow(item, report.End));
                else if (!timelineRows[i].Matches(item))
                    timelineRows[i] = new TimelineRow(item, report.End);
            }
            while (timelineRows.Count > report.Timeline.Length)
                timelineRows.RemoveAt(timelineRows.Count - 1);
        }

        internal sealed class TimelineRow
        {
            private readonly UsageInterval item;
            public string Time { get; private set; }
            public string Name { get { return SiteLog.IsChrome(item.Name) ? "网页浏览" : item.Name; } }
            public string Duration { get; private set; }

            internal TimelineRow(UsageInterval item, DateTime reportEnd)
            {
                this.item = item;
                DateTime start = item.StartUtc.ToLocalTime();
                DateTime end = item.EndUtc.ToLocalTime();
                Time = ClockLabel(start) + " – " + (end == reportEnd ? "24:00:00" : ClockLabel(end));
                Duration = FormatTime((item.EndUtc - item.StartUtc).TotalSeconds);
            }

            internal bool Matches(UsageInterval other)
            {
                return item.StartUtc == other.StartUtc && item.EndUtc == other.EndUtc &&
                    item.Id == other.Id && item.Name == other.Name;
            }

            private static string ClockLabel(DateTime local)
            {
                string format = TimeZoneInfo.Local.IsAmbiguousTime(local) ? "HH:mm:ss zzz" : "HH:mm:ss";
                return local.ToString(format, CultureInfo.InvariantCulture);
            }
        }

        internal static FrameworkElement AppIcon(ImageSource source)
        {
            if (source != null)
            {
                var image = new Image
                {
                    Source = source, Width = 22, Height = 22,
                    Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                return image;
            }

            var glyph = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 0,0 H 11 V 9 H 0 Z M 0,3 H 11"),
                Stroke = Palette.Muted, StrokeThickness = 1, StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            return new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(5),
                Background = Palette.AccentSoft, Child = glyph, IsHitTestVisible = false
            };
        }

        private const string TrackingNote = "记录前台窗口停留时间，也包括阅读和等待。关闭窗口后将在通知区域继续记录。";

        internal static string FormatTime(double seconds, bool includeSeconds = true)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds > TimeSpan.MaxValue.TotalSeconds)
                return "无效时长";
            if (seconds <= 0)
                return "0 分钟";

            long whole = (long)seconds;
            if (whole == 0)
                return "不足 1 秒";
            long hours = whole / 3600;
            long minutes = whole / 60 % 60;
            string secondsText = (whole % 60) + " 秒";
            if (whole < 60)
                return secondsText;
            string precision = includeSeconds ? " " + secondsText : "";
            if (hours == 0)
                return minutes + " 分钟" + precision;
            string minuteText = minutes > 0 || includeSeconds ? " " + minutes + " 分钟" : "";
            return hours + " 小时" + minuteText + precision;
        }

        private static Grid TwoColumns(double left = 1, double right = 0)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(left, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = right == 0 ?
                GridLength.Auto : new GridLength(right, GridUnitType.Star) });
            return grid;
        }

        private static Border Panel(UIElement child, Brush background, Thickness padding)
        {
            return new Border
            {
                Background = background, BorderBrush = Palette.Line, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Child = child, Padding = padding
            };
        }

        private static TextBlock Text(string text, double fontSize, Brush foreground, FontWeight? weight = null)
        {
            return new TextBlock
            {
                Text = text, FontSize = fontSize, Foreground = foreground,
                FontWeight = weight ?? FontWeights.Normal
            };
        }
    }

    internal sealed class TrendChart : FrameworkElement
    {
        private static readonly Typeface LabelTypeface = new Typeface("Segoe UI, Microsoft YaHei UI");
        private static readonly Pen GridLine = new Pen(Palette.Line, 1);
        private static readonly double[] ScalePresets = { 60, 120, 240, 600, 1200, 1800, 3600 };
        private static readonly Brush[] AppBrushes = new[]
        {
            0x18594B, 0x416691, 0xAE642B, 0x805984, 0x758135, 0xAA4F5C,
            0x42838F, 0x715842, 0x6A65AA, 0xB17F22, 0x548051, 0xA85179
        }.Select(Palette.Make).ToArray();
        private double[] data = new double[0];
        private AppTotal[][] hourly;
        private Dictionary<string, Brush> colors;
        private int range;
        private DateTime start;
        private DateTime today;
        private int previousTooltipIndex = -1;
        private readonly ToolTip detail = new ToolTip();
        private readonly ApplicationIcons icons;
        internal event Action<DateTime> DaySelected;

        internal TrendChart(ApplicationIcons icons)
        {
            this.icons = icons;
            ToolTip = detail;
            MouseMove += delegate(object sender, System.Windows.Input.MouseEventArgs args)
            {
                int index = BucketIndex(args.GetPosition(this).X);
                if (index != previousTooltipIndex)
                {
                    previousTooltipIndex = index;
                    detail.Content = index >= 0 ? BuildBucketTooltip(index) : null;
                    if (DayAt(index).HasValue)
                        Cursor = System.Windows.Input.Cursors.Hand;
                    else
                        ClearValue(CursorProperty);
                    InvalidateVisual();
                }
            };
            MouseLeave += delegate
            {
                previousTooltipIndex = -1;
                detail.Content = null;
                ClearValue(CursorProperty);
                InvalidateVisual();
            };
            MouseLeftButtonUp += delegate(object sender, System.Windows.Input.MouseButtonEventArgs args)
            {
                DateTime? day = DayAt(BucketIndex(args.GetPosition(this).X));
                if (day.HasValue && DaySelected != null)
                {
                    DaySelected(day.Value);
                    args.Handled = true;
                }
            };
        }

        private int BucketIndex(double x)
        {
            if (data.Length == 0 || ActualWidth <= 61 || x < 59 || x >= ActualWidth - 1)
                return -1;
            return (int)Math.Floor((x - 59) * data.Length / (ActualWidth - 60));
        }

        internal DateTime? DayAt(int index)
        {
            if (range == 0 || index < 0 || index >= data.Length)
                return null;
            DateTime day = start.AddDays(index);
            return day <= today ? day : (DateTime?)null;
        }

        internal static void AddAppColors(AppTotal[] apps, Dictionary<string, Brush> colors)
        {
            foreach (AppTotal app in apps.OrderBy(x => x.Id, StringComparer.Ordinal))
                if (!colors.ContainsKey(app.Id))
                    colors.Add(app.Id, AppBrush(colors.Count));
        }

        private static Brush AppBrush(int index)
        {
            if (index < AppBrushes.Length)
                return AppBrushes[index];

            int extra = index - AppBrushes.Length;
            // Advance by the golden angle to spread additional hues around the color wheel.
            double hue = (25 + extra * 137.50776405) % 360 / 60;
            double lightness = extra % 2 == 0 ? .45 : .60;
            const double saturation = .67;
            return Palette.Make((ColorChannel(hue, 0, lightness, saturation) << 16) |
                (ColorChannel(hue, 8, lightness, saturation) << 8) |
                ColorChannel(hue, 4, lightness, saturation));
        }

        private static int ColorChannel(double hue, int offset, double lightness, double saturation)
        {
            double position = (offset + hue * 2) % 12;
            double amplitude = saturation * Math.Min(lightness, 1 - lightness);
            double component = lightness - amplitude * Math.Max(-1, Math.Min(1, Math.Min(position - 3, 9 - position)));
            return (int)Math.Round(component * 255);
        }

        internal void SetData(UsageReport report, int selectedRange, Dictionary<string, Brush> appColors,
            DateTime? currentDate = null)
        {
            bool sameRange = range == selectedRange;
            data = report.Trend;
            range = selectedRange;
            start = report.Start;
            today = (currentDate ?? DateTime.Today).Date;
            hourly = report.HourApps;
            colors = appColors;
            if (sameRange && previousTooltipIndex >= 0 && previousTooltipIndex < data.Length)
                detail.Content = BuildBucketTooltip(previousTooltipIndex);
            else
            {
                previousTooltipIndex = -1;
                detail.Content = null;
                ClearValue(CursorProperty);
            }
            AutomationProperties.SetName(this, hourly == null ? "使用趋势" : "每小时应用用时");
            AutomationProperties.SetHelpText(this, string.Join("\n\n", data.Select((seconds, i) => DescribeBucket(i))));
            InvalidateVisual();
        }

        internal string DescribeBucket(int index)
        {
            return string.Join("\n", new[] { BucketSummary(index) }.Concat(BucketApps(index)
                .Select(DescribeApp)));
        }

        internal object BuildBucketTooltip(int index)
        {
            if (hourly == null || hourly[index] == null || hourly[index].Length == 0)
                return BucketSummary(index);

            var content = new StackPanel { MaxWidth = 420 };
            content.Children.Add(new TextBlock { Text = BucketSummary(index), FontWeight = FontWeights.SemiBold });
            foreach (AppTotal app in BucketApps(index))
            {
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                FrameworkElement icon = Dashboard.AppIcon(icons.Get(app.Id));
                icon.Margin = new Thickness(0, 0, 7, 0);
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
                row.Children.Add(new TextBlock
                {
                    Text = DescribeApp(app), TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                });
                content.Children.Add(row);
            }
            return content;
        }

        private string BucketSummary(int index)
        {
            string label = FullLabel(index);
            if (range != 0 && !DayAt(index).HasValue)
                return label + "  尚未到这一天";
            return label + "  " + Dashboard.FormatTime(data[index]);
        }

        private IEnumerable<AppTotal> BucketApps(int index)
        {
            if (hourly == null || hourly[index] == null)
                return Enumerable.Empty<AppTotal>();
            return hourly[index].OrderByDescending(app => app.Seconds);
        }

        private static string DescribeApp(AppTotal app)
        {
            return (SiteLog.IsChrome(app.Name) ? "网页浏览" : app.Name) + "  " + Dashboard.FormatTime(app.Seconds);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (data.Length == 0 || ActualWidth <= 61 || ActualHeight <= 28)
                return;

            const double left = 59;
            const double top = 9;
            double baseLine = ActualHeight - 22;
            double height = baseLine - top;
            double plotWidth = ActualWidth - left - 1;
            double slot = plotWidth / data.Length;
            double peak = data.Max();
            double maximum = NiceCeiling(peak);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            for (int row = 0; row <= 2; row++)
            {
                double y = top + height * row / 2;
                dc.DrawLine(GridLine, new Point(left, y), new Point(ActualWidth - 1, y));
                var label = Label(row == 2 ? "0" : Dashboard.FormatTime(maximum * (2 - row) / 2, false));
                dc.DrawText(label, new Point(left - label.Width - 7, y - label.Height / 2));
            }

            for (int i = 0; i < data.Length; i++)
            {
                double center = left + (i + 0.5) * slot;
                double barWidth = Math.Min(37, slot * 0.64);
                if (i == previousTooltipIndex && DayAt(i).HasValue)
                    dc.DrawRectangle(Palette.AccentSoft, null, new Rect(center - slot / 2, top, slot, baseLine - top + 18));
                if (data[i] > 0)
                {
                    double barHeight = Math.Max(2, height * data[i] / maximum);
                    if (hourly == null)
                        dc.DrawRoundedRectangle(Palette.Accent, null,
                            new Rect(center - barWidth / 2, baseLine - barHeight, barWidth, barHeight), 3, 3);
                    else
                    {
                        double bottom = baseLine;
                        foreach (var app in hourly[i])
                        {
                            double segment = barHeight * app.Seconds / data[i];
                            dc.DrawRectangle(colors[app.Id], null,
                                new Rect(center - barWidth / 2, bottom - segment, barWidth, segment));
                            bottom -= segment;
                        }
                    }
                }

                string text = AxisLabel(i);
                if (text.Length > 0)
                {
                    var label = Label(text);
                    dc.DrawText(label, new Point(Math.Min(ActualWidth - label.Width, center - label.Width / 2), baseLine + 6));
                }
            }
        }

        private static double NiceCeiling(double peak)
        {
            foreach (double preset in ScalePresets)
                if (peak <= preset)
                    return preset;
            return Math.Ceiling(peak / 7200) * 7200;
        }

        private FormattedText Label(string text)
        {
            return new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                LabelTypeface, 11, Palette.Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        private string AxisLabel(int index)
        {
            if (range == 0)
                return index % 4 == 0 ? index.ToString("00") + ":00" : "";
            if (range == 1)
                return "一二三四五六日"[index].ToString();

            int day = index + 1;
            return day == 1 || day == 5 || day == 10 || day == 15 || day == 20 || day == 25 ||
                day == data.Length ? day.ToString() : "";
        }

        private string FullLabel(int index)
        {
            if (range == 0)
                return index.ToString("00") + ":00 – " + (index + 1).ToString("00") + ":00";
            if (range == 1)
                return "周" + "一二三四五六日"[index];
            return (index + 1) + " 日";
        }
    }
}
