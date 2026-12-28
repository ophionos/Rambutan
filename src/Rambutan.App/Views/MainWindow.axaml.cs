using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Rambutan.App.Controls;
using Rambutan.App.Localization;
using Rambutan.App.Services;
using Rambutan.App.ViewModels;
using Rambutan.Core.Layout;
using Rambutan.Core.Local;

namespace Rambutan.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        FollowFileDrops();

        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.Session.SignInRequested += () => _ = ShowSignInAsync(vm.Session);
                // Coming back to the app is when a stale session gets re-checked.
                Activated += (_, _) => _ = vm.Session.OnActivatedAsync();
                vm.Actions.PlaylistPicker = async options =>
                    await new PlaylistPickDialog(options).ShowDialog<PlaylistPickResult?>(this);
                vm.Actions.TextPrompt = async (title, initial) =>
                    await new TextPromptDialog(title, initial).ShowDialog<string?>(this);
                vm.Actions.Confirm = async message =>
                    await new ConfirmDialog(message).ShowDialog<bool>(this);
                if (vm.Profiles is { } profiles)
                    profiles.ManageRequested += () => _ = ShowProfilesAsync(profiles);
                vm.NowPlaying.Lyrics.OpenEditor = editor =>
                    new LyricsEditorDialog(editor).ShowDialog(this);
                vm.Actions.CopyToClipboard = text =>
                    Clipboard?.SetTextAsync(text) ?? System.Threading.Tasks.Task.CompletedTask;
                vm.OpenFilesRequested += () => _ = PickFilesToOpenAsync(vm);

                QueueFollow.Attach(QueueList, QueuePane, vm.QueuePanel);
                FollowQueueOver(vm);
                HistoryButtons.Attach(this, vm.Navigation);
                FocusMemory.Attach(this, PageHost, vm.Navigation);
                // The Search page has its own field: the title bar's hides there.
                vm.Navigation.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(NavigationService.Current))
                        FitTitleSearch();
                };
                FitTitleSearch();

                if (vm.IsMiniPlayer)
                    ApplyMiniPlayer(true);
                vm.NowPlaying.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(NowPlayingViewModel.IsFullscreen))
                        ApplyStageFullscreen(vm.NowPlaying.IsFullscreen);
                };
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainViewModel.IsMiniPlayer))
                        ApplyMiniPlayer(vm.IsMiniPlayer);
                    else if (_isMini) // A strip that says something else may need another line.
                        PostFitMiniHeight();
                };
            }
        };
        Opened += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                vm.CanPin = !WaylandToplevel.IsWayland(this);
        };

        // Recomputed, not bound: maximizing and tiling change the decorations' edges.
        void FitShell() => Shell.Margin = ShellMargin.For(
            OffScreenMargin, WindowDecorationMargin, ExtendClientAreaTitleBarHeightHint);
        PropertyChanged += (_, e) =>
        {
            if (e.Property == OffScreenMarginProperty || e.Property == WindowDecorationMarginProperty)
            {
                FitShell();
                if (_isMini)
                    PostFitMiniHeight();
            }
            else if (e.Property == ClientSizeProperty)
            {
                FitQueue();
                HoldMinWidth();
                HoldMinHeight();
                // The status strip wraps by width.
                if (_isMini && Math.Abs(e.GetOldValue<Size>().Width - e.GetNewValue<Size>().Width) > 0.5)
                    PostFitMiniHeight();
            }
            else if (e.Property == WindowStateProperty)
            {
                OnWindowStateChanged(e.GetOldValue<WindowState>(), e.GetNewValue<WindowState>());
            }
        };
        FitShell();

        // Custom title bar: drag to move, double-click to toggle maximize. Not
        // from the search field: a press there places the caret or selects a word.
        TitleBar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || IsInTitleSearch(e.Source))
                return;

            if (e.ClickCount == 2)
                WindowState = WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
            else
                BeginMoveDrag(e);
        };
        FollowTitleSearch();
        // Tunnel: a text field takes Left and Right for its caret, and a list for its
        // selection, Alt or not.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { KeyModifiers: KeyModifiers.Alt, Key: Key.Left or Key.Right })
                OnKeyDown(e);
        }, RoutingStrategies.Tunnel);
        // The mini player has no title bar: the bar itself moves the window.
        // Its buttons, links and sliders take their own presses first.
        PlayerBar.PointerPressed += (_, e) =>
        {
            if (_isMini && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        MiniCloseButton.Click += (_, _) => Close();

        // Seek on release; while pressed, the VM stops pushing positions. The
        // handlers live on the panel (its full height hit-tests, the slider's own
        // strip does not cover the drawn line) and the target always derives from
        // the pointer, never Slider.Value — a plain click can release before the
        // slider's own value settles.
        SeekArea.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (DataContext is MainViewModel vm && PositionSlider.IsEnabled)
            {
                vm.Player.IsSeeking = true;
                PositionSlider.Value = SeekTarget(e.GetPosition(SeekArea).X);
            }
        }, handledEventsToo: true);

        SeekArea.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (DataContext is MainViewModel { Player.IsSeeking: true } &&
                e.GetCurrentPoint(SeekArea).Properties.IsLeftButtonPressed)
            {
                PositionSlider.Value = SeekTarget(e.GetPosition(SeekArea).X);
            }
        }, handledEventsToo: true);

        // The played-range line is drawn by SeekFill, not the slider (the
        // slider template's own fill can't be kept aligned with the panel-drawn
        // track). Width follows value/duration — including thumb drags, where
        // the slider value moves while the VM holds its position.
        PositionSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty || e.Property == Slider.MaximumProperty)
                UpdateSeekFill();
        };
        SeekArea.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                UpdateSeekFill();
        };
        // The bar resized, or the identity appeared (it is hidden with nothing loaded).
        PlayerBarGrid.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                FitSeekArea();
        };
        // The compact bar's flyouts: Save opens the playlist picker, so its flyout
        // closes first; the volume flyout starts on its slider, so arrows work at once.
        BarMoreSave.Click += (_, _) => BarMoreButton.Flyout?.Hide();
        VolumeButton.Flyout!.Opened += (_, _) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => VolumeFlyoutSlider.Focus(),
                Avalonia.Threading.DispatcherPriority.Loaded);
        ChoiceMenu.Attach(SpeedButton, () => Listening?.SpeedChoices() ?? []);
        ChoiceMenu.Attach(ChaptersButton, () => Listening?.ChapterChoices() ?? []);
        ChoiceMenu.Attach(SleepButton, () => Listening?.SleepChoices() ?? []);
        // The window resized, the Sign in button came or went, or the text size changed.
        foreach (var part in new Control[] { Sidebar, SidebarNav, SidebarAccount })
            part.PropertyChanged += (_, e) =>
            {
                if (e.Property == BoundsProperty)
                {
                    FitSidebar();
                    FitQueue();
                }
            };
        // Another track: a long title takes room from the seek line. Not
        // before the bar's first layout, whose parts aren't measured yet.
        BarTitle.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty && PlayerBarGrid.Bounds.Width > 0)
                FitSeekArea();
        };
        // Bounds, not IsVisible: by the time they change, the identity has been measured.
        BarIdentityActions.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                FitSeekArea();
        };
        // Speech hides them, and a hidden part keeps its bounds.
        BarIdentityActions.Classes.CollectionChanged += (_, _) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(FitSeekArea, Avalonia.Threading.DispatcherPriority.Loaded);
        // Speech has a chapters button once its chapters are known. The fit needs its
        // new size, which the next layout measures.
        ChaptersButton.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
                Avalonia.Threading.Dispatcher.UIThread.Post(FitSeekArea, Avalonia.Threading.DispatcherPriority.Loaded);
        };
        // A time got another digit: the zones keep their size then, and only their
        // content outgrows them.
        foreach (var part in new Control[] { SeekRow.Children[0], SeekRow.Children[2] })
            part.PropertyChanged += (_, e) =>
            {
                if (e.Property == BoundsProperty && PlayerBarGrid.Bounds.Width > 0 &&
                    e.GetOldValue<Rect>().Width != e.GetNewValue<Rect>().Width)
                    FitSeekArea();
            };
        // The mini player's buttons came, or the pin's label changed its width.
        BarModes.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty && _isMini)
                FitSeekArea();
        };

        SeekArea.AddHandler(PointerReleasedEvent, async (_, e) =>
        {
            if (DataContext is MainViewModel { Player.IsSeeking: true } vm)
            {
                var target = SeekTarget(e.GetPosition(SeekArea).X);
                vm.Player.IsSeeking = false;
                try
                {
                    await vm.Player.SeekToAsync(target);
                }
                catch
                {
                    // async void event handler: a failed seek must not crash the app.
                }
            }
        }, handledEventsToo: true);
    }

    private ListeningViewModel? Listening => (DataContext as MainViewModel)?.Player.Listening;

    // Widths of the parts that fold away in a compact bar, as last measured while
    // shown: a hidden control measures to nothing. The fit needs both bars' sizes
    // whichever one shows, so it can't flip back and forth on its own.
    private double _fullActionsWidth, _moreWidth, _volumeSliderWidth, _timeLabelsWidth;
    private PlayerBarFit _barFit = PlayerBarFit.Full;

    /// <summary>The window's minimum width: the compact bar with its seek line at
    /// the floor. Only grows.</summary>
    internal double BarMinWidth { get; private set; }

    internal PlayerBarFit BarFit => _barFit;

    /// <summary>Picks the full, compact or narrow bar (<see cref="PlayerBarLayout"/>)
    /// and narrows the seek line so the side zones keep what they need. The identity
    /// counts while it is hidden too, so the first track doesn't change the fit.</summary>
    private void FitSeekArea()
    {
        // Hidden in the fullscreen visualizer: its parts measure to nothing.
        if (_isStageFullscreen)
            return;
        if (_isMini)
        {
            FitMiniBar();
            return;
        }

        // Hidden with nothing loaded, the identity isn't measured by layout; its
        // artwork and actions are, measured here, since their size never changes.
        var artwork = BarIdentity.Children[0];
        if (!BarIdentity.IsVisible)
        {
            artwork.Measure(Size.Infinity);
            BarIdentityActions.Measure(Size.Infinity);
        }
        var isSpeech = BarIdentityActions.Classes.Contains("speech");
        if (BarFullActions.IsVisible && !isSpeech)
            _fullActionsWidth = BarFullActions.DesiredSize.Width;
        if (BarMoreButton.IsVisible)
            _moreWidth = BarMoreButton.DesiredSize.Width;
        else if (_moreWidth == 0)
            _moreWidth = SaveButton.DesiredSize.Width; // the same icon button, until More has shown
        if (VolumeSlider.IsVisible)
            _volumeSliderWidth = VolumeSlider.DesiredSize.Width + VolumeSlider.Margin.Left + VolumeSlider.Margin.Right;
        // The labels themselves: the row's own size can still hold the seek line's
        // previous width, which for a pass counted it as time labels.
        if (!SeekRow.Classes.Contains("timesUnder"))
            _timeLabelsWidth = SeekRow.Children[0].DesiredSize.Width + SeekRow.Children[2].DesiredSize.Width;

        // The mute and volume buttons are the same size, so the modes differ by the slider.
        // Its buttons' own sizes: the row's stops at the room it was given, so one more
        // button in a full row would go unseen here and off the window.
        var modes = BarModes.Children.Where(c => c.IsVisible).ToList();
        var modesWidth = modes.Sum(c => c.DesiredSize.Width) + BarModes.Spacing * Math.Max(0, modes.Count - 1);
        var compactModes = modesWidth - (VolumeSlider.IsVisible ? _volumeSliderWidth : 0);
        var identityRest = artwork.DesiredSize.Width + 2 * BarIdentity.ColumnSpacing + BarIdentity.Margin.Right;
        var besideTitle = isSpeech ? PlayerBarLayout.SpeechTitleExtra : _fullActionsWidth;
        var fullSide = Math.Max(identityRest + PlayerBarLayout.MinTitleWidth + besideTitle,
                                compactModes + _volumeSliderWidth);
        var compactSide = Math.Max(identityRest + PlayerBarLayout.CompactTitleWidth + _moreWidth, compactModes);

        var barWidth = PlayerBarGrid.Bounds.Width;
        SetBarFit(PlayerBarLayout.Fit(barWidth, fullSide, compactSide, _timeLabelsWidth));
        // The title column's width follows the bar, not the title, so the rating
        // buttons beside it stay where they are from track to track.
        var textWidth = PlayerBarLayout.IdentityTextWidth(barWidth, fullSide, _timeLabelsWidth, _barFit);
        BarIdentityText.Width = textWidth ?? double.NaN;
        var titledSide = Math.Max(fullSide, identityRest + (textWidth ?? PlayerBarLayout.MinTitleWidth) + besideTitle);
        var width = _barFit switch
        {
            PlayerBarFit.Full => PlayerBarLayout.SeekWidth(barWidth, titledSide, _timeLabelsWidth),
            PlayerBarFit.Compact => PlayerBarLayout.SeekWidth(barWidth, compactSide, _timeLabelsWidth),
            // Below the compact bar's floor: the line stays there, and what the
            // times gave up by moving under it goes to the title.
            _ => PlayerBarLayout.MinSeekWidth,
        };
        if (Math.Abs(width - SeekArea.Width) > 0.5)
            SeekArea.Width = width;
        // Speech has no rating buttons for the title to leave room for.
        if (_barFit == PlayerBarFit.Full && isSpeech)
            BarIdentityText.Width = Math.Max(PlayerBarLayout.MinTitleWidth, (barWidth - width - _timeLabelsWidth) / 2 - identityRest);

        var minWidth = Math.Ceiling(PlayerBarLayout.MinBarWidth(compactSide, _timeLabelsWidth) +
                                    PlayerBarGrid.Margin.Left + PlayerBarGrid.Margin.Right);
        if (minWidth > BarMinWidth)
        {
            BarMinWidth = minWidth;
            HoldMinWidth();
        }
    }

    /// <summary>The bar title's width untrimmed.</summary>
    private double TitleWidth()
    {
        if (string.IsNullOrEmpty(BarTitle.Text))
            return 0;
        using var layout = new TextLayout(BarTitle.Text,
            new Typeface(BarTitle.FontFamily, BarTitle.FontStyle, BarTitle.FontWeight), BarTitle.FontSize, null);
        return Math.Ceiling(layout.WidthIncludingTrailingWhitespace);
    }

    private void HoldMinWidth()
    {
        var min = PlayerBarLayout.HeldMinimum(ClientSize.Width, _isMini ? MiniMinWidth : BarMinWidth);
        if (Math.Abs(MinWidth - min) > 0.5)
            MinWidth = min;
    }

    /// <summary>The window's minimum height: the title bar, the player bar and the
    /// rest of the frame around the sidebar, plus the sidebar's whole nav list and
    /// account chip. Below it the list scrolls instead of running under the chip.</summary>
    internal double SidebarMinHeight { get; private set; }

    private void FitQueue()
    {
        if (_isMini || _isStageFullscreen || Sidebar.Bounds.Width <= 0 || DataContext is not MainViewModel vm)
            return;
        var hasRoom = QueuePaneFit.HasRoom(ClientSize.Width, Sidebar.Bounds.Width);
        vm.FitQueue(hasRoom);
        QueuePane.Width = QueuePaneFit.Width(ClientSize.Width, over: !hasRoom);
        // Over the page: the margin takes back all the width the pane asks of the
        // dock, so the page keeps its own.
        QueuePane.Margin = new Thickness(hasRoom ? 0 : -(QueuePane.Width + 8), 0, 8, 0);
        QueuePane.Background = (IBrush?)this.FindResource(hasRoom ? "Token.Brush.Surface.Panel" : "Token.Brush.Surface.Popup");
    }

    private InputElement? _focusBeforeQueue;

    /// <summary>The queue over the page is used like a menu: it takes the focus when it
    /// opens, and closes on Esc, on a press beside it and when the focus moves on to
    /// the page. The player bar stays usable beside it.</summary>
    private void FollowQueueOver(MainViewModel vm)
    {
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MainViewModel.IsQueueOver))
                return;
            if (vm.IsQueueOver)
            {
                _focusBeforeQueue = FocusManager?.GetFocusedElement() as InputElement;
                var how = HowFocused(_focusBeforeQueue);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (vm.IsQueueOver)
                        FocusQueue(how);
                }, Avalonia.Threading.DispatcherPriority.Loaded);
            }
            else
            {
                _focusBeforeQueue = null;
            }
        };
        QueueScrim.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            CloseQueueOver(vm, NavigationMethod.Unspecified);
        };
        ContentPanel.GotFocus += (_, _) => vm.CloseQueueOver();
        // The button goes with the last track up next, and the focus with it.
        QueueClear.Click += (_, _) => FocusQueue(HowFocused(QueueClear));

        // The ring shows for someone on the keyboard only.
        static NavigationMethod HowFocused(InputElement? control) =>
            control?.Classes.Contains(":focus-visible") == true ? NavigationMethod.Tab : NavigationMethod.Unspecified;
    }

    private void CloseQueueOver(MainViewModel vm, NavigationMethod how)
    {
        var back = _focusBeforeQueue;
        vm.CloseQueueOver();
        if (back is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
            back.Focus(how);
        else
            FocusPage();
    }

    private void FocusQueue(NavigationMethod how)
    {
        var index = (DataContext as MainViewModel)?.QueuePanel.Items.FirstOrDefault(i => i.IsCurrent)?.Index ?? -1;
        QueueList.SelectedIndex = index;
        if (index < 0 || QueueList.ContainerFromIndex(index)?.Focus(how) != true)
            QueueList.Focus(how);
    }

    private void FitSidebar()
    {
        // Hidden, the sidebar keeps the bounds it had in the full window.
        if (_isMini || _isStageFullscreen)
            return;
        var need = Sidebar.Padding.Top + Sidebar.Padding.Bottom +
                   SidebarNavScroll.Margin.Top + SidebarNavScroll.Margin.Bottom + SidebarNav.DesiredSize.Height +
                   SidebarAccount.Margin.Top + SidebarAccount.Margin.Bottom + SidebarAccount.DesiredSize.Height;
        // Back from the mini player, the first pass can see the sidebar's old
        // height in a window not grown yet; the pass after it has both right.
        var min = Math.Max(0, Math.Ceiling(ClientSize.Height - Sidebar.Bounds.Height + need));
        if (Math.Abs(min - SidebarMinHeight) <= 0.5)
            return;
        SidebarMinHeight = min;
        HoldMinHeight();
    }

    private void HoldMinHeight()
    {
        // The mini player's height is its content's (FitMiniHeight); the
        // fullscreen visualizer's is the screen's.
        if (_isMini || _isStageFullscreen)
            return;
        var min = PlayerBarLayout.HeldMinimum(ClientSize.Height, SidebarMinHeight);
        if (Math.Abs(MinHeight - min) > 0.5)
            MinHeight = min;
    }

    private bool _isMini;
    private WindowStatePersistence? _persistence;

    /// <summary>The window's minimum width as the mini player: its bar with the seek line at the floor.</summary>
    internal double MiniMinWidth { get; private set; }

    /// <summary>The mini player has no width of its own yet: it takes one from its
    /// minimum once the bar has been measured.</summary>
    private bool _miniAtMinimum;

    /// <summary>Takes over the window's bounds from the app, and puts the window
    /// in the mode the settings left it in: before it shows, so a start in the mini
    /// player doesn't open at full size first.</summary>
    internal void AttachPersistence(WindowStatePersistence persistence)
    {
        _persistence = persistence;
        // Attaching put the full window's bounds back: switch again, now with the mini player's.
        if (_isMini)
        {
            _isMini = false;
            ApplyMiniPlayer(true);
        }
    }

    /// <summary>Turns the window into the mini player or back. The page, Now
    /// Playing and the panels stay as they were underneath, only hidden (the
    /// <c>mini</c> class), and the full window's bounds are kept apart from the
    /// mini player's, so leaving puts the window back where it was.</summary>
    private void ApplyMiniPlayer(bool mini)
    {
        if (mini == _isMini)
            return;
        _isMini = mini;
        if (_persistence is not null)
            _persistence.Paused = true;
        try
        {
            if (mini)
            {
                WindowState = WindowState.Normal;
                // No caption buttons: they would take a third of the bar. The
                // bar has its own close, and the border still resizes.
                WindowDecorations = WindowDecorations.BorderOnly;
                MinWidth = 0;
                MinHeight = 0;
                _miniAtMinimum = _persistence?.RestoreMini() != true;
                PostFitMiniHeight();
            }
            else
            {
                BarMoreButton.Flyout?.Hide();
                VolumeButton.Flyout?.Hide();
                WindowDecorations = WindowDecorations.Full;
                MinHeight = 0;
                MaxHeight = double.PositiveInfinity;
                _persistence?.RestoreFull();
                // The full bar's fit starts again from the full bar.
                _barFit = PlayerBarFit.Narrow;
                SetBarFit(PlayerBarFit.Full);
                HoldMinWidth();
                HoldMinHeight();
            }
        }
        finally
        {
            if (_persistence is not null)
            {
                _persistence.IsMini = mini;
                _persistence.Paused = false;
            }
        }
    }

    /// <summary>The mini player's bar: the identity left, the transport and seek
    /// line centred, the volume button and the mini player's own buttons right.
    /// There is no full fit: rating, save, shuffle, repeat, lyrics and queue fold
    /// away, and the volume slider is behind its button. Below the window's
    /// minimum (a tiling window manager) the times move under the line.</summary>
    private void FitMiniBar()
    {
        // The first pass after the switch still holds the full bar's measures:
        // the volume slider, lyrics and queue in the modes' width.
        var measured = _barFit != PlayerBarFit.Full && BarModes.IsMeasureValid;
        if (!SeekRow.Classes.Contains("timesUnder"))
            _timeLabelsWidth = SeekRow.Children[0].DesiredSize.Width + SeekRow.Children[2].DesiredSize.Width;
        var artwork = BarIdentity.Children[0];
        if (!BarIdentity.IsVisible)
            artwork.Measure(Size.Infinity);
        var identityRest = artwork.DesiredSize.Width + 2 * BarIdentity.ColumnSpacing + BarIdentity.Margin.Right;
        var side = Math.Max(identityRest + PlayerBarLayout.CompactTitleWidth, BarModes.DesiredSize.Width);
        var barWidth = PlayerBarGrid.Bounds.Width;
        var fits = barWidth >= PlayerBarLayout.MinBarWidth(side, _timeLabelsWidth) - 0.5;
        SetBarFit(fits ? PlayerBarFit.Compact : PlayerBarFit.Narrow);
        // As in the full bar, a long title takes room from the seek line before it trims.
        var titledSide = Math.Max(side, identityRest + PlayerBarLayout.TitleRoom(TitleWidth()));
        var width = fits
            ? PlayerBarLayout.SeekWidth(barWidth, titledSide, _timeLabelsWidth, PlayerBarLayout.MiniMaxSeekWidth)
            : PlayerBarLayout.MinSeekWidth;
        BarIdentityText.Width = double.NaN;
        if (Math.Abs(width - SeekArea.Width) > 0.5)
            SeekArea.Width = width;

        MiniMinWidth = Math.Ceiling(PlayerBarLayout.MinBarWidth(side, _timeLabelsWidth) +
                                    PlayerBarGrid.Margin.Left + PlayerBarGrid.Margin.Right +
                                    Shell.Margin.Left + Shell.Margin.Right);
        if (_miniAtMinimum && measured && _timeLabelsWidth > 0)
        {
            _miniAtMinimum = false;
            // The title at the full bar's floor rather than the compact one's.
            Width = MiniMinWidth + 2 * (PlayerBarLayout.MinTitleWidth - PlayerBarLayout.CompactTitleWidth);
        }
        HoldMinWidth();
    }

    private bool _isStageFullscreen;

    /// <summary>The state the window had before it last went fullscreen, either
    /// way: its caption button (the whole app) or the visualizer's.</summary>
    private WindowState _beforeFullScreen = WindowState.Normal;

    /// <summary>Whether the window was fullscreen already (the whole app) when
    /// the visualizer took it: leaving puts the whole app back.</summary>
    private bool _wasFullScreen;

    /// <summary>Gives the window to the fullscreen visualizer, or takes it back.
    /// The frame folds away (the <c>stagefull</c> class); the page, the panels
    /// and their sizes stay as they were underneath.</summary>
    private void ApplyStageFullscreen(bool on)
    {
        if (on == _isStageFullscreen)
            return;
        _isStageFullscreen = on;
        if (on)
        {
            _wasFullScreen = WindowState == WindowState.FullScreen;
            BarMoreButton.Flyout?.Hide();
            VolumeButton.Flyout?.Hide();
            _contentMargin = ContentPanel.Margin;
            _contentCorners = ContentPanel.CornerRadius;
            ContentPanel.Margin = default;
            ContentPanel.CornerRadius = default;
            WindowState = WindowState.FullScreen;
        }
        else
        {
            ContentPanel.Margin = _contentMargin;
            ContentPanel.CornerRadius = _contentCorners;
            if (!_wasFullScreen && WindowState == WindowState.FullScreen)
                WindowState = _beforeFullScreen;
            // What was measured hidden is measured again.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                FitSidebar();
                FitSeekArea();
                HoldMinWidth();
                HoldMinHeight();
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private Thickness _contentMargin;
    private CornerRadius _contentCorners;

    /// <summary>Fullscreen can end outside the app (the window manager, a
    /// display change): the visualizer's fullscreen ends with it.</summary>
    private void OnWindowStateChanged(WindowState old, WindowState state)
    {
        if (state == WindowState.FullScreen && old != WindowState.FullScreen && old != WindowState.Minimized)
            _beforeFullScreen = old;
        if (_isStageFullscreen && LeftFullScreen(old, state) && DataContext is MainViewModel vm)
        {
            _wasFullScreen = true; // the window has already left; don't move it again
            vm.NowPlaying.IsFullscreen = false;
        }
    }

    /// <summary>Whether a window state change takes the window out of
    /// fullscreen. Only a change from fullscreen counts: on Wayland, asking for
    /// fullscreen first reports the old state again (Normal to Normal) until
    /// the compositor confirms it. Minimizing doesn't count either.</summary>
    internal static bool LeftFullScreen(WindowState old, WindowState state) =>
        old == WindowState.FullScreen && state is not (WindowState.FullScreen or WindowState.Minimized);

    /// <summary>Esc and F11 leave either fullscreen: the visualizer's first,
    /// then the whole app's, whose caption buttons are gone.</summary>
    private bool LeaveFullScreen(MainViewModel vm)
    {
        if (vm.NowPlaying.IsFullscreen)
        {
            vm.NowPlaying.IsFullscreen = false;
            return true;
        }
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _beforeFullScreen;
            return true;
        }
        return false;
    }

    private void PostFitMiniHeight() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(FitMiniHeight, Avalonia.Threading.DispatcherPriority.Loaded);

    /// <summary>Holds the mini player at its content's height: the bar, and the
    /// status strip above it while it has something to say. Measured here, not
    /// read from layout: a window held at the bar's height lays the strip out at nothing.</summary>
    private void FitMiniHeight()
    {
        if (!_isMini)
            return;
        StatusStrip.Measure(new Size(Math.Max(0, ClientSize.Width - Shell.Margin.Left - Shell.Margin.Right),
                                     double.PositiveInfinity));
        var height = Math.Ceiling(PlayerBar.Height + StatusStrip.DesiredSize.Height +
                                  Shell.Margin.Top + Shell.Margin.Bottom);
        if (Height == height && MinHeight == height && MaxHeight == height)
            return;
        MaxHeight = double.PositiveInfinity;
        MinHeight = height;
        Height = height;
        MaxHeight = height;
    }

    private void SetBarFit(PlayerBarFit fit)
    {
        if (fit == _barFit)
            return;
        _barFit = fit;
        var full = fit == PlayerBarFit.Full;
        BarFullActions.IsVisible = full;
        BarMoreButton.IsVisible = !full;
        MuteButton.IsVisible = full;
        VolumeSlider.IsVisible = full;
        VolumeButton.IsVisible = !full;
        SeekRow.Classes.Set("timesUnder", fit == PlayerBarFit.Narrow);
        if (full)
        {
            BarMoreButton.Flyout?.Hide();
            VolumeButton.Flyout?.Hide();
        }
    }

    private void UpdateSeekFill()
    {
        SeekFill.Width = PositionSlider.Maximum > 0
            ? SeekArea.Bounds.Width *
              Math.Clamp(PositionSlider.Value / PositionSlider.Maximum, 0, 1)
            : 0;
        SeekKnob.Margin = new Thickness(SeekFill.Width - SeekKnob.Width / 2, 0, 0, 0);
    }

    /// <summary>Pointer x → slider-range seconds, clamped to the track.</summary>
    private double SeekTarget(double x) =>
        SeekArea.Bounds.Width > 0
            ? Math.Clamp(x / SeekArea.Bounds.Width, 0, 1) * PositionSlider.Maximum
            : PositionSlider.Value;

    /// <summary>Opens music files the user picks, to play now.</summary>
    private async Task PickFilesToOpenAsync(MainViewModel vm)
    {
        if (vm.Opener is not { } opener || !StorageProvider.CanOpen)
            return;
        // Both cases: on Linux a file dialog's patterns can match case-sensitively.
        var patterns = LocalScan.AudioExtensions
            .SelectMany(e => new[] { "*" + e, "*" + e.ToUpperInvariant() })
            .ToList();
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.Get("shell.openFilesTitle"),
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType(Strings.Get("shell.musicFiles")) { Patterns = patterns }, FilePickerFileTypes.All],
        });
        await opener.OpenAsync(LocalPaths(files), playNow: true);
    }

    private static List<string> LocalPaths(IEnumerable<IStorageItem> items) =>
        items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();

    /// <summary>Files dropped on the queue pane go to the end of the queue; on the
    /// rest of the window they play after the current track.</summary>
    private void FollowFileDrops()
    {
        // AllowDrop is inherited, so the events come from the element under the
        // pointer, and moving onto another one raises DragEnter, not DragOver.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnFileDragOver);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        void OnFileDragOver(object? sender, DragEventArgs e)
        {
            if (DataContext is not MainViewModel { Opener: not null } || !e.DataTransfer.Contains(DataFormat.File))
            {
                e.DragEffects = DragDropEffects.None;
                ShowDropHint(null);
                return;
            }
            e.DragEffects = DragDropEffects.Copy;
            ShowDropHint(IsOverQueue(e) ? "shell.dropToQueue" : "shell.dropToPlay");
        }
        // A leave carries no position; crossing onto another element raises
        // DragEnter right after, which shows the hint again.
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => ShowDropHint(null));
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            ShowDropHint(null);
            if (DataContext is not MainViewModel { Opener: { } opener } || e.DataTransfer.TryGetFiles() is not { } items)
                return;
            e.DragEffects = DragDropEffects.Copy;
            _ = opener.OpenAsync(LocalPaths(items), playNow: !IsOverQueue(e));
        });
    }

    private bool IsOverQueue(DragEventArgs e) =>
        QueuePane.IsEffectivelyVisible && new Rect(QueuePane.Bounds.Size).Contains(e.GetPosition(QueuePane));

    private void ShowDropHint(string? key)
    {
        DropHint.IsVisible = key is not null;
        if (key is not null)
            DropHintText.Text = Strings.Get(key);
    }

    /// <summary>The page's control that last had the focus, for Esc in the title
    /// bar's search field to give it back.</summary>
    private InputElement? _pageFocus;

    private void FollowTitleSearch()
    {
        // The bar resized, or its buttons did (the text size changed).
        TitleBar.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                FitTitleSearch();
        };
        TitleBarItems.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                FitTitleSearch();
        };
        TitleSearch.KeyDown += OnTitleSearchKeyDown;
        TitleSearchClear.Click += (_, _) =>
        {
            TitleSearch.Text = "";
            TitleSearch.Focus(NavigationMethod.Pointer);
        };
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is InputElement focused && ContentPanel.IsVisualAncestorOf(focused))
                _pageFocus = focused;
        }, handledEventsToo: true);
    }

    private bool IsInTitleSearch(object? source) =>
        source is Visual visual && (visual == TitleSearch || TitleSearch.IsVisualAncestorOf(visual));

    /// <summary>Shows the title bar's search field where it fits
    /// (<see cref="TitleSearchFit"/>), and hides it while the Search page shows.</summary>
    private void FitTitleSearch()
    {
        var place = DataContext is MainViewModel { Navigation.Current: SearchPageViewModel }
            ? null
            : TitleSearchFit.Place(TitleBar.Bounds.Width, TitleBarItems.Bounds.Right);
        TitleSearch.IsVisible = place is not null;
        if (place is not { } fit)
            return;
        // Unset, the width is NaN, which compares as no change.
        if (!(Math.Abs(TitleSearch.Width - fit.Width) <= 0.5))
            TitleSearch.Width = fit.Width;
        if (Math.Abs(TitleSearch.Margin.Left - fit.Left) > 0.5)
            TitleSearch.Margin = new Thickness(fit.Left, 0, 0, 0);
    }

    /// <summary>Enter searches on the Search page, as its own box does (an empty
    /// field just opens it); Esc empties the field, then gives the focus back to
    /// the page. Handled either way, so Esc never also closes Now Playing.</summary>
    private void OnTitleSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm || e.KeyModifiers != KeyModifiers.None)
            return;
        switch (e.Key)
        {
            case Key.Enter:
                var query = TitleSearch.Text ?? "";
                TitleSearch.Text = "";
                if (string.IsNullOrWhiteSpace(query))
                    vm.Navigation.GoSearch();
                else
                    vm.Navigation.SearchFor(query);
                break;
            case Key.Escape when !string.IsNullOrEmpty(TitleSearch.Text):
                TitleSearch.Text = "";
                break;
            case Key.Escape:
                FocusPage();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>Focuses the page's control that last had the focus, else the
    /// page's first tab stop.</summary>
    private void FocusPage()
    {
        if (_pageFocus is { } last && ContentPanel.IsVisualAncestorOf(last) &&
            last.IsEffectivelyVisible && last.IsEffectivelyEnabled && last.Focus(NavigationMethod.Tab))
        {
            return;
        }
        ContentPanel.GetVisualDescendants().OfType<InputElement>()
            .FirstOrDefault(c => c.Focusable && KeyboardNavigation.GetIsTabStop(c) &&
                                 c.IsEffectivelyVisible && c.IsEffectivelyEnabled)
            ?.Focus(NavigationMethod.Tab);
    }

    /// <summary>Keyboard shortcuts; the reference sheet is on F1.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not MainViewModel vm)
            return;

        // Never hijack keys from an active text field.
        var typing = FocusManager?.GetFocusedElement() is TextBox;

        switch (e.Key, e.KeyModifiers)
        {
            case (Key.Space, KeyModifiers.None) when !typing:
                vm.Player.TogglePlayPauseCommand.Execute(null);
                break;
            case (Key.Right, KeyModifiers.Control):
                vm.Player.NextCommand.Execute(null);
                break;
            case (Key.Left, KeyModifiers.Control):
                vm.Player.PreviousCommand.Execute(null);
                break;
            case (Key.Right, KeyModifiers.Control | KeyModifiers.Shift):
                _ = vm.Player.SeekByAsync(10);
                break;
            case (Key.Left, KeyModifiers.Control | KeyModifiers.Shift):
                _ = vm.Player.SeekByAsync(-10);
                break;
            case (Key.Up, KeyModifiers.Control):
                vm.Player.Volume = Math.Clamp(vm.Player.Volume + 0.05, 0, 1);
                break;
            case (Key.Down, KeyModifiers.Control):
                vm.Player.Volume = Math.Clamp(vm.Player.Volume - 0.05, 0, 1);
                break;
            case (Key.Left, KeyModifiers.Alt):
                Run(vm.Navigation.BackCommand);
                break;
            case (Key.Right, KeyModifiers.Alt):
                Run(vm.Navigation.ForwardCommand);
                break;
            case (Key.F, KeyModifiers.Control):
                // The page's own filter where it shows one, else Search.
                if (!PageFilter.Focus(ContentPanel))
                    Run(vm.GoSearchCommand);
                break;
            case (Key.K, KeyModifiers.Control):
                // Where the title bar's field isn't shown (the Search page, the
                // mini player, the visualizer's fullscreen, a bar too narrow for
                // it), as Ctrl+F: the Search page's own field.
                if (TitleSearch.IsEffectivelyVisible)
                {
                    TitleSearch.Focus(NavigationMethod.Tab);
                    TitleSearch.SelectAll();
                }
                else
                {
                    Run(vm.GoSearchCommand);
                }
                break;
            case (Key.OemComma, KeyModifiers.Control):
                Run(vm.GoSettingsCommand);
                break;
            case (Key.B, KeyModifiers.Control):
                // The sidebar isn't in the mini player: show the window it is in.
                if (vm.IsMiniPlayer)
                    vm.IsMiniPlayer = false;
                else
                    Run(vm.ToggleSidebarCommand);
                break;
            case (Key.P, KeyModifiers.Control):
                vm.ToggleNowPlayingCommand.Execute(null);
                break;
            case (Key.M, KeyModifiers.Control):
                vm.ToggleMiniPlayerCommand.Execute(null);
                break;
            case (Key.Escape, KeyModifiers.None) when LeaveFullScreen(vm):
                break;
            case (Key.F11, KeyModifiers.None):
                if (!LeaveFullScreen(vm) && !vm.IsMiniPlayer)
                    WindowState = WindowState.FullScreen;
                break;
            case (Key.Escape, KeyModifiers.None) when vm.IsQueueOver && !vm.IsMiniPlayer:
                CloseQueueOver(vm, NavigationMethod.Tab);
                break;
            case (Key.Escape, KeyModifiers.None) when vm.NowPlaying.IsOpen && !vm.IsMiniPlayer:
                vm.NowPlaying.CloseCommand.Execute(null);
                break;
            case (Key.O, KeyModifiers.Control):
                Run(vm.OpenFilesCommand);
                break;
            case (Key.F1, KeyModifiers.None):
                _ = new ShortcutsDialog().ShowDialog(this);
                break;
            default:
                return;
        }

        e.Handled = true;

        static void Run(System.Windows.Input.ICommand command)
        {
            if (command.CanExecute(null))
                command.Execute(null);
        }
    }

    private System.Threading.Tasks.Task ShowSignInAsync(SessionViewModel session) =>
        new SignInDialog(session.CreateSignInDialog()).ShowDialog<bool>(this);

    private ProfilesDialog? _profilesDialog;

    /// <summary>One Profiles dialog at a time: a second request brings the open one forward.</summary>
    private async System.Threading.Tasks.Task ShowProfilesAsync(ProfilesViewModel profiles)
    {
        if (_profilesDialog is { } open)
        {
            open.Activate();
            return;
        }
        _profilesDialog = new ProfilesDialog(profiles);
        try
        {
            await _profilesDialog.ShowDialog(this);
        }
        finally
        {
            _profilesDialog = null;
        }
    }
}
