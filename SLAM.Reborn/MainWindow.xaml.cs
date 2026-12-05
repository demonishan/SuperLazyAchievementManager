using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SAM.API;
using Newtonsoft.Json;
namespace SLAM.Reborn {
  public partial class MainWindow : Window {
    private const string HiddenAchievementTitle = "Hidden Achievement";
    private const string HiddenAchievementDescription = "Details for this achievement will be revealed once unlocked";
    private const string HiddenAchievementIconUri = "pack://application:,,,/SLAM;component/Resources/hidden.png";
    private const string DefaultBackgroundUri = "pack://application:,,,/SLAM;component/Resources/bg.png";
    private static string ConfigPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
    private static readonly SolidColorBrush StatusNormalBrush = CreateFrozenBrush(26, 159, 255);
    private static readonly SolidColorBrush StatusErrorBrush = CreateFrozenBrush(232, 17, 35);
    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b) {
      var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
      brush.Freeze();
      return brush;
    }
    private static readonly Random _random = new Random();
    private CancellationTokenSource _libraryImageCts;
    private CancellationTokenSource _gameBgCts;
    private CancellationTokenSource _achievementIconsCts;
    private Task _achievementIconsTask = Task.CompletedTask;
    private CancellationTokenSource _timerCts;
    private void CopyGameName_ContextMenu_Click(object sender, RoutedEventArgs e) {
      if (SelectedGameName != null && !string.IsNullOrWhiteSpace(SelectedGameName.Text))
        Clipboard.SetText(SelectedGameName.Text);
    }
    private void CopyGameId_ContextMenu_Click(object sender, RoutedEventArgs e) {
      if (SelectedGameName != null && SelectedGameName.DataContext is GameViewModel game)
        Clipboard.SetText(game.Id.ToString());
    }
    private void LoadConfiguration() {
      try {
        if (File.Exists(ConfigPath)) {
          var json = File.ReadAllText(ConfigPath);
          _Config = JsonConvert.DeserializeObject<AppConfig>(json) ?? new AppConfig();
          State.FavoriteGameIds = _Config.FavoriteGames ?? new List<uint>();
        }
      } catch {
        _Config = new AppConfig();
        State.FavoriteGameIds = new List<uint>();
      }
    }
    private void SaveConfiguration() {
      try {
        _Config.FavoriteGames = State.FavoriteGameIds;
        var json = JsonConvert.SerializeObject(_Config, Formatting.Indented);
        File.WriteAllText(ConfigPath, json);
      } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Config save error: {ex.Message}"); }
    }
    private void ToggleFavorite(uint appId) {
      if (State.FavoriteGameIds.Contains(appId)) State.FavoriteGameIds.Remove(appId);
      else State.FavoriteGameIds.Add(appId);
      SaveConfiguration();
      var vm = State.FilteredGames.FirstOrDefault(x => x.Id == appId);
      if (vm != null) vm.IsFavorite = State.FavoriteGameIds.Contains(appId);
      if (State.CurrentFilterMode == AppState.GameFilterMode.Favorites) RefreshFilter();
    }
    private void FavoritesFilterToggle_Click(object sender, RoutedEventArgs e) {
      SetFilterMode(AppState.GameFilterMode.Favorites);
    }
    private void InstalledFilterToggle_Click(object sender, RoutedEventArgs e) {
      SetFilterMode(AppState.GameFilterMode.Installed);
    }
    private void ToggleFavorite_Click(object sender, RoutedEventArgs e) {
      if (sender is MenuItem item && item.DataContext is GameViewModel game) {
        ToggleFavorite(game.Id);
      }
    }
    private void ToggleFavorite_Btn_Click(object sender, RoutedEventArgs e) {
      if (sender is ToggleButton btn && btn.DataContext is GameViewModel game) {
        ToggleFavorite(game.Id);
        e.Handled = true;
      }
    }
    private Client _SteamClient;
    private int _StartPlayTimeMinutes = 0;
    private DateTime _SessionStartTime = DateTime.MinValue;
    public AppState State { get; } = new AppState();
    private bool _WantGames = true;
    private bool _WantMods = false;
    private bool _WantDemos = false;
    private bool _WantDlc = false;
    private void SetFilterMode(AppState.GameFilterMode mode)
    {
        if (State.CurrentFilterMode == mode) return;
        State.CurrentFilterMode = mode;
        if (FilterFavoritesBtn != null) FilterFavoritesBtn.IsChecked = mode == AppState.GameFilterMode.Favorites;
        if (FilterInstalledBtn != null) FilterInstalledBtn.IsChecked = mode == AppState.GameFilterMode.Installed;
        if (FilterWithAchievementsBtn != null) FilterWithAchievementsBtn.IsChecked = mode == AppState.GameFilterMode.WithAchievements;
        if (FilterWithoutAchievementsBtn != null) FilterWithoutAchievementsBtn.IsChecked = mode == AppState.GameFilterMode.WithoutAchievements;
        RefreshFilter();
    }
    private DispatcherTimer _CallbackTimer;
    private DispatcherTimer _KeepAliveTimer;
    private ICollectionView _AchievementView;
    private string _AppVersion = "";
    private AppConfig _Config = new AppConfig();
    private bool _IsSwitchingContext = false;
    public MainWindow() {
      InitializeComponent();
      LoadConfiguration();
      try {
        var entry = System.Reflection.Assembly.GetEntryAssembly();
        string ver = null;
        if (entry != null) {
          var fvi = FileVersionInfo.GetVersionInfo(entry.Location);
          ver = fvi.FileVersion ?? fvi.ProductVersion ?? entry.GetName().Version?.ToString();
        }
        if (string.IsNullOrEmpty(ver)) ver = "0.0.0";
        var parts = ver.Split('.');
        _AppVersion = parts.Length >= 3 ? $"{parts[0]}.{parts[1]}.{parts[2]}" : ver;
        SetWindowHeader();
      } catch { _AppVersion = ""; }
      _SteamClient = new Client();
      try {
        _SteamClient.Initialize(0);
      } catch (Exception ex) {
        DisplayAlert("Failed to initialize Steam: " + ex.Message, true);
        HomeLoadingOverlay.Visibility = Visibility.Collapsed;
        return;
      }
      GamesList.ItemsSource = State.FilteredGames;
      SearchBox.TextChanged += (s, e) => RefreshFilter();
      this.StateChanged += OnWindowStateChanged;
      _CallbackTimer = new DispatcherTimer();
      _CallbackTimer.Interval = TimeSpan.FromMilliseconds(100);
      _CallbackTimer.Tick += (s, e) => {
        if (_IsSwitchingContext) return;
        try { _SteamClient?.RunCallbacks(false); }
        catch (Exception ex) { SLAM.Reborn.App.LogCrash(ex, "CallbackTimer_RunCallbacks"); }
      };
      _CallbackTimer.Start();
      _KeepAliveTimer = new DispatcherTimer();
      _KeepAliveTimer.Interval = TimeSpan.FromMinutes(5);
      _KeepAliveTimer.Tick += (s, e) => {
        if (_IsSwitchingContext) return;
        try {
          if (_SteamClient != null) {
            _SteamClient.SteamUserStats.StoreStats();
            Dispatcher.Invoke(() => UpdatePlayTimeDisplay());
          }
        } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"KeepAlive error: {ex.Message}"); }
      };
      LoadData();
    }
    private void SetWindowHeader(string gameName = null) {
      if (WindowTitleText != null) WindowTitleText.Text = string.IsNullOrEmpty(gameName) ? "Super Lazy Achievement Manager" : $"{gameName} - Super Lazy Achievement Manager";
      if (WindowVersionText != null) WindowVersionText.Text = $"v{_AppVersion}";
      Title = string.IsNullOrEmpty(gameName) ? "SLAM" : $"{gameName} - SLAM";
    }
    private void SetStatus(string message, bool isError = false) {
      if (SharedStatusText == null) return;
      SharedStatusText.Text = message;
      if (SharedStatusText.Parent is Border b) b.Background = isError ? StatusErrorBrush : StatusNormalBrush;
    }
    private void DisplayAlert(string message, bool isError) {
      if (isError) new WarningWindow(message, "Okay", null, "Error").ShowDialog();
      SetStatus(message, isError);
    }
    private void OnWindowStateChanged(object sender, EventArgs e) {
      if (MaximizeBtn == null) return;
      MaximizeBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }
    private static void CancelAndDisposeCts(ref CancellationTokenSource cts) {
      if (cts == null) return;
      try { cts.Cancel(); } catch { }
      try { cts.Dispose(); } catch { }
      cts = null;
    }
    protected override void OnClosed(EventArgs e) {
      CancelAndDisposeCts(ref _timerCts);
      CancelAndDisposeCts(ref _libraryImageCts);
      CancelAndDisposeCts(ref _gameBgCts);
      CancelAndDisposeCts(ref _achievementIconsCts);
      _CallbackTimer?.Stop();
      _KeepAliveTimer?.Stop();
      _SteamClient?.Dispose();
      SAM.API.Steam.Unload();
      base.OnClosed(e);
      Environment.Exit(0);
    }
    private async void LoadData() {
      CancelAndDisposeCts(ref _libraryImageCts);
      await Task.Run(() => FetchGames());
      Dispatcher.Invoke(() => RefreshFilter());
    }
    private void FetchGames() {
      try {
        var installPath = SAM.API.Steam.GetInstallPath();
        var allKnownGames = AppInfoReader.GetGames(installPath);
        var fetchedGames = new List<GameInfo>();
        foreach (var game in allKnownGames) {
          try {
            if (_SteamClient.SteamApps008.IsSubscribedApp(game.Id)) {
              game.IsInstalled = _SteamClient.SteamApps008.IsAppInstalled(game.Id);
              fetchedGames.Add(game);
            }
          } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Fetch game info error: {ex.Message}"); }
        }
        Dispatcher.Invoke(() => {
          State.AllGames.Clear();
          State.AllGames.AddRange(fetchedGames);
          SetStatus($"{fetchedGames.Count} games detected! Your wallet sends its regards.");
          HomeLoadingOverlay.Visibility = Visibility.Collapsed;
          RefreshFilter();
          StartImageCaching();
          _ = CacheManager.RunCleanupAsync(State);
          if (fetchedGames.Count == 0) DisplayAlert("No games found. Check if Steam is running or if appinfo.vdf is readable.", true);
        });
      } catch (Exception ex) {
        Dispatcher.Invoke(() => {
          DisplayAlert($"Error fetching games: {ex.Message}", true);
          HomeLoadingOverlay.Visibility = Visibility.Collapsed;
        });
      }
    }
    private void StartImageCaching() {
      CancelAndDisposeCts(ref _libraryImageCts);
      _libraryImageCts = new CancellationTokenSource();
      var token = _libraryImageCts.Token;
      var games = State.AllGames
        .OrderByDescending(g => State.FavoriteGameIds.Contains(g.Id))
        .ThenByDescending(g => g.IsInstalled)
        .ThenBy(g => g.Name)
        .ToList();
      Task.Run(async () => {
        try {
          var cacheDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache", "games");
          if (!Directory.Exists(cacheDir)) Directory.CreateDirectory(cacheDir);
          using (var client = new WebClient())
          using (token.Register(() => client.CancelAsync())) {
            foreach (var game in games) {
              if (token.IsCancellationRequested) break;
              await ProcessGameImage(game, client, token);
            }
          }
        } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Image processing loop error: {ex.Message}"); }
      }, token);
    }
    private async Task ProcessGameImage(GameInfo game, WebClient client, CancellationToken token) {
      await ImageCacheService.ProcessGameImageAsync(game, client, Dispatcher, token);
      if (token.IsCancellationRequested) return;
      await Dispatcher.InvokeAsync(() => {
        if (token.IsCancellationRequested) return;
        try {
          var vm = State.FilteredGames.FirstOrDefault(x => x.Id == game.Id);
          if (vm != null) vm.Image = game.CachedIcon as BitmapImage;
        } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Dispatcher image assignment error: {ex.Message}"); }
      }, DispatcherPriority.Background);
    }
    private void RefreshFilter() {
      if (SearchBox == null) return;
      var searchText = SearchBox.Text;
      if (ClearSearchBtn != null) ClearSearchBtn.Visibility = string.IsNullOrEmpty(searchText) ? Visibility.Collapsed : Visibility.Visible;
      var favoriteIds = new HashSet<uint>(State.FavoriteGameIds);
      var filtered = State.AllGames.Where(g =>
        (string.IsNullOrEmpty(searchText) || (g.Name != null && g.Name.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0)) &&
        ((g.Type == "normal" && _WantGames) || (g.Type == "mod" && _WantMods) || (g.Type == "demo" && _WantDemos) || (g.Type == "dlc" && _WantDlc)));
      switch (State.CurrentFilterMode) {
        case AppState.GameFilterMode.Favorites:
          filtered = filtered.Where(g => favoriteIds.Contains(g.Id));
          break;
        case AppState.GameFilterMode.Installed:
          filtered = filtered.Where(g => g.IsInstalled);
          break;
        case AppState.GameFilterMode.WithAchievements:
          filtered = filtered.Where(g => g.HasAchievements);
          break;
        case AppState.GameFilterMode.WithoutAchievements:
          filtered = filtered.Where(g => !g.HasAchievements);
          break;
      }
      State.FilteredGames.Clear();
      foreach (var g in filtered.OrderBy(g => g.Name))
        State.FilteredGames.Add(new GameViewModel { Id = g.Id, Name = g.Name, Type = g.Type, Image = g.CachedIcon, IsFavorite = favoriteIds.Contains(g.Id), IsInstalled = g.IsInstalled });
    }
    private SAM.API.UserStatsReceived _UserStatsReceivedCallback;
    public static readonly DependencyProperty ShowAchievementIconsProperty = DependencyProperty.Register(nameof(ShowAchievementIcons), typeof(bool), typeof(MainWindow), new PropertyMetadata(true));
    public bool ShowAchievementIcons {
      get => (bool)GetValue(ShowAchievementIconsProperty);
      set => SetValue(ShowAchievementIconsProperty, value);
    }
    private async void Game_Click(object sender, MouseButtonEventArgs e) {
      if (_IsSwitchingContext) return;
      try {
        if (sender is FrameworkElement element && element.DataContext is GameViewModel game) {
          if (game.Type == "dlc") {
            var warning = new WarningWindow($"Does \"{game.Name}\" even exist without the base game? Attempting to find out might anger Lord Gaben. Risk it?", "I Fear Nothing!", "Forgive Me!", "Uncharted Territory");
            warning.ShowDialog();
            if (!warning.IsConfirmed) return;
          }
          if (!game.IsInstalled) {
            var warning = new WarningWindow($"\"{game.Name}\" is not installed. Unlocking achievements for a game you can't even launch? That is peak laziness. I respect it, but Steam might not like it.", "Who Cares?", "My Bad!", "404: Game Not Found");
            warning.ShowDialog();
            if (!warning.IsConfirmed) return;
          }
          State.SelectedGameId = game.Id;
          SelectedGameName.Text = game.Name;
          SelectedGameName.DataContext = game;
          SetWindowHeader(game.Name);
          HomeView.Visibility = Visibility.Collapsed;
          GameDetailsView.Visibility = Visibility.Visible;
          SetGameBackgroundImage(game.Id);
          SetStatus($"Checking if you actually beat {game.Name}");
          await LoadGameDataAsync(true);
        }
      } catch (Exception ex) {
        DisplayAlert($"Error switching game: {ex.Message}", true);
        SLAM.Reborn.App.LogCrash(ex, "Game_Click");
        HomeView.Visibility = Visibility.Visible;
        GameDetailsView.Visibility = Visibility.Collapsed;
        IsTimerMode = false;
      }
    }
    private void ClearAchievementSearch_Click(object sender, RoutedEventArgs e) => AchievementSearchBox.Text = string.Empty;
    private void AchievementSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshAchievementFilter();
    private static void ApplyHiddenDisplay(AchievementViewModel avm, bool reveal) {
      if (!avm.IsHiddenLocked) return;
      if (reveal) {
        avm.Name = avm.OriginalName;
        avm.Description = avm.OriginalDescription;
        avm.Icon = avm.RealIcon ?? avm.Icon;
      } else {
        avm.Name = HiddenAchievementTitle;
        avm.Description = HiddenAchievementDescription;
        try { avm.Icon = new BitmapImage(new Uri(HiddenAchievementIconUri)); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Hidden icon load error: {ex.Message}"); }
      }
    }
    private void RevealHidden_Click(object sender, RoutedEventArgs e) {
      if (RevealHiddenBtn == null) return;
      bool showHidden = RevealHiddenBtn.IsChecked == true;
      foreach (var avm in State.Achievements) ApplyHiddenDisplay(avm, showHidden);
    }
    private static bool SelectSingleToggleButton(ToggleButton activeBtn, params ToggleButton[] group) {
      if (activeBtn.IsChecked == false) {
        activeBtn.IsChecked = true;
        return false;
      }
      foreach (var btn in group) if (btn != activeBtn && btn != null) btn.IsChecked = false;
      return true;
    }
    private void SetAchievementFilter(ToggleButton activeBtn) {
      if (!SelectSingleToggleButton(activeBtn, FilterAllBtn, FilterLockedBtn, FilterUnlockedBtn)) return;
      RefreshAchievementFilter();
      UpdateTimerMetadata();
    }
    private void FilterToggle_Click(object sender, RoutedEventArgs e) {
      if (sender is ToggleButton btn) SetAchievementFilter(btn);
    }
    private void ResetAchievementFilterToggles(bool showLockedOnly = false) {
      if (FilterAllBtn != null) FilterAllBtn.IsChecked = !showLockedOnly;
      if (FilterLockedBtn != null) FilterLockedBtn.IsChecked = showLockedOnly;
      if (FilterUnlockedBtn != null) FilterUnlockedBtn.IsChecked = false;
    }
    private void RefreshAchievementFilter() {
      if (_AchievementView == null) return;
      bool showAll = FilterAllBtn.IsChecked == true;
      bool showLocked = FilterLockedBtn.IsChecked == true;
      bool showUnlocked = FilterUnlockedBtn.IsChecked == true;
      string searchText = AchievementSearchBox.Text;
      if (ClearAchievementSearchBtn != null) ClearAchievementSearchBtn.Visibility = string.IsNullOrEmpty(searchText) ? Visibility.Collapsed : Visibility.Visible;
      _AchievementView.Filter = (item) => {
        var avm = item as AchievementViewModel;
        if (avm == null) return true;
        bool matchesFilter = showAll || (showLocked && !avm.IsAchieved) || (showUnlocked && avm.IsAchieved);
        bool matchesSearch = string.IsNullOrEmpty(searchText) ||
          (avm.Name != null && avm.Name.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0) ||
          (avm.Description != null && avm.Description.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0);
        return matchesFilter && matchesSearch;
      };
      _AchievementView.Refresh();
    }
    private async Task CancelAchievementIconTaskAsync() {
      CancelAndDisposeCts(ref _achievementIconsCts);
      try { await _achievementIconsTask; } catch { }
      _achievementIconsTask = Task.CompletedTask;
    }
    private async Task<bool> SwitchSteamContextAsync(uint appId, string errorContext) {
      _IsSwitchingContext = true;
      _CallbackTimer.Stop();
      _KeepAliveTimer.Stop();
      await CancelAchievementIconTaskAsync();
      try {
        _SteamClient?.Dispose();
        _SteamClient = null;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        SAM.API.Steam.Unload();
        _SteamClient = new Client();
        _SteamClient.Initialize(appId);
        return true;
      } catch (ClientInitializeException cie) {
        if (cie.Failure == ClientInitializeFailure.AppIdMismatch) DisplayAlert("Identity Crisis! I think I'm in the wrong game. Please restart to fix my brain.", true);
        else DisplayAlert($"Failed to switch Steam context: {cie.Message}", true);
        SLAM.Reborn.App.LogCrash(cie, $"{errorContext}_Init");
        _SteamClient = null;
        return false;
      } catch (Exception ex) {
        DisplayAlert($"Failed to switch Steam context: {ex.Message}", true);
        SLAM.Reborn.App.LogCrash(ex, errorContext);
        _SteamClient = null;
        return false;
      } finally {
        _IsSwitchingContext = false;
        _CallbackTimer.Start();
      }
    }
    private async Task LoadGameDataAsync(bool resetFilters = true) {
      if (_IsSwitchingContext) return;
      try {
        IsTimerMode = false;
        if (EnableTimerButton != null) EnableTimerButton.Visibility = Visibility.Visible;
        if (LinksButton != null) LinksButton.Visibility = Visibility.Visible;
        if (RefreshButton != null) RefreshButton.Visibility = Visibility.Visible;
        if (SaveButton != null) SaveButton.Visibility = Visibility.Visible;
        if (BulkActionsButton != null) BulkActionsButton.Visibility = Visibility.Visible;
        _AchievementView = CollectionViewSource.GetDefaultView(State.Achievements);
        AchievementList.ItemsSource = _AchievementView;
        if (resetFilters) {
          ResetAchievementFilterToggles();
          if (RevealHiddenBtn != null) {
            RevealHiddenBtn.IsChecked = false;
            RevealHiddenBtn.Visibility = Visibility.Collapsed;
          }
          if (SortFilter != null) SortFilter.SelectedIndex = 0;
          if (AchievementSearchBox != null) AchievementSearchBox.Text = string.Empty;
          RefreshAchievementFilter();
          ApplySort();
          ApplySortByTag("Rarity_Desc");
          _AchievementView.Refresh();
        } else {
          RefreshAchievementFilter();
          ApplySort();
        }
        State.Achievements.Clear();
        if (NoAchievementsMessage != null) NoAchievementsMessage.Visibility = Visibility.Collapsed;
        if (AchievementList != null) AchievementList.Visibility = Visibility.Visible;
        LoadingOverlay.Visibility = Visibility.Visible;
        bool needContextSwitch = resetFilters || _SteamClient == null;
        if (needContextSwitch) {
          SetStatus("Switching Steam context...");
          if (!await SwitchSteamContextAsync(State.SelectedGameId, "LoadGameData_SteamSwitch")) {
            LoadingOverlay.Visibility = Visibility.Collapsed;
            return;
          }
          _UserStatsReceivedCallback = _SteamClient.CreateAndRegisterCallback<SAM.API.UserStatsReceived>();
          _UserStatsReceivedCallback.OnRun += (p) => {
            Dispatcher.Invoke(() => {
              if (p.GameId != State.SelectedGameId) {
                DisplayAlert($"Steam returned stats for the wrong game ({p.GameId} vs {State.SelectedGameId}). Please restart SLAM.", true);
                LoadingOverlay.Visibility = Visibility.Collapsed;
                return;
              }
              if (p.Result == 1) {
                try { FetchAchievements(); }
                catch (Exception ex) {
                  DisplayAlert("Error fetching achievements: " + ex.Message, true);
                  SLAM.Reborn.App.LogCrash(ex, "LoadGameData_FetchAchievements");
                  LoadingOverlay.Visibility = Visibility.Collapsed;
                }
              } else {
                SetStatus($"Steam error {p.Result} (UserStatsReceived).");
                LoadingOverlay.Visibility = Visibility.Collapsed;
              }
            });
          };
        } else {
          await CancelAchievementIconTaskAsync();
        }
        try {
          string installPath = SAM.API.Steam.GetInstallPath();
          ulong steamId64 = _SteamClient.SteamUser.GetSteamId();
          uint accountId = (uint)(steamId64 & 0xFFFFFFFF);
          var stats = LocalConfigReader.GetAppStats(installPath, accountId, State.SelectedGameId);
          _StartPlayTimeMinutes = stats.PlayTimeMinutes;
          _SessionStartTime = DateTime.Now;
        } catch { _StartPlayTimeMinutes = 0; _SessionStartTime = DateTime.Now; }
        var gameInfo = State.AllGames.FirstOrDefault(g => g.Id == State.SelectedGameId);
        if (gameInfo != null && !gameInfo.HasAchievements) {
          if (NoAchievementsMessage != null) NoAchievementsMessage.Visibility = Visibility.Visible;
          if (AchievementList != null) AchievementList.Visibility = Visibility.Collapsed;
          if (BulkActionsButton != null) BulkActionsButton.Visibility = Visibility.Collapsed;
          if (EnableTimerButton != null) EnableTimerButton.Visibility = Visibility.Collapsed;
          if (AchievementSearchRow != null) AchievementSearchRow.Visibility = Visibility.Collapsed;
          if (RefreshButton != null) RefreshButton.Visibility = Visibility.Collapsed;
          if (SaveButton != null) SaveButton.Visibility = Visibility.Collapsed;
          LoadingOverlay.Visibility = Visibility.Collapsed;
          SetStatus("No achievements here. You're just here for the card drops, aren't you? I won't tell.");
          return;
        }
        var steamId = _SteamClient.SteamUser.GetSteamId();
        _SteamClient.SteamUserStats.RequestUserStats(steamId);
        _SteamClient.SteamUserStats.RequestGlobalAchievementPercentages();
        SetStatus("Fetching stats... don't rush me.");
        _KeepAliveTimer.Start();
      } catch (Exception ex) {
        DisplayAlert($"Critical error loading game data: {ex.Message}", true);
        SLAM.Reborn.App.LogCrash(ex, "LoadGameData_Critical");
        LoadingOverlay.Visibility = Visibility.Collapsed;
        _IsSwitchingContext = false;
        _CallbackTimer.Start();
      }
    }
    private void FetchAchievements() {
      var definitions = SteamDataService.FetchAchievements(State.SelectedGameId, _SteamClient);
      if (definitions.Count == 0) SetStatus("Steam ghosted my request for the schema. Expect some missing info. Use your imagination or restart SLAM.");
      bool anyProtected = definitions.Any(x => x.Permission > 0);
      bool showHidden = RevealHiddenBtn != null && RevealHiddenBtn.IsChecked == true;
      State.Achievements.Clear();
      foreach (var def in definitions) {
        if (_SteamClient.SteamUserStats.GetAchievementAndUnlockTime(def.Id, out bool isAchieved, out uint unlockTime)) {
          _SteamClient.SteamUserStats.GetAchievementAchievedPercent(def.Id, out float globalPercent);
          string iconUrl = string.Format(SteamConstants.AchievementIconUrl, State.SelectedGameId, isAchieved ? def.IconNormal : def.IconLocked);
          bool isHiddenLocked = def.IsHidden == 1 && !isAchieved;
          var avm = new AchievementViewModel {
            Id = def.Id,
            Name = def.Name,
            Description = def.Description,
            OriginalName = def.Name,
            OriginalDescription = def.Description,
            OriginalIsAchieved = isAchieved,
            RealIconUrl = iconUrl,
            IsHiddenLocked = isHiddenLocked,
            IsAchieved = isAchieved,
            UnlockTime = isAchieved && unlockTime > 0 ? (DateTime?)DateTimeOffset.FromUnixTimeSeconds(unlockTime).LocalDateTime : null,
            GlobalPercent = globalPercent,
            IconUrl = (isHiddenLocked && !showHidden) ? HiddenAchievementIconUri : iconUrl,
            Permission = anyProtected ? 3 : def.Permission,
            IsHidden = def.IsHidden == 1
          };
          if (isHiddenLocked && !showHidden) {
            avm.Name = HiddenAchievementTitle;
            avm.Description = HiddenAchievementDescription;
          }
          State.Achievements.Add(avm);
        }
      }
      if (State.Achievements.Count == 0) {
        if (NoAchievementsMessage != null) NoAchievementsMessage.Visibility = Visibility.Visible;
        if (AchievementList != null) AchievementList.Visibility = Visibility.Collapsed;
      } else {
        if (NoAchievementsMessage != null) NoAchievementsMessage.Visibility = Visibility.Collapsed;
        if (AchievementList != null) AchievementList.Visibility = Visibility.Visible;
      }
      bool hasHiddenLocked = State.Achievements.Any(x => x.IsHiddenLocked);
      if (RevealHiddenBtn != null) RevealHiddenBtn.Visibility = hasHiddenLocked ? Visibility.Visible : Visibility.Collapsed;
      SetStatus($"Loaded {State.Achievements.Count} achievements.");
      if (AchievementProgressBar != null) AchievementProgressBar.Visibility = Visibility.Visible;
      UpdateProgressBar();
      UpdatePlayTimeDisplay();
      if (anyProtected) {
        var warning = new WarningWindow("These are Protected, and touching them puts your account in serious danger.", "I want to risk it! YOLO!", "I love my Steam profile.", "Protected Achievements", true);
        warning.ShowDialog();
        if (warning.IsConfirmed) {
          foreach (var ach in State.Achievements) ach.Permission = 0;
          AreModificationsAllowed = true;
        } else AreModificationsAllowed = false;
      } else AreModificationsAllowed = true;
      UpdateProtectionState();
      UpdateStatsMessage();
      StartAchievementImageCaching(State.Achievements.ToList());
      LoadingOverlay.Visibility = Visibility.Collapsed;
    }
    private void SortFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplySort();
    private void ApplySort() {
      if (_AchievementView == null) return;
      if (SortFilter.SelectedItem is ComboBoxItem item) {
        string tag = item.Tag?.ToString();
        var lcv = _AchievementView as ListCollectionView;
        if (tag?.StartsWith("Date_") == true) {
          if (lcv != null) lcv.CustomSort = new AchievementDateSorter(tag == "Date_Desc");
        } else {
          if (lcv != null) lcv.CustomSort = null;
          _AchievementView.SortDescriptions.Clear();
          ApplySortByTag(tag);
        }
        _AchievementView.Refresh();
        UpdateTimerMetadata();
      }
    }
    private void ApplySortByTag(string tag) {
      if (tag == null) return;
      var sortMap = new Dictionary<string, (string property, ListSortDirection direction, bool addNameSecondary)> {
        { "Name_Asc", ("Name", ListSortDirection.Ascending, false) },
        { "Name_Desc", ("Name", ListSortDirection.Descending, false) },
        { "Rarity_Asc", ("GlobalPercent", ListSortDirection.Ascending, true) },
        { "Rarity_Desc", ("GlobalPercent", ListSortDirection.Descending, true) }
      };
      if (sortMap.TryGetValue(tag, out var config)) {
        _AchievementView.SortDescriptions.Add(new SortDescription(config.property, config.direction));
        if (config.addNameSecondary) _AchievementView.SortDescriptions.Add(new SortDescription("Name", ListSortDirection.Ascending));
      }
    }
    private void BulkAction_Click(object sender, RoutedEventArgs e) {
      if (sender is Button btn && btn.ContextMenu != null) {
        btn.ContextMenu.PlacementTarget = btn;
        btn.ContextMenu.IsOpen = true;
      }
    }
    private void UnlockAll_Click(object sender, RoutedEventArgs e) {
      foreach (var ach in State.Achievements) ach.IsAchieved = true;
    }
    private void Links_Click(object sender, RoutedEventArgs e) {
      if (LinksButton.ContextMenu != null) {
        LinksButton.ContextMenu.PlacementTarget = LinksButton;
        LinksButton.ContextMenu.IsOpen = true;
      }
    }
    private void LinkOption_Click(object sender, RoutedEventArgs e) {
      if (sender is MenuItem item && _SteamClient != null) {
        try {
          var steamId = _SteamClient.SteamUser.GetSteamId();
          string url = item.Tag?.ToString() switch {
            "completionist" => string.Format(SteamConstants.CompletionistMeUrl, steamId, State.SelectedGameId),
            "steamhunters" => string.Format(SteamConstants.SteamHuntersUrl, steamId, State.SelectedGameId),
            "steam_achievements" => string.Format(SteamConstants.UserStatsUrl, steamId, State.SelectedGameId),
            "global_stats" => string.Format(SteamConstants.GlobalStatsUrl, State.SelectedGameId),
            "steamdb" => string.Format(SteamConstants.SteamDbUrl, State.SelectedGameId),
            "store" => string.Format(SteamConstants.StoreAppUrl, State.SelectedGameId),
            "guides" => string.Format(SteamConstants.CommunityAppGuidesUrl, State.SelectedGameId),
            _ => ""
          };
          if (!string.IsNullOrEmpty(url)) LaunchUrl(url);
        } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Launch URL error: {ex.Message}"); }
      }
    }
    private static void LaunchUrl(string url) {
      try {
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
      } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Launch URL error: {ex.Message}"); }
    }
    private void LockAll_Click(object sender, RoutedEventArgs e) {
      foreach (var ach in State.Achievements) ach.IsAchieved = false;
    }
    private void ToggleIcons_Click(object sender, RoutedEventArgs e) {
      try { ShowAchievementIcons = !ShowAchievementIcons; }
      catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"ToggleIcons error: {ex.Message}"); }
    }
    private void StartAchievementImageCaching(List<AchievementViewModel> achievements) {
      CancelAndDisposeCts(ref _achievementIconsCts);
      _achievementIconsCts = new CancellationTokenSource();
      var token = _achievementIconsCts.Token;
      uint gameId = State.SelectedGameId;
      var steamClient = _SteamClient;
      bool revealHidden = RevealHiddenBtn?.IsChecked == true;
      _achievementIconsTask = Task.Run(async () => {
        try {
          await ImageCacheService.FetchAchievementIconsAsync(gameId, achievements, steamClient, revealHidden, Dispatcher, token);
        } catch (OperationCanceledException) {
        } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"StartAchievementImageCaching loop error: {ex.Message}"); }
      }, token);
    }
    private async void Back_Click(object sender, RoutedEventArgs e) {
      if (_IsSwitchingContext) return;
      try {
        CancelAndDisposeCts(ref _gameBgCts);
        CancelAndDisposeCts(ref _timerCts);
        AreModificationsAllowed = true;
        UpdateProtectionState();
        if (_IsTimerActive || IsTimerMode) {
          _IsTimerActive = false;
          _IsTimerPaused = false;
          IsTimerRunning = false;
          IsTimerMode = false;
          if (FilterLockedBtn != null) FilterLockedBtn.Visibility = Visibility.Visible;
          if (FilterUnlockedBtn != null) FilterUnlockedBtn.Visibility = Visibility.Visible;
          ResetAchievementFilterToggles();
        }
        if (AchievementProgressBar != null) AchievementProgressBar.Visibility = Visibility.Collapsed;
        GameDetailsView.Visibility = Visibility.Collapsed;
        HomeView.Visibility = Visibility.Visible;
        if (GameBackgroundImage != null) {
          GameBackgroundImage.Source = new BitmapImage(new Uri(DefaultBackgroundUri));
          GameBackgroundImage.Visibility = Visibility.Visible;
        }
        SetWindowHeader();
        if (!await SwitchSteamContextAsync(0, "Back_Click_SteamReinit")) return;
        if (State.AllGames.Count > 0) {
          HomeLoadingOverlay.Visibility = Visibility.Collapsed;
          RefreshFilter();
          SetStatus($"{State.AllGames.Count} games detected! Your wallet sends its regards.");
        } else LoadData();
      } catch (Exception ex) {
        DisplayAlert($"Error returning to game list: {ex.Message}", true);
        SLAM.Reborn.App.LogCrash(ex, "Back_Click");
      }
    }
    private async void SetGameBackgroundImage(uint appId) {
      if (GameBackgroundImage == null) return;
      CancelAndDisposeCts(ref _gameBgCts);
      _gameBgCts = new CancellationTokenSource();
      var token = _gameBgCts.Token;
      BitmapImage bitmap = null;
      try {
        string cacheDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache", "backgrounds");
        string bgPath = Path.Combine(cacheDir, $"{appId}.jpg");
        bitmap = await ImageCacheHelper.GetImageAsync(null, bgPath, token);
        if (bitmap == null && !token.IsCancellationRequested) {
          string bgUrl = null;
          using (var client = new WebClient())
          using (token.Register(() => client.CancelAsync())) {
            client.Headers["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";
            string url = string.Format(SteamConstants.AppDetailsApiUrl, appId);
            string json = await client.DownloadStringTaskAsync(url);
            var data = Newtonsoft.Json.Linq.JObject.Parse(json);
            var gameData = data[appId.ToString()];
            if (gameData != null && (bool)gameData["success"]) bgUrl = (string)gameData["data"]?["background"];
          }
          if (!string.IsNullOrEmpty(bgUrl) && !token.IsCancellationRequested) bitmap = await ImageCacheHelper.GetImageAsync(bgUrl, bgPath, token);
        }
      } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Steam API Background fetch error: {ex.Message}"); }
      if (token.IsCancellationRequested || State.SelectedGameId != appId || HomeView.Visibility == Visibility.Visible) return;
      if (bitmap == null) bitmap = new BitmapImage(new Uri(DefaultBackgroundUri));
      GameBackgroundImage.Source = bitmap;
      GameBackgroundImage.Visibility = Visibility.Visible;
    }
    private async void RefreshGame_Click(object sender, RoutedEventArgs e) => await LoadGameDataAsync(false);
    private async void Store_Click(object sender, RoutedEventArgs e) {
      if (_IsSwitchingContext || _SteamClient == null) return;
      if (State.Achievements != null) {
        int unlockCount = State.Achievements.Count(a => !a.OriginalIsAchieved && a.IsAchieved);
        if (unlockCount > 2) {
          var warning = new WarningWindow($"You're about to pop {unlockCount} achievements at once. That's very efficient, but also suspicious. Why not use the Timer Mode to look like a human?", "I am a machine!", "I am smart!", "The \"reckless\" set");
          warning.ShowDialog();
          if (!warning.IsConfirmed) return;
        }
      }
      bool success = true;
      foreach (var ach in State.Achievements) {
        if (!_SteamClient.SteamUserStats.SetAchievement(ach.Id, ach.IsAchieved)) success = false;
      }
      if (success && _SteamClient.SteamUserStats.StoreStats()) {
        DisplayAlert("Changes stored successfully!", false);
        await LoadGameDataAsync(false);
      } else DisplayAlert("Failed to store changes.", true);
    }
    private void ClearSearch_Click(object sender, RoutedEventArgs e) { SearchBox.Text = string.Empty; }
    private void Help_Click(object sender, RoutedEventArgs e) => LaunchUrl("https://demonishan.github.io/SuperLazyAchievementManager/");
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Refresh_Click(object sender, RoutedEventArgs e) {
      State.AllGames.Clear();
      HomeLoadingOverlay.Visibility = Visibility.Visible;
      LoadData();
    }
    private void SetGameFilter(ToggleButton activeBtn) {
      if (!SelectSingleToggleButton(activeBtn, FilterGamesBtn, FilterModsBtn, FilterDemosBtn, FilterDlcBtn)) return;
      _WantGames = FilterGamesBtn.IsChecked == true;
      _WantMods = FilterModsBtn.IsChecked == true;
      _WantDemos = FilterDemosBtn.IsChecked == true;
      _WantDlc = FilterDlcBtn.IsChecked == true;
      RefreshFilter();
    }
    private void GameFilterToggle_Click(object sender, RoutedEventArgs e) {
      if (sender is ToggleButton btn) SetGameFilter(btn);
    }
    private void AchievementFilterToggle_Click(object sender, RoutedEventArgs e) {
      if (sender == FilterWithAchievementsBtn) SetFilterMode(AppState.GameFilterMode.WithAchievements);
      else if (sender == FilterWithoutAchievementsBtn) SetFilterMode(AppState.GameFilterMode.WithoutAchievements);
    }
    public static readonly DependencyProperty IsTimerModeProperty = DependencyProperty.Register("IsTimerMode", typeof(bool), typeof(MainWindow), new PropertyMetadata(false));
    public bool IsTimerMode {
      get { return (bool)GetValue(IsTimerModeProperty); }
      set {
        SetValue(IsTimerModeProperty, value);
        UpdateTimerUIState();
      }
    }
    private void UpdateTimerUIState() {
      var visibility = IsTimerMode ? Visibility.Collapsed : Visibility.Visible;
      if (BulkActionsButton != null) BulkActionsButton.Visibility = visibility;
      if (AchievementSearchRow != null) AchievementSearchRow.Visibility = Visibility.Visible;
      if (RefreshButton != null) RefreshButton.Visibility = visibility;
      if (SaveButton != null) SaveButton.Visibility = visibility;
      if (FilterButtonsPanel != null) FilterButtonsPanel.Visibility = visibility;
      if (FilterAllBtn != null) FilterAllBtn.Visibility = visibility;
      bool hasHidden = State.Achievements != null && State.Achievements.Any(x => x.IsHiddenLocked);
      if (RevealHiddenBtn != null) RevealHiddenBtn.Visibility = hasHidden ? Visibility.Visible : Visibility.Collapsed;
      if (StartTimerButton != null) StartTimerButton.Visibility = IsTimerMode ? Visibility.Visible : Visibility.Collapsed;
      if (StopTimerButton != null) StopTimerButton.Visibility = Visibility.Collapsed;
      if (RandomTimerButton != null) RandomTimerButton.Visibility = IsTimerMode ? Visibility.Visible : Visibility.Collapsed;
      if (ExactTimeButton != null) ExactTimeButton.Visibility = IsTimerMode ? Visibility.Visible : Visibility.Collapsed;
      if (!IsTimerMode && SortFilter != null) SortFilter.Visibility = Visibility.Visible;
      if (EnableTimerText != null) EnableTimerText.Text = IsTimerMode ? "Normal Mode" : "Timer Mode";
    }
    public static readonly DependencyProperty IsTimerRunningProperty = DependencyProperty.Register("IsTimerRunning", typeof(bool), typeof(MainWindow), new PropertyMetadata(false));
    public bool IsTimerRunning {
      get { return (bool)GetValue(IsTimerRunningProperty); }
      set { SetValue(IsTimerRunningProperty, value); }
    }
    public static readonly DependencyProperty AreModificationsAllowedProperty = DependencyProperty.Register("AreModificationsAllowed", typeof(bool), typeof(MainWindow), new PropertyMetadata(true));
    public bool AreModificationsAllowed {
      get { return (bool)GetValue(AreModificationsAllowedProperty); }
      set { SetValue(AreModificationsAllowedProperty, value); }
    }
    private void UpdateStatsMessage() {
      int unlocked = State.Achievements.Count(x => x.IsAchieved);
      int total = State.Achievements.Count;
      int locked = total - unlocked;
      if (!AreModificationsAllowed) SetStatus("These achievements are protected! SLAM is lazy, not magical. Can't touch 'em.");
      else {
        if (unlocked == total && total > 0) SetStatus($"Unlocked all {total}. Please, touch some grass.");
        else if (unlocked == 0 && total > 0) SetStatus($"0 down, {total} to go. Do you even play this game?");
        else SetStatus($"{unlocked} out of {total} popped. Standing between me and my nap are the remaining {locked}.");
      }
    }
    private void UpdatePlayTimeDisplay() {
      if (SelectedGamePlayTime == null) return;
      SelectedGamePlayTime.Visibility = Visibility.Collapsed;
      SelectedGamePlayTime.Text = "";
      try {
        if (_SteamClient == null) return;
        int currentPlayTime = _StartPlayTimeMinutes;
        if (_SessionStartTime != DateTime.MinValue) {
          currentPlayTime += (int)(DateTime.Now - _SessionStartTime).TotalMinutes;
        }
        if (currentPlayTime > 0) {
          int hours = currentPlayTime / 60;
          int minutes = currentPlayTime % 60;
          string text = minutes == 0 ? $"Played: {hours}h" : $"Played: {hours}h {minutes}m";
          text += " | Last Played: Today";
          SelectedGamePlayTime.Text = text;
          SelectedGamePlayTime.Visibility = Visibility.Visible;
        }
      } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Game Activity Format error: {ex.Message}"); }
    }
    private List<AchievementViewModel> GetLockedTimerTargets() {
      var source = _AchievementView != null ? _AchievementView.Cast<AchievementViewModel>() : State.Achievements;
      return source.Where(a => !a.IsAchieved).ToList();
    }
    private void EnableTimer_Click(object sender, RoutedEventArgs e) {
      IsTimerMode = !IsTimerMode;
      if (IsTimerMode) {
        if (SortFilter != null) SortFilter.SelectedIndex = 0;
        if (_AchievementView != null) {
          _AchievementView.SortDescriptions.Clear();
          var lcv = _AchievementView as ListCollectionView;
          if (lcv != null) lcv.CustomSort = null;
          ApplySortByTag("Rarity_Desc");
          _AchievementView.Refresh();
        }
        ResetAchievementFilterToggles(true);
        UpdateTimerMetadata();
        RefreshAchievementFilter();
        SetStatus("Drag and drop the achievements, set the delay in minutes, and 'Start Timer'.");
      } else {
        CancelAndDisposeCts(ref _timerCts);
        _IsTimerActive = false;
        _IsTimerPaused = false;
        UpdateTimerButtonState();
        UpdateStatsMessage();
        ResetAchievementFilterToggles();
        RefreshAchievementFilter();
      }
    }
    private void RandomTimerButton_Click(object sender, RoutedEventArgs e) {
      RandomTimerPopup.IsOpen = true;
    }
    private void ApplyRandomTimer_Click(object sender, RoutedEventArgs e) {
      if (int.TryParse(RandMinInput.Text, out int min) && int.TryParse(RandMaxInput.Text, out int max)) {
        if (min > max) {
          int temp = min;
          min = max;
          max = temp;
        }
        foreach (var ach in GetLockedTimerTargets()) ach.TimerMinutes = _random.Next(min, max + 1).ToString();
        UpdateTimerMetadata();
        if (RandomTimerPopup != null) RandomTimerPopup.IsOpen = false;
      } else DisplayAlert("Math is hard. Please use actual numbers so I don't have to think.", true);
    }
    private void SmartRandom_Click(object sender, RoutedEventArgs e) {
      RandomTimerPopup.IsOpen = false;
      SmartRandomize();
    }
    private void SmartRandomize() {
      if (int.TryParse(RandMinInput.Text, out int min) && int.TryParse(RandMaxInput.Text, out int max)) {
        if (min > max) {
          int temp = min;
          min = max;
          max = temp;
        }
        var achievementsToProcess = GetLockedTimerTargets();
        if (achievementsToProcess.Count == 0) return;
        achievementsToProcess = achievementsToProcess.OrderBy(a => _random.Next()).ToList();
        double step = (achievementsToProcess.Count > 1) ? (double)(max - min) / (achievementsToProcess.Count - 1) : 0;
        double currentMinutes = min;
        foreach (var ach in achievementsToProcess) {
          ach.TimerMinutes = Math.Round(currentMinutes).ToString();
          currentMinutes += step;
        }
        UpdateTimerMetadata();
      } else DisplayAlert("Invalid min/max values. Please enter numbers.", true);
    }
    private void ExactTimeButton_Click(object sender, RoutedEventArgs e) {
      ExactTimePopup.IsOpen = true;
    }
    private void ApplyExactTime_Click(object sender, RoutedEventArgs e) {
      if (!int.TryParse(ExactHourInput.Text, out int hours) || !int.TryParse(ExactMinuteInput.Text, out int minutes) || hours < 0 || minutes < 0) {
        DisplayAlert("Invalid hour or minute. Please enter positive numbers.", true);
        return;
      }
      var achievementsToProcess = GetLockedTimerTargets();
      int achievementCount = achievementsToProcess.Count;
      if (achievementCount == 0) {
        DisplayAlert("No achievements to process.", false);
        ExactTimePopup.IsOpen = false;
        return;
      }
      int totalMinutes = (hours * 60) + minutes;
      if (totalMinutes < achievementCount) {
        DisplayAlert($"Total time ({totalMinutes}m) is less than the number of achievements ({achievementCount}). Please increase the time.", true);
        return;
      }
      var weights = new List<double>();
      double totalWeight = 0;
      double minWeight = 10;
      double weightRange = 100;
      if (ExactDiffSmall?.IsChecked == true) {
        minWeight = 80;
        weightRange = 40;
      } else if (ExactDiffLarge?.IsChecked == true) {
        minWeight = 1;
        weightRange = 1000;
      }
      for (int i = 0; i < achievementCount; i++) {
        double w = _random.NextDouble() * weightRange + minWeight;
        weights.Add(w);
        totalWeight += w;
      }
      weights.Sort();
      var parts = new List<int>();
      int sum = 0;
      for (int i = 0; i < achievementCount; i++) {
        int val = (int)Math.Max(1, Math.Round((weights[i] / totalWeight) * totalMinutes));
        parts.Add(val);
        sum += val;
      }
      int diff = totalMinutes - sum;
      while (diff > 0) {
        parts[_random.Next(0, achievementCount)]++;
        diff--;
      }
      while (diff < 0) {
        int idx = _random.Next(0, achievementCount);
        if (parts[idx] > 1) {
          parts[idx]--;
          diff++;
        }
      }
      parts.Sort();
      for (int i = 0; i < achievementCount; i++) achievementsToProcess[i].TimerMinutes = parts[i].ToString();
      UpdateTimerMetadata();
      ExactTimePopup.IsOpen = false;
    }
    private bool _IsTimerActive = false;
    private bool _IsTimerPaused = false;
    private void UpdateTimerButtonState() {
      if (!_IsTimerActive) {
        StartTimerText.Text = "Start Timer";
        StartTimerIcon.Data = (Geometry)FindResource("Icon.Play");
      } else if (_IsTimerPaused) {
        StartTimerText.Text = "Resume Timer";
        StartTimerIcon.Data = (Geometry)FindResource("Icon.Play");
      } else {
        StartTimerText.Text = "Pause Timer";
        StartTimerIcon.Data = (Geometry)FindResource("Icon.Pause");
      }
    }
    private void UpdateProtectionState() {
      if (!AreModificationsAllowed) {
        if (BulkActionsButton != null) BulkActionsButton.Visibility = Visibility.Collapsed;
        if (EnableTimerButton != null) EnableTimerButton.Visibility = Visibility.Collapsed;
        if (SaveButton != null) SaveButton.Visibility = Visibility.Collapsed;
      } else {
        var vis = IsTimerMode ? Visibility.Collapsed : Visibility.Visible;
        if (BulkActionsButton != null) BulkActionsButton.Visibility = vis;
        if (EnableTimerButton != null) EnableTimerButton.Visibility = Visibility.Visible;
        if (SaveButton != null) SaveButton.Visibility = vis;
      }
    }
    private async void StartTimer_Click(object sender, RoutedEventArgs e) {
      if (_IsTimerActive) {
        _IsTimerPaused = !_IsTimerPaused;
        UpdateTimerButtonState();
        return;
      }
      var achievements = _AchievementView.Cast<AchievementViewModel>().ToList();
      if (!achievements.Any()) {
        DisplayAlert("No achievements in the collection.", true);
        return;
      }
      CancelAndDisposeCts(ref _timerCts);
      _timerCts = new CancellationTokenSource();
      var token = _timerCts.Token;
      try {
        SetTimerUIState(true);
        int processedCount = await RunTimerSequence(achievements, token);
        if (!token.IsCancellationRequested && _IsTimerActive) {
          if (processedCount == 0) DisplayAlert("I can't find any timers. I can't read your mind, you have to type the numbers.", false);
          else DisplayAlert($"Job's done! I unlocked {processedCount} achievements for you. You're welcome.", false);
        }
      } catch (OperationCanceledException) {
      } catch (Exception ex) {
        DisplayAlert($"Error running timer: {ex.Message}", true);
      } finally {
        CancelAndDisposeCts(ref _timerCts);
        SetTimerUIState(false);
      }
    }
    private void SetTimerUIState(bool active) {
      _IsTimerActive = active;
      _IsTimerPaused = false;
      IsTimerRunning = active;
      UpdateTimerButtonState();
      if (active) {
        if (EnableTimerButton != null) EnableTimerButton.Visibility = Visibility.Collapsed;
        if (RandomTimerButton != null) RandomTimerButton.Visibility = Visibility.Collapsed;
        if (ExactTimeButton != null) ExactTimeButton.Visibility = Visibility.Collapsed;
        if (SortFilter != null) SortFilter.Visibility = Visibility.Collapsed;
        if (StopTimerButton != null) StopTimerButton.Visibility = Visibility.Visible;
      } else {
        if (EnableTimerButton != null) EnableTimerButton.Visibility = Visibility.Visible;
        if (StopTimerButton != null) StopTimerButton.Visibility = Visibility.Collapsed;
        if (IsTimerMode) {
          if (RandomTimerButton != null) RandomTimerButton.Visibility = Visibility.Visible;
          if (ExactTimeButton != null) ExactTimeButton.Visibility = Visibility.Visible;
          if (SortFilter != null) SortFilter.Visibility = Visibility.Visible;
        }
      }
    }
    private void StopTimer_Click(object sender, RoutedEventArgs e) {
      if (_IsTimerActive || _IsTimerPaused) {
        CancelAndDisposeCts(ref _timerCts);
        SetTimerUIState(false);
        UpdateStatsMessage();
      }
    }
    private void UpdateProgressBar() {
      if (AchievementProgressBar == null) return;
      int unlocked = State.Achievements.Count(x => x.IsAchieved);
      int total = State.Achievements.Count;
      AchievementProgressBar.Value = total > 0 ? (double)unlocked / total * 100 : 0;
    }
    private void UnlockTimedAchievement(AchievementViewModel ach) {
      ach.IsAchieved = true;
      SetStatus($"Unlocked '{ach.Name}'!");
      if (_SteamClient.SteamUserStats.SetAchievement(ach.Id, true)) _SteamClient.SteamUserStats.StoreStats();
      _AchievementView.Refresh();
      UpdateTimerMetadata();
      UpdateProgressBar();
    }
    private async Task<int> RunTimerSequence(List<AchievementViewModel> achievements, CancellationToken token) {
      int count = 0;
      foreach (var ach in achievements) {
        if (token.IsCancellationRequested || !_IsTimerActive) break;
        if (ach.IsAchieved) continue;
        if (!double.TryParse(ach.TimerMinutes, out double minutes) || minutes < 0) continue;
        if (minutes == 0) {
          if (token.IsCancellationRequested || !_IsTimerActive) break;
          UnlockTimedAchievement(ach);
          count++;
          await Task.Delay(500, token);
          continue;
        }
        int totalSeconds = (int)(minutes * 60);
        while (totalSeconds > 0) {
          if (token.IsCancellationRequested || !_IsTimerActive) break;
          while (_IsTimerPaused) {
            SetStatus("Timer Paused");
            await Task.Delay(200, token);
            if (token.IsCancellationRequested || !_IsTimerActive) break;
          }
          if (token.IsCancellationRequested || !_IsTimerActive) break;
          await Dispatcher.InvokeAsync(() => UpdateTimerMetadata(ach, totalSeconds / 60.0));
          SetStatus($"Unlocking '{ach.Name}' in {TimeSpan.FromSeconds(totalSeconds):mm\\:ss}...");
          await Task.Delay(1000, token);
          totalSeconds--;
        }
        if (token.IsCancellationRequested || !_IsTimerActive) break;
        UnlockTimedAchievement(ach);
        count++;
        await Task.Delay(1000, token);
      }
      return count;
    }
    private Point _startPoint;
    private bool _isDraggingPossible;
    private void AchievementList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
      _isDraggingPossible = false;
      if (!IsTimerMode || IsTimerRunning) return;
      var sourceElement = e.OriginalSource as DependencyObject;
      if (FindAncestor<TextBoxBase>(sourceElement) != null) return;
      if (FindAncestor<ListViewItem>(sourceElement) == null) return;
      _startPoint = e.GetPosition(null);
      _isDraggingPossible = true;
    }
    private void AchievementList_PreviewMouseMove(object sender, MouseEventArgs e) {
      if (!IsTimerMode || IsTimerRunning || e.LeftButton != MouseButtonState.Pressed) {
        _isDraggingPossible = false;
        return;
      }
      if (!_isDraggingPossible) return;
      Point mousePos = e.GetPosition(null);
      Vector diff = _startPoint - mousePos;
      if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance) {
        if (!(sender is ListView listView)) return;
        ListViewItem listViewItem = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
        if (listViewItem == null) return;
        if (!(listView.ItemContainerGenerator.ItemFromContainer(listViewItem) is AchievementViewModel contact)) return;
        _isDraggingPossible = false;
        DataObject dragData = new DataObject("myFormat", contact);
        DragDrop.DoDragDrop(listViewItem, dragData, DragDropEffects.Move);
      }
    }
    private void AchievementList_DragOver(object sender, DragEventArgs e) {
      if (!IsTimerMode || IsTimerRunning || !e.Data.GetDataPresent("myFormat")) e.Effects = DragDropEffects.None;
      else e.Effects = DragDropEffects.Move;
      e.Handled = true;
    }
    private void AchievementList_Drop(object sender, DragEventArgs e) {
      if (!IsTimerMode || IsTimerRunning || !e.Data.GetDataPresent("myFormat")) return;
      AchievementViewModel source = e.Data.GetData("myFormat") as AchievementViewModel;
      ListViewItem targetItem = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
      AchievementViewModel target = targetItem != null && sender is ListView listView
        ? listView.ItemContainerGenerator.ItemFromContainer(targetItem) as AchievementViewModel
        : null;
      if (source == null || target == null || source == target) return;
      var lcv = _AchievementView as ListCollectionView;
      bool isSorted = _AchievementView != null && (_AchievementView.SortDescriptions.Count > 0 || (lcv != null && lcv.CustomSort != null));
      if (isSorted) {
        var visibleSorted = _AchievementView.Cast<AchievementViewModel>().ToList();
        var visibleSet = new HashSet<AchievementViewModel>(visibleSorted);
        var remaining = State.Achievements.Where(a => !visibleSet.Contains(a)).ToList();
        _AchievementView.SortDescriptions.Clear();
        if (lcv != null) lcv.CustomSort = null;
        if (SortFilter != null) SortFilter.SelectedIndex = 0;
        State.Achievements.Clear();
        foreach (var item in visibleSorted) State.Achievements.Add(item);
        foreach (var item in remaining) State.Achievements.Add(item);
      }
      int oldIndex = State.Achievements.IndexOf(source);
      int newIndex = State.Achievements.IndexOf(target);
      if (oldIndex != -1 && newIndex != -1) {
        State.Achievements.Move(oldIndex, newIndex);
        UpdateTimerMetadata();
      }
    }
    private void TimerDelay_TextChanged(object sender, TextChangedEventArgs e) => UpdateTimerMetadata();
    private static bool TryGetEffectiveMinutes(AchievementViewModel ach, AchievementViewModel activeItem, double activeRemainingMinutes, out double minutes) {
      if (activeItem != null && ach == activeItem && activeRemainingMinutes >= 0) {
        minutes = activeRemainingMinutes;
        return true;
      }
      return double.TryParse(ach.TimerMinutes, out minutes);
    }
    private void UpdateTimerMetadata(AchievementViewModel activeItem = null, double activeRemainingMinutes = -1) {
      if (_AchievementView == null) return;
      DateTime endTime = DateTime.Now;
      foreach (AchievementViewModel ach in _AchievementView) {
        if (ach.IsAchieved) continue;
        if (TryGetEffectiveMinutes(ach, activeItem, activeRemainingMinutes, out double minutes) && minutes > 0) endTime = endTime.AddMinutes(minutes).AddSeconds(1);
      }
      bool showDate = endTime.Date > DateTime.Now.Date;
      int i = 1;
      DateTime projection = DateTime.Now;
      foreach (AchievementViewModel ach in _AchievementView) {
        ach.Index = i++;
        if (ach.IsAchieved) {
          ach.ETA = "";
          continue;
        }
        bool isParsed = TryGetEffectiveMinutes(ach, activeItem, activeRemainingMinutes, out double minutes);
        if (isParsed && minutes > 0) {
          projection = projection.AddMinutes(minutes);
          ach.ETA = showDate ? $"{projection:d MMMM} - {projection:t}" : $"{projection:t}";
          projection = projection.AddSeconds(1);
        } else if (isParsed && minutes == 0) ach.ETA = showDate ? $"{projection:d MMMM} - {projection:t}" : $"{projection:t}";
        else ach.ETA = "";
      }
    }
    private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject {
      while (current != null) {
        if (current is T match) return match;
        if (current is Visual || current is System.Windows.Media.Media3D.Visual3D) current = VisualTreeHelper.GetParent(current);
        else current = LogicalTreeHelper.GetParent(current);
      }
      return null;
    }
  }
}