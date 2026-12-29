using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SAM.API;
namespace SLAM.Reborn {
  public static class AppInfoReader {
    public static List<GameInfo> GetGames(string steamPath) {
      var games = new List<GameInfo>();
      if (string.IsNullOrEmpty(steamPath)) return games;
      var seenAppIds = new HashSet<uint>();
      var appInfoDir = Path.Combine(steamPath, "appcache", "appinfo");
      if (Directory.Exists(appInfoDir)) {
        try {
          foreach (var shardPath in Directory.EnumerateFiles(appInfoDir, "appinfo_*.vdf"))
            ReadAppInfoFile(shardPath, games, seenAppIds);
        } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"AppInfoReader directory error: {ex.Message}"); }
      }
      var legacyPath = Path.Combine(steamPath, "appcache", "appinfo.vdf");
      if (File.Exists(legacyPath)) ReadAppInfoFile(legacyPath, games, seenAppIds);
      return games;
    }
    private static void ReadAppInfoFile(string appInfoPath, List<GameInfo> games, HashSet<uint> seenAppIds) {
      try {
        using (var fs = new FileStream(appInfoPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new BinaryReader(fs)) {
          if (fs.Length < 8) return;
          var magic = reader.ReadUInt32();
          var version = magic & 0xFF;
          var magicHeader = magic >> 8;
          bool isNewFormat = (magicHeader == 0x075644);
          if (!isNewFormat && magic != 0x27564446 && magic != 0x28564446 && magic != 0x29564446)
            throw new Exception($"Unknown magic: {magic:X}");
          reader.ReadUInt32();
          if (isNewFormat && version >= 42) {
            ReadV42Shard(fs, reader, games, seenAppIds);
            return;
          }
          string[] stringTable = null;
          if (isNewFormat && version >= 41) {
            var stringTableOffset = reader.ReadInt64();
            var currentPos = fs.Position;
            fs.Position = stringTableOffset;
            var stringCount = reader.ReadUInt32();
            stringTable = new string[stringCount];
            for (int i = 0; i < stringCount; i++) stringTable[i] = ReadNullTerminatedString(fs);
            fs.Position = currentPos;
          }
          while (fs.Position < fs.Length) {
            var appId = reader.ReadUInt32();
            if (appId == 0) break;
            var size = reader.ReadUInt32();
            var nextPos = fs.Position + size;
            if (nextPos > fs.Length) break;
            try {
              fs.Seek(40, SeekOrigin.Current);
              if (isNewFormat && version >= 40) fs.Seek(20, SeekOrigin.Current);
              var kv = new KeyValue();
              kv.ReadAsBinary(fs, stringTable);
              TryAddGameFromKeyValue(appId, kv, games, seenAppIds);
            } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"AppInfoReader inner parse error: {ex.Message}"); }
            fs.Position = nextPos;
          }
        }
      } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"AppInfoReader outer error: {ex.Message}"); }
    }
    private static void ReadV42Shard(FileStream fs, BinaryReader reader, List<GameInfo> games, HashSet<uint> seenAppIds) {
      if (fs.Length < 44) return;
      reader.ReadUInt32();
      reader.ReadUInt32();
      var appCount = reader.ReadUInt32();
      var indexSize = reader.ReadUInt32();
      var stringCount = reader.ReadUInt32();
      var stringTableSize = reader.ReadUInt32();
      reader.ReadUInt32();
      reader.ReadUInt32();
      reader.ReadUInt32();
      if (appCount == 0 || indexSize == 0) return;
      uint entrySize = indexSize / appCount;
      if (entrySize < 12) return;
      var entries = new (uint AppId, uint Offset, uint Size)[appCount];
      for (uint i = 0; i < appCount; i++) {
        long entryPos = fs.Position;
        if (entryPos + entrySize > fs.Length) return;
        uint appId = reader.ReadUInt32();
        uint offset = reader.ReadUInt32();
        uint size = reader.ReadUInt32();
        entries[i] = (appId, offset, size);
        fs.Position = entryPos + entrySize;
      }
      long stringTableStart = 44L + indexSize;
      if (stringTableStart + stringTableSize > fs.Length) return;
      fs.Position = stringTableStart;
      var stringTable = new string[stringCount];
      for (uint i = 0; i < stringCount; i++) stringTable[i] = ReadNullTerminatedString(fs);
      long dataStart = stringTableStart + stringTableSize;
      foreach (var entry in entries) {
        if (entry.Size <= 20) continue;
        long kvPos = dataStart + entry.Offset + 20;
        if (kvPos >= fs.Length) continue;
        try {
          fs.Position = kvPos;
          var kv = new KeyValue();
          kv.ReadAsBinary(fs, stringTable);
          TryAddGameFromKeyValue(entry.AppId, kv, games, seenAppIds);
        } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"AppInfoReader v42 inner parse error: {ex.Message}"); }
      }
    }
    private static void TryAddGameFromKeyValue(uint appId, KeyValue kv, List<GameInfo> games, HashSet<uint> seenAppIds) {
      if (seenAppIds.Contains(appId) || kv.Children == null || kv.Children.Count == 0) return;
      var root = kv.Children[0];
      var common = root["common"];
      var type = common["type"].AsString("").ToLowerInvariant();
      if (type != "game" && type != "dlc" && type != "demo" && type != "mod") return;
      bool hasAchievements = root["achievements"].Valid || root["common"]["achievements"].Valid || root["extended"]["achievements"].Valid;
      if (!hasAchievements && common["community_visible_stats"].AsBoolean(false)) hasAchievements = true;
      if (!hasAchievements && common["category"].Valid && common["category"].Children != null) {
        foreach (var cat in common["category"].Children) {
          if (cat.Name.Contains("22")) {
            hasAchievements = true;
            break;
          }
        }
      }
      var name = common["name"].AsString($"App {appId}");
      string gameType = type == "demo" || type == "mod" || type == "dlc" ? type : "normal";
      seenAppIds.Add(appId);
      games.Add(new GameInfo { Id = appId, Name = name, Type = gameType, ImageUrl = $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg", HasAchievements = hasAchievements });
    }
    private static string ReadNullTerminatedString(Stream stream) {
      var bytes = new List<byte>();
      int b;
      while ((b = stream.ReadByte()) > 0) bytes.Add((byte)b);
      return Encoding.UTF8.GetString(bytes.ToArray());
    }
  }
}
