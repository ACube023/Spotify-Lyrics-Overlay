using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Color = System.Windows.Media.Color;

namespace SpotifyLyricsIsland
{
    public partial class DependencyDialog : Window
    {
        private readonly AppSettings _settings;
        private readonly QishuiServiceInstaller _installer;
        private readonly Action? _onRepaired;
        private bool _isBusy;

        private bool IsEn => _settings.Language == "en";

        public DependencyDialog(AppSettings settings, QishuiServiceInstaller installer, List<DependencyStatus>? initialStatuses = null, Action? onRepaired = null)
        {
            InitializeComponent();
            _settings = settings;
            _installer = installer;
            _onRepaired = onRepaired;

            ApplyLanguage();

            Loaded += async (_, _) =>
            {
                PlayOpenAnim();
                if (initialStatuses != null)
                    RenderStatuses(initialStatuses);
                else
                    await RunCheckAsync();
            };
        }

        private void PlayOpenAnim()
        {
            Opacity = 0;
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            var s = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            DialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, s);
            DialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, s);
        }

        private void ApplyLanguage()
        {
            if (IsEn)
            {
                Title = "Environment Check & Repair";
                TxtTitle.Text = "Environment Check & Repair";
                TxtSubtitle.Text = "Verify local components and fix missing dependencies";
                BtnRecheck.Content = "Re-check";
                BtnLater.Content = "Close";
                BtnRepairAll.Content = "Install / Repair All";
            }
            else
            {
                Title = "環境檢查與修復";
                TxtTitle.Text = "環境檢查與一鍵修復";
                TxtSubtitle.Text = "檢查必要元件與本機服務，缺少項目可一鍵自動補齊";
                BtnRecheck.Content = "重新檢查";
                BtnLater.Content = "關閉";
                BtnRepairAll.Content = "一鍵安裝 / 修復";
            }
        }

        private async Task RunCheckAsync()
        {
            SetBusy(true, IsEn ? "Checking environment…" : "正在檢查環境與服務…");
            try
            {
                var statuses = await DependencyService.CheckAllAsync(_settings, _installer);
                RenderStatuses(statuses);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        private void RenderStatuses(List<DependencyStatus> statuses)
        {
            ItemsPanel.Children.Clear();
            bool anyIssue = false;

            foreach (var st in statuses)
            {
                if (!st.IsOk) anyIssue = true;

                Color dotColor = st.IsOk
                    ? Color.FromRgb(0x34, 0xC7, 0x59)
                    : st.IsWarning
                        ? Color.FromRgb(0xFF, 0xD6, 0x0A)
                        : Color.FromRgb(0xFF, 0x5F, 0x56);

                var card = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x22)),
                    BorderBrush = new SolidColorBrush(st.IsOk
                        ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)
                        : Color.FromArgb(0x55, dotColor.R, dotColor.G, dotColor.B)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(12, 10, 12, 10),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var dot = new Ellipse
                {
                    Width = 9,
                    Height = 9,
                    Fill = new SolidColorBrush(dotColor),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(dot, 0);
                grid.Children.Add(dot);

                var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                textStack.Children.Add(new TextBlock
                {
                    Text = st.Name,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF8)),
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold
                });
                textStack.Children.Add(new TextBlock
                {
                    Text = st.Detail,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0x96, 0xA4)),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                Grid.SetColumn(textStack, 1);
                grid.Children.Add(textStack);

                var badge = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2, 7, 2),
                    Background = new SolidColorBrush(Color.FromArgb(0x22, dotColor.R, dotColor.G, dotColor.B)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = st.IsOk
                            ? (IsEn ? "OK" : "正常")
                            : st.IsWarning
                                ? (IsEn ? "Warn" : "待處理")
                                : (IsEn ? "Missing" : "缺失"),
                        Foreground = new SolidColorBrush(dotColor),
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold
                    }
                };
                Grid.SetColumn(badge, 2);
                grid.Children.Add(badge);

                card.Child = grid;
                ItemsPanel.Children.Add(card);
            }

            if (anyIssue)
            {
                TxtSubtitle.Text = IsEn
                    ? "Some components are missing or stopped — click Install / Repair All."
                    : "偵測到缺少元件或服務未啟動，可點擊「一鍵安裝 / 修復」自動處理。";
            }
            else
            {
                TxtSubtitle.Text = IsEn
                    ? "All components and local services are ready."
                    : "所有必要元件與本機服務皆已就緒。";
            }
        }

        private void SetBusy(bool busy, string? message)
        {
            _isBusy = busy;
            BtnRepairAll.IsEnabled = !busy;
            BtnRecheck.IsEnabled = !busy;
            RepairProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (!string.IsNullOrWhiteSpace(message))
            {
                TxtProgress.Text = message;
                TxtProgress.Visibility = Visibility.Visible;
            }
            else if (!busy)
            {
                TxtProgress.Visibility = Visibility.Collapsed;
            }
        }

        private async void BtnRecheck_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            await RunCheckAsync();
        }

        private async void BtnRepairAll_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true, IsEn ? "Starting automatic repair…" : "開始執行自動安裝與修復…");

            var progress = new Progress<string>(msg =>
            {
                TxtProgress.Text = msg;
                TxtProgress.Visibility = Visibility.Visible;
            });

            try
            {
                await DependencyService.InstallOrRepairAllAsync(_settings, _installer, progress);
                var updated = await DependencyService.CheckAllAsync(_settings, _installer);
                RenderStatuses(updated);
                _onRepaired?.Invoke();

                if (!DependencyService.HasMissingOrFailed(updated))
                {
                    TxtProgress.Text = IsEn ? "All checks passed!" : "修復完成，所有項目皆已正常！";
                    TxtProgress.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                _isBusy = false;
                BtnRepairAll.IsEnabled = true;
                BtnRecheck.IsEnabled = true;
                RepairProgress.Visibility = Visibility.Collapsed;
            }
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140));
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
        }
    }
}
