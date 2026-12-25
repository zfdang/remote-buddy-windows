// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RemoteBuddy.App.Resources;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Views.Controls;

public partial class RemoteMappingCanvasControl : UserControl
{
    private const double CardHeight = 68;

    private static Brush CardDefaultBg => UiTheme.Brush("#27292E");
    private static Brush CardSelectedBg => UiTheme.Brush("#28007ACC");
    private static Brush CardActiveBg => UiTheme.Brush("#30FF9F43");
    private static Brush CardDefaultBorder => UiTheme.Brush("#3D4149");
    private static Brush CardSelectedBorder => UiTheme.Brush("#3399FF");
    private static Brush CardActiveBorder => UiTheme.Brush("#FF9F43");
    private static Brush ChipDefaultBg => UiTheme.Brush("#1D1F24");
    private static Brush ChipSelectedBg => UiTheme.Brush("#38007ACC");
    private static Brush ChipSelectedBorder => UiTheme.Brush("#4DA6FF");
    private static Brush LineDefaultBrush => UiTheme.Brush("#888A92A0");
    private static Brush LineSelectedBrush => UiTheme.Brush("#3399FF");
    private static Brush AnchorActiveBrush => UiTheme.Brush("#FF9F43");
    private static Brush PrimaryText => UiTheme.Brush("#FFFFFF");
    private static Brush SecondaryText => UiTheme.Brush("#A6ADB9");
    private static Brush VoiceBadgeBg => UiTheme.Brush("#2A8A92A0");
    private static Brush VoiceBadgeActiveBg => UiTheme.Brush("#35FF9F43");

    private static Brush AppOverrideBorder => UiTheme.Brush("#AB94FF");
    private static Brush AppOverrideBackground => UiTheme.Brush("#372951");

    private static readonly HashSet<ButtonTrigger> EmptyTriggerSet = new();
    private static readonly ButtonTrigger[] AllTriggers = Enum.GetValues<ButtonTrigger>();

    private readonly record struct CanvasRenderKey(
        string DeviceId,
        RemoteModelType Model,
        double CanvasWidth,
        double DpiScale,
        int MappingRevision,
        string? ScopeIdentity,
        RemoteButton SelectedButton,
        RemoteButton? EditingButton,
        ButtonTrigger? EditingTrigger,
        bool IsVoiceActive,
        string ActiveButtonsSignature,
        string LanguageCode);

    private MappingViewModel? _vm;
    private readonly Dictionary<(RemoteModelType Model, int DecodeWidth), BitmapImage> _illustrationCache = new();
    private CanvasRenderKey? _lastRenderKey;
    private bool _rebuildScheduled;
    private bool _forceRebuild;

    internal bool DeferBuildUntilLoaded { get; set; }
    internal int RebuildCountForTest { get; private set; }

    public RemoteMappingCanvasControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnSizeChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachViewModel();
        AttachViewModel(DataContext as MappingViewModel);
        _lastRenderKey = null;
        _forceRebuild = true;

        if (DataContext == null)
        {
            _rebuildScheduled = false;
            RootCanvas.Children.Clear();
            _illustrationCache.Clear();
            return;
        }

        if (DeferBuildUntilLoaded && !IsLoaded)
        {
            return;
        }

        if (IsLoaded)
        {
            ScheduleRebuild();
        }
        else
        {
            RebuildCanvasIfNeeded();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as MappingViewModel);
        if (ActualWidth > 200)
        {
            RebuildCanvasIfNeeded();
        }
        else
        {
            ScheduleRebuild();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachViewModel();
        _rebuildScheduled = false;
        if (DataContext == null)
        {
            RootCanvas.Children.Clear();
            _illustrationCache.Clear();
            _lastRenderKey = null;
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsLoaded)
        {
            ScheduleRebuild();
        }
    }

    private void AttachViewModel(MappingViewModel? vm)
    {
        if (vm == null || ReferenceEquals(_vm, vm)) return;
        _vm = vm;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.CanvasStateChanged += OnCanvasStateChanged;
    }

    private void DetachViewModel()
    {
        if (_vm == null) return;
        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm.CanvasStateChanged -= OnCanvasStateChanged;
        _vm = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MappingViewModel.SelectedDevice) or
            nameof(MappingViewModel.SelectedMapping) or
            nameof(MappingViewModel.EditingButton) or
            nameof(MappingViewModel.EditingTrigger) or
            nameof(MappingViewModel.MappingRevision) or
            nameof(MappingViewModel.IsVoiceActive))
        {
            if (IsLoaded)
            {
                ScheduleRebuild();
            }
            else if (!DeferBuildUntilLoaded)
            {
                RebuildCanvasIfNeeded();
            }
        }
    }

    private void OnCanvasStateChanged()
    {
        _forceRebuild = true;
        if (IsLoaded)
        {
            ScheduleRebuild();
        }
        else if (!DeferBuildUntilLoaded)
        {
            RebuildCanvasIfNeeded();
        }
    }

    private void ScheduleRebuild()
    {
        if (_rebuildScheduled || Dispatcher.HasShutdownStarted) return;
        _rebuildScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _rebuildScheduled = false;
            if (!IsLoaded || DataContext == null) return;
            RebuildCanvasIfNeeded();
        });
    }

    private void RebuildCanvasIfNeeded()
    {
        if (_vm?.SelectedDevice == null)
        {
            RootCanvas.Children.Clear();
            _lastRenderKey = null;
            _forceRebuild = false;
            return;
        }

        var device = _vm.SelectedDevice;
        double canvasWidth = Math.Round(ActualWidth > 200 ? ActualWidth : 780, 1);
        double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (double.IsNaN(dpiScale) || dpiScale <= 0) dpiScale = 1.0;
        dpiScale = Math.Round(dpiScale, 3);

        var activeButtons = _vm.ActiveButtons;
        string activeButtonsSignature = activeButtons.Count > 0
            ? string.Join(",", activeButtons.Select(static b => (int)b).OrderBy(static v => v))
            : string.Empty;

        var key = new CanvasRenderKey(
            device.Id,
            device.ModelType,
            canvasWidth,
            dpiScale,
            _vm.MappingRevision,
            _vm.ApplicationMappingIdentity,
            _vm.SelectedMapping?.Button ?? RemoteButton.Ok,
            _vm.EditingButton,
            _vm.EditingTrigger,
            _vm.IsVoiceActive,
            activeButtonsSignature,
            AppLocalization.EffectiveLanguage);

        if (!_forceRebuild && _lastRenderKey.HasValue && _lastRenderKey.Value == key && RootCanvas.Children.Count > 0)
        {
            return;
        }

        _forceRebuild = false;
        _lastRenderKey = key;
        RebuildCanvas(canvasWidth);
    }

    private void RebuildCanvas(double canvasWidth)
    {
        RootCanvas.Children.Clear();
        if (_vm?.SelectedDevice == null) return;

        RebuildCountForTest++;
        var model = _vm.SelectedDevice.ModelType;
        double canvasHeight = RemoteMappingLayout.GetCanvasHeight(model);
        var remoteSize = RemoteMappingLayout.GetRemoteSize(model);
        double cardWidth = RemoteMappingLayout.GetCardWidth(canvasWidth, remoteSize);

        RootCanvas.Height = canvasHeight;
        Height = canvasHeight;

        var selectedButton = _vm.SelectedMapping?.Button ?? RemoteButton.Ok;
        var activeButtons = _vm.ActiveButtons;
        bool voiceActive = _vm.IsVoiceActive;

        // 1. Center remote illustration
        double remoteLeft = canvasWidth / 2.0 - remoteSize.Width / 2.0;
        double remoteTop = canvasHeight / 2.0 - remoteSize.Height / 2.0;
        var imageBorder = new Border
        {
            Width = remoteSize.Width,
            Height = remoteSize.Height,
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            Child = new Image
            {
                Source = GetIllustration(model, remoteSize.Width),
                Stretch = Stretch.Uniform
            }
        };
        Canvas.SetLeft(imageBorder, remoteLeft);
        Canvas.SetTop(imageBorder, remoteTop);
        RootCanvas.Children.Add(imageBorder);

        // 2. Bezier connection lines & arrowheads
        var placements = RemoteMappingLayout.GetPlacements(model);
        foreach (var placement in placements)
        {
            var start = RemoteMappingLayout.GetRemotePoint(placement.Anchor, canvasWidth, canvasHeight, remoteSize);
            var end = RemoteMappingLayout.GetCardEdgePoint(placement.Side, placement.TargetY, canvasWidth, canvasHeight, cardWidth);
            bool isSelected = selectedButton == placement.Button;
            bool isActive = activeButtons.Contains(placement.Button);
            DrawConnection(start, end, placement.Side, isSelected, isActive);
        }

        var voice = RemoteMappingLayout.GetVoicePlacement(model);
        var voiceStart = RemoteMappingLayout.GetRemotePoint(voice.Anchor, canvasWidth, canvasHeight, remoteSize);
        var voiceEnd = RemoteMappingLayout.GetCardEdgePoint(voice.Side, voice.TargetY, canvasWidth, canvasHeight, cardWidth);
        DrawConnection(voiceStart, voiceEnd, voice.Side, voiceActive, voiceActive);

        // 3. Button cards
        foreach (var placement in placements)
        {
            var card = BuildButtonCard(placement.Button, cardWidth, selectedButton == placement.Button, activeButtons.Contains(placement.Button));
            double left = placement.Side == RemoteMappingSide.Left ? 0 : canvasWidth - cardWidth;
            double top = canvasHeight * placement.TargetY - CardHeight / 2.0;
            Canvas.SetLeft(card, left);
            Canvas.SetTop(card, top);
            RootCanvas.Children.Add(card);
        }

        // 4. Voice card
        var voiceCard = BuildVoiceCard(cardWidth, voiceActive);
        double voiceLeft = voice.Side == RemoteMappingSide.Left ? 0 : canvasWidth - cardWidth;
        double voiceTop = canvasHeight * voice.TargetY - CardHeight / 2.0;
        Canvas.SetLeft(voiceCard, voiceLeft);
        Canvas.SetTop(voiceCard, voiceTop);
        RootCanvas.Children.Add(voiceCard);
    }

    private BitmapImage GetIllustration(RemoteModelType model, double displayWidth)
    {
        double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (double.IsNaN(dpiScale) || dpiScale <= 0) dpiScale = 1.0;
        int decodeWidth = Math.Max(160, (int)Math.Ceiling(displayWidth * dpiScale));
        var key = (model, decodeWidth);
        if (_illustrationCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri(RemoteMappingLayout.GetIllustrationUri(model));
        bitmap.DecodePixelWidth = decodeWidth;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.EndInit();
        bitmap.Freeze();
        _illustrationCache[key] = bitmap;
        return bitmap;
    }

    private void DrawConnection(Point start, Point end, RemoteMappingSide side, bool selected, bool showsAnchor)
    {
        var arrowTip = RemoteMappingLayout.GetArrowTip(end, side);
        var (c1, c2) = RemoteMappingLayout.GetControlPoints(start, arrowTip, side);
        Brush strokeBrush = showsAnchor ? AnchorActiveBrush : (selected ? LineSelectedBrush : LineDefaultBrush);

        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new BezierSegment(c1, c2, arrowTip, isStroked: true));
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);

        var path = new Path
        {
            Data = geometry,
            Stroke = strokeBrush,
            StrokeThickness = (selected || showsAnchor) ? 1.7 : 1.1,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        RootCanvas.Children.Add(path);

        if (showsAnchor)
        {
            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = AnchorActiveBrush,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, start.X - 4);
            Canvas.SetTop(dot, start.Y - 4);
            RootCanvas.Children.Add(dot);
        }

        double dir = side == RemoteMappingSide.Left ? -1 : 1;
        var arrow = new Polygon
        {
            Fill = strokeBrush,
            IsHitTestVisible = false,
            Points =
            [
                arrowTip,
                new Point(arrowTip.X - dir * 6, arrowTip.Y - 4),
                new Point(arrowTip.X - dir * 6, arrowTip.Y + 4)
            ]
        };
        RootCanvas.Children.Add(arrow);
    }

    private Border BuildButtonCard(RemoteButton button, double width, bool selected, bool active)
    {
        HashSet<ButtonTrigger> changed = EmptyTriggerSet;
        if (_vm?.IsApplicationMapping == true)
        {
            foreach (var trigger in AllTriggers)
            {
                if (_vm.DiffersFromDefaultMapping(button, trigger))
                {
                    if (ReferenceEquals(changed, EmptyTriggerSet)) changed = new HashSet<ButtonTrigger>();
                    changed.Add(trigger);
                }
            }
        }
        bool hasOverride = changed.Count > 0;
        var border = new Border
        {
            Width = width,
            Height = CardHeight,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 6, 9, 6),
            Background = active ? CardActiveBg : selected ? CardSelectedBg : hasOverride ? AppOverrideBackground : CardDefaultBg,
            BorderBrush = active ? CardActiveBorder : selected ? CardSelectedBorder : hasOverride ? AppOverrideBorder : CardDefaultBorder,
            BorderThickness = new Thickness(active || selected || hasOverride ? 1.5 : 1),
            Cursor = Cursors.Hand
        };
        AutomationProperties.SetName(border, MappingItemViewModel.GetButtonDisplayName(button));
        border.MouseLeftButtonDown += (_, _) => _vm?.SelectButton(button);

        var root = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        header.Children.Add(new TextBlock
        {
            Text = GetButtonGlyph(button),
            FontSize = 12,
            Foreground = active ? AnchorActiveBrush : (selected ? ChipSelectedBorder : SecondaryText),
            Width = 18,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (hasOverride)
        {
            var marker = new Ellipse
            {
                Width = 7, Height = 7, Margin = new Thickness(5, 0, 2, 0),
                Fill = AppOverrideBorder, VerticalAlignment = VerticalAlignment.Center,
                ToolTip = AppLocalization.Get("Canvas_OverrideTip")
            };
            DockPanel.SetDock(marker, Dock.Right);
            header.Children.Add(marker);
        }
        header.Children.Add(new TextBlock
        {
            Text = MappingItemViewModel.GetButtonDisplayName(button),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryText,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        var triggersGrid = new Grid();
        triggersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        triggersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        triggersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        triggersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        triggersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        bool singleClickOnly = _vm?.IsSingleClickOnlyButton(button) == true;
        var orderedTriggers = new[]
        {
            (Trigger: ButtonTrigger.SingleClick, Title: AppLocalization.Get("Trigger_Single"), Col: 0),
            (Trigger: ButtonTrigger.DoubleClick, Title: AppLocalization.Get("Trigger_Double"), Col: 2),
            (Trigger: ButtonTrigger.LongPress, Title: AppLocalization.Get("Trigger_Long"), Col: 4)
        }.Where(t => !singleClickOnly || t.Trigger == ButtonTrigger.SingleClick);

        string notSetText = AppLocalization.Get("Action_NotSet");
        string systemManagedText = AppLocalization.Get("Action_SystemManaged");
        string unsupportedText = AppLocalization.Get("Action_Unsupported");
        foreach (var (trigger, title, col) in orderedTriggers)
        {
            bool canEdit = _vm?.CanEditGesture(button, trigger) ?? true;
            bool isEditingThis = _vm?.EditingButton == button && _vm?.EditingTrigger == trigger;
            string summary = _vm?.GetActionSummary(button, trigger) ?? notSetText;
            string detailed = _vm?.GetActionSummary(button, trigger, detailed: true) ?? summary;
            bool isMutedSummary = summary == notSetText || summary == "—" ||
                summary == systemManagedText || summary == unsupportedText;

            var chipBtn = new Button
            {
                Padding = new Thickness(4, 3, 4, 3),
                Background = isEditingThis ? ChipSelectedBg : changed.Contains(trigger) ? AppOverrideBackground : ChipDefaultBg,
                BorderBrush = isEditingThis ? ChipSelectedBorder : Brushes.Transparent,
                BorderThickness = new Thickness(isEditingThis ? 1 : 0),
                IsEnabled = canEdit,
                Opacity = canEdit ? 1.0 : 0.45,
                Cursor = canEdit ? Cursors.Hand : Cursors.Arrow,
                ToolTip = $"{MappingItemViewModel.GetButtonDisplayName(button)} · {title}\n{detailed}" +
                    (changed.Contains(trigger) ? "\n" + AppLocalization.Get("Canvas_DiffersFromDefault") : string.Empty)
            };
            AutomationProperties.SetName(chipBtn, $"{MappingItemViewModel.GetButtonDisplayName(button)} · {title}: {detailed}");
            chipBtn.Click += (_, e) =>
            {
                e.Handled = true;
                _vm?.BeginEdit(button, trigger);
            };

            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 10.5,
                Foreground = SecondaryText,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            stack.Children.Add(new TextBlock
            {
                Text = summary,
                FontSize = 11,
                FontWeight = !isMutedSummary ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = changed.Contains(trigger) ? AppOverrideBorder : isMutedSummary ? SecondaryText : PrimaryText,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(40, (width - 36) / 3.0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            chipBtn.Content = stack;
            Grid.SetColumn(chipBtn, singleClickOnly ? 0 : col);
            if (singleClickOnly) Grid.SetColumnSpan(chipBtn, 5);
            triggersGrid.Children.Add(chipBtn);
        }

        root.Children.Add(triggersGrid);
        border.Child = root;
        return border;
    }

    private Border BuildVoiceCard(double width, bool voiceActive)
    {
        var border = new Border
        {
            Width = width,
            Height = CardHeight,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 6, 9, 6),
            Background = voiceActive ? CardActiveBg : CardDefaultBg,
            BorderBrush = voiceActive ? CardActiveBorder : CardDefaultBorder,
            BorderThickness = new Thickness(voiceActive ? 1.5 : 1),
            Cursor = Cursors.Hand
        };
        AutomationProperties.SetName(border, AppLocalization.Get("Onboarding_Key_Voice"));
        border.MouseLeftButtonDown += (_, _) => _vm?.OpenVoiceIntegrationCommand.Execute(null);

        var root = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var badge = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 2, 7, 2),
            Background = voiceActive ? VoiceBadgeActiveBg : VoiceBadgeBg,
            Child = new TextBlock
            {
                Text = AppLocalization.Get("Canvas_VoiceBadge"),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = voiceActive ? AnchorActiveBrush : SecondaryText
            }
        };
        DockPanel.SetDock(badge, Dock.Right);
        header.Children.Add(badge);

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "🎙️",
            FontSize = 12,
            Width = 18,
            VerticalAlignment = VerticalAlignment.Center
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = AppLocalization.Get("Onboarding_Key_Voice"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryText,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(titleStack);
        root.Children.Add(header);

        root.Children.Add(new TextBlock
        {
            Text = AppLocalization.Get("Canvas_VoiceDesc"),
            FontSize = 11,
            Foreground = SecondaryText,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        border.Child = root;
        return border;
    }

    private static string GetButtonGlyph(RemoteButton button) => button switch
    {
        RemoteButton.Power => "⏻",
        RemoteButton.Up => "⌃",
        RemoteButton.Down => "⌄",
        RemoteButton.Left => "‹",
        RemoteButton.Right => "›",
        RemoteButton.Ok => "◎",
        RemoteButton.Back => "↩",
        RemoteButton.Home => "⌂",
        RemoteButton.Menu => "≡",
        RemoteButton.VolumeUp => "🔊",
        RemoteButton.VolumeDown => "🔉",
        RemoteButton.LiveTv => "📺",
        RemoteButton.Mute => "🔇",
        RemoteButton.YouTube => "▶",
        RemoteButton.Netflix => "N",
        RemoteButton.Input => "⏏",
        RemoteButton.Custom => "★",
        RemoteButton.PlayPause => "⏯",
        RemoteButton.PageUp => "⇞",
        RemoteButton.PageDown => "⇟",
        RemoteButton.Delete => "⌫",
        _ => "•"
    };
}
