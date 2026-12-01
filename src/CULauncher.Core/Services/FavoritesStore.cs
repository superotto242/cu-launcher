using System.Text;
using System.Text.Json;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>收藏夹的存取。全局一份（data\favorites.json），换游戏实例也还在。</summary>
public sealed class FavoritesStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private static FavoritesStore? _current;

    public static FavoritesStore Current => _current ??= Load();

    public static string FilePath => Path.Combine(AppPaths.DataDir, "favorites.json");

    public List<FavoriteItem> Items { get; } = new();

    public int Count => Items.Count;

    public static FavoritesStore Load()
    {
        var store = new FavoritesStore();
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath, Encoding.UTF8);
                var list = JsonSerializer.Deserialize<List<FavoriteItem>>(json, JsonOpts);
                if (list is not null) store.Items.AddRange(list.Where(i => !string.IsNullOrWhiteSpace(i.Key)));
            }
        }
        catch
        {
            // 文件坏了就重来一份，别让整个界面起不来
            try { File.Move(FilePath, FilePath + ".bad", overwrite: true); } catch { }
        }
        store.SortByAdded();
        return store;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var json = JsonSerializer.Serialize(Items, JsonOpts);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { }
    }

    public bool Contains(string? key) =>
        !string.IsNullOrWhiteSpace(key) && Items.Any(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public FavoriteItem? Get(string? key) =>
        string.IsNullOrWhiteSpace(key) ? null : Items.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>切换收藏状态；返回 true 表示现在是「已收藏」。</summary>
    public bool Toggle(OnlineMod mod)
    {
        var key = KeyOf(mod);
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (Contains(key))
        {
            Remove(key);
            return false;
        }
        Add(mod);
        return true;
    }

    public static string KeyOf(OnlineMod mod) =>
        string.IsNullOrWhiteSpace(mod.Key)
            ? ""
            : mod.Key.Trim().ToLowerInvariant();

    public void Add(OnlineMod mod, string? note = null)
    {
        var key = KeyOf(mod);
        if (string.IsNullOrWhiteSpace(key) || Contains(key)) return;
        Items.Add(new FavoriteItem
        {
            Key = key,
            Name = mod.Name,
            Author = mod.Author,
            SourceType = mod.SourceType.ToString(),
            NexusModId = long.TryParse(mod.NexusModId, out var nid) ? nid : null,
            GitHubRepo = mod.GitHubRepo,
            Version = mod.Version,
            Url = mod.PageUrl,
            ImageUrl = mod.ImageUrl,
            AddedAt = DateTime.Now,
            Note = note,
        });
        Save();
    }

    public void Remove(string key)
    {
        var item = Get(key);
        if (item is null) return;
        Items.Remove(item);
        Save();
    }

    public void Clear()
    {
        Items.Clear();
        Save();
    }

    public void SortByAdded() =>
        Items.Sort((a, b) => b.AddedAt.CompareTo(a.AddedAt));

    /// <summary>导出成 JSON 文本（给用户拿走/分享）。</summary>
    public string ExportJson()
    {
        SortByAdded();
        return JsonSerializer.Serialize(Items, JsonOpts);
    }

    /// <summary>从一个 JSON 文本导入，返回 (新增, 跳过)。</summary>
    public (int added, int skipped) ImportJson(string json)
    {
        var list = JsonSerializer.Deserialize<List<FavoriteItem>>(json, JsonOpts);
        if (list is null) return (0, 0);
        int added = 0, skipped = 0;
        foreach (var item in list)
        {
            if (string.IsNullOrWhiteSpace(item.Key) || Contains(item.Key)) { skipped++; continue; }
            if (item.AddedAt == default) item.AddedAt = DateTime.Now;
            Items.Add(item);
            added++;
        }
        if (added > 0) Save();
        return (added, skipped);
    }
}
