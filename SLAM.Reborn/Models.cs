using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
namespace SLAM.Reborn {
  public class AppConfig {
    public List<uint> FavoriteGames { get; set; } = new List<uint>();
  }
  public class GameInfo {
    public uint Id { get; set; }
    public string Name { get; set; }
    public string Type { get; set; }
    public string ImageUrl { get; set; }
    public ImageSource CachedIcon { get; set; }
    public bool HasAchievements { get; set; }
    public bool IsInstalled { get; set; }
  }
  public class GameViewModel : INotifyPropertyChanged {
    public uint Id { get; set; }
    public string Name { get; set; }
    public string Type { get; set; }
    public bool IsInstalled { get; set; }
    private bool _IsFavorite;
    public bool IsFavorite {
      get => _IsFavorite;
      set {
        if (_IsFavorite != value) {
          _IsFavorite = value;
          OnPropertyChanged(nameof(IsFavorite));
        }
      }
    }
    private ImageSource _Image;
    public ImageSource Image {
      get => _Image;
      set {
        if (_Image != value) {
          _Image = value;
          OnPropertyChanged(nameof(Image));
        }
      }
    }
    public event PropertyChangedEventHandler PropertyChanged;
    protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
  }
  public class AchievementViewModel : INotifyPropertyChanged {
    public string Id { get; set; }
    private string _Name;
    public string Name {
      get => _Name;
      set {
        if (_Name != value) {
          _Name = value;
          OnPropertyChanged(nameof(Name));
        }
      }
    }
    private string _Description;
    public string Description {
      get => _Description;
      set {
        if (_Description != value) {
          _Description = value;
          OnPropertyChanged(nameof(Description));
        }
      }
    }
    public string OriginalName { get; set; }
    public string OriginalDescription { get; set; }
    public bool OriginalIsAchieved { get; set; }
    public float GlobalPercent { get; set; }
    public string IconUrl { get; set; }
    public string RealIconUrl { get; set; }
    public ImageSource RealIcon { get; set; }
    public bool IsHiddenLocked { get; set; }
    private bool _IsBroken;
    public bool IsBroken {
      get => _IsBroken;
      set {
        if (_IsBroken != value) {
          _IsBroken = value;
          OnPropertyChanged(nameof(IsBroken));
        }
      }
    }
    private ImageSource _Icon;
    public ImageSource Icon {
      get => _Icon;
      set {
        if (_Icon != value) {
          _Icon = value;
          OnPropertyChanged(nameof(Icon));
        }
      }
    }
    private bool _IsAchieved;
    public bool IsAchieved {
      get => _IsAchieved;
      set {
        if (_IsAchieved != value) {
          _IsAchieved = value;
          OnPropertyChanged(nameof(IsAchieved));
        }
      }
    }
    private string _TimerMinutes = "10";
    public string TimerMinutes {
      get => _TimerMinutes;
      set {
        if (_TimerMinutes != value) {
          _TimerMinutes = value;
          OnPropertyChanged(nameof(TimerMinutes));
        }
      }
    }
    public DateTime? UnlockTime { get; set; }
    private int _Index;
    public int Index {
      get => _Index;
      set {
        if (_Index != value) {
          _Index = value;
          OnPropertyChanged(nameof(Index));
        }
      }
    }
    private string _ETA;
    public string ETA {
      get => _ETA;
      set {
        if (_ETA != value) {
          _ETA = value;
          OnPropertyChanged(nameof(ETA));
        }
      }
    }
    private int _Permission;
    public int Permission {
      get => _Permission;
      set {
        if (_Permission != value) {
          _Permission = value;
          OnPropertyChanged(nameof(Permission));
          OnPropertyChanged(nameof(IsProtected));
        }
      }
    }
    public bool IsProtected => Permission > 0;
    public bool IsHidden { get; set; }
    public event PropertyChangedEventHandler PropertyChanged;
    protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
  }
  public class AchievementDateSorter : System.Collections.IComparer {
    private readonly bool _descending;
    public AchievementDateSorter(bool descending) { _descending = descending; }
    public int Compare(object x, object y) {
      var a = x as AchievementViewModel;
      var b = y as AchievementViewModel;
      if (a == null || b == null) return 0;
      if (a.IsAchieved && !b.IsAchieved) return -1;
      if (!a.IsAchieved && b.IsAchieved) return 1;
      if (a.IsAchieved) {
        if (!a.UnlockTime.HasValue && !b.UnlockTime.HasValue) return 0;
        if (!a.UnlockTime.HasValue) return 1;
        if (!b.UnlockTime.HasValue) return -1;
        return _descending ? b.UnlockTime.Value.CompareTo(a.UnlockTime.Value) : a.UnlockTime.Value.CompareTo(b.UnlockTime.Value);
      } else return b.GlobalPercent.CompareTo(a.GlobalPercent);
    }
  }
  public class RarityColorConverter : IValueConverter {
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) {
      if (value is float percent) {
        string mode = parameter as string;
        if (mode == "Blur") return (percent < 1) ? UIConstants.RarityBlurLegendary : UIConstants.RarityBlurNormal;
        string hex = UIConstants.RarityColorLegendary;
        if (percent >= 40) hex = UIConstants.RarityColorCommon;
        else if (percent >= 20) hex = UIConstants.RarityColorUncommon;
        else if (percent >= 5) hex = UIConstants.RarityColorRare;
        else if (percent >= 1) hex = UIConstants.RarityColorEpic;
        Color color = (Color)ColorConverter.ConvertFromString(hex);
        if (mode == "Color") return color;
        return new SolidColorBrush(color);
      }
      if (parameter as string == "Blur") return 0.0;
      if (parameter as string == "Color") return Colors.Transparent;
      return new SolidColorBrush(Colors.Transparent);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
  }
}