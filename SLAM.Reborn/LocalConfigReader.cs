using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
namespace SLAM.Reborn {
  public static class LocalConfigReader {
    private static readonly Regex KeyValueRegex = new Regex("^\"(?<key>[^\"]+)\"(\\s*\"(?<value>[^\"]+)\")?$", RegexOptions.Compiled);
    public struct GamePlayStats {
      public int PlayTimeMinutes;
      public long LastPlayedTime;
    }
    public static GamePlayStats GetAppStats(string steamInstallPath, uint accountId, uint appId) {
      var stats = new GamePlayStats();
      try {
        string localConfigPath = Path.Combine(steamInstallPath, "userdata", accountId.ToString(), "config", "localconfig.vdf");
        if (!File.Exists(localConfigPath)) return stats;
        return ParseStatsFromVdf(File.ReadLines(localConfigPath), appId.ToString());
      } catch { return stats; }
    }
    private static GamePlayStats ParseStatsFromVdf(IEnumerable<string> lines, string appId) {
      var stats = new GamePlayStats();
      string[] desiredPath = { "userlocalconfigstore", "software", "valve", "steam", "apps", appId.ToLowerInvariant() };
      var currentPath = new List<string>();
      string pendingKey = null;
      foreach (string rawLine in lines) {
        string line = rawLine.Trim();
        if (string.IsNullOrEmpty(line) || line.StartsWith("//")) continue;
        if (line == "{") {
          currentPath.Add(pendingKey != null ? pendingKey.ToLowerInvariant() : "<unknown>");
          pendingKey = null;
          continue;
        }
        if (line == "}") {
          if (currentPath.Count > 0) currentPath.RemoveAt(currentPath.Count - 1);
          continue;
        }
        var match = KeyValueRegex.Match(line);
        if (match.Success) {
          string key = match.Groups["key"].Value;
          string value = match.Groups["value"].Success ? match.Groups["value"].Value : null;
          if (value == null) pendingKey = key;
          else {
            if (IsPathMatch(currentPath, desiredPath)) {
              if (key.Equals("PlayTime", StringComparison.OrdinalIgnoreCase)) int.TryParse(value, out stats.PlayTimeMinutes);
              else if (key.Equals("LastPlayed", StringComparison.OrdinalIgnoreCase)) long.TryParse(value, out stats.LastPlayedTime);
            }
            pendingKey = null;
          }
        }
      }
      return stats;
    }
    private static bool IsPathMatch(List<string> currentPath, string[] desiredPath) {
      if (currentPath.Count != desiredPath.Length) return false;
      for (int i = 0; i < desiredPath.Length; i++) if (currentPath[i] != desiredPath[i]) return false;
      return true;
    }
  }
}
