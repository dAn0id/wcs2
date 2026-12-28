using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WCS2.Core;

namespace WCS2.Menus;

internal sealed record MenuPage(int SchemaVersion, string Id, string Title, MenuButton[] Entries,
    string Layout = "list", string? TitleKey = null);

internal sealed record MenuButton(string Id, string Label, string Action, string? Target = null,
    string Detail = "", string? LabelKey = null, string? DetailKey = null, string? Icon = null,
    string Color = "default", bool Visible = true, bool Disabled = false, bool AdminOnly = false,
    bool Selected = false, bool Active = false, int? Progress = null);

internal sealed class MenuSettings
{
    public int UiVersion { get; init; } = 2;
    public string? Main { get; init; }
    public bool SessionAlias { get; init; }
    public bool Dashboard { get; init; } = true;
    public string Language { get; init; } = "en";
    public string Theme { get; init; } = "classic";
    public string Size { get; init; } = "normal";
    public Dictionary<string, Dictionary<string, string>> Translations { get; init; } = new();
}

internal sealed class MenuCatalog
{
    internal const int MaxDepth = 8;
    internal static readonly string[] Layouts = ["home", "list", "tiles", "detail", "confirm"];
    internal static readonly string[] Actions = ["open_menu", "back", "show_rank", "show_session", "show_top",
        "players", "shop", "settings", "skills", "my_skills", "change_race", "race_info", "prestige",
        "level_bank", "original_main", "help", "admin", "weekly", "close"];
    internal static readonly string[] Colors = ["default", "red", "blue", "brown", "gold", "green"];
    internal readonly Dictionary<string, MenuPage> Pages = new(StringComparer.Ordinal);
    internal MenuSettings Settings { get; private set; } = new();
    internal readonly List<ConfigValidationIssue> Issues = new();
    internal bool StockHome { get; private set; }
    internal bool Valid => !Issues.Any(i => i.Severity == ConfigValidationSeverity.Error);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false
    };
    private static bool Id(string? id) => id != null && Regex.IsMatch(id, @"\A[a-z][a-z0-9_]{0,47}\z");
    private void Error(string file, string field, string message)
        => Issues.Add(new(ConfigValidationSeverity.Error, file, field, message));

    private T? Read<T>(string dir, string file) where T : class
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(dir, file));
            if (stream.Length > 65536) throw new InvalidDataException("Maximum file size is 64 KiB.");
            return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new JsonException("Expected an object.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Error(file, (e as JsonException)?.Path ?? "$", e.Message);
            return null;
        }
    }

    internal static MenuCatalog Load(string dir)
    {
        var c = new MenuCatalog();
        if (File.Exists(Path.Combine(dir, "ui.json")))
            c.Settings = c.Read<MenuSettings>(dir, "ui.json") ?? new();
        var folder = Path.Combine(dir, "menus");
        var files = new Dictionary<string, string>();
        try
        {
            int count = 0;
            foreach (string path in Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.json") : [])
            {
                if (++count > 128) { c.Error("menus", "$", "Maximum 128 pages."); break; }
                string file = "menus/" + Path.GetFileName(path);
                if (c.Read<MenuPage>(dir, file) is not { } page) continue;
                if (!Id(page.Id) || !c.Pages.TryAdd(page.Id, page))
                    c.Error(file, "id", $"Invalid or duplicate menu id '{page.Id}'.");
                else files.Add(page.Id, file);
                // Upgrade only the unedited shipped page. Keep customized layouts and actions intact.
                if (page.Id == "main" && c.Settings.Main == page.Id)
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(path).Replace("\r\n","\n"));
                    c.StockHome = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) ==
                        "998E38CFF82C93B190BFBA4DC88E1C472BC57A53ADBB36570125E0D1914B7F4C";
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            c.Error("menus", "$", ex.Message);
        }
        c.Validate(files);
        return c;
    }

    private void Validate(Dictionary<string, string> files)
    {
        var ui = Settings;
        if (ui.UiVersion is not (1 or 2)) Error("ui.json", "uiVersion", "Expected 1 or 2.");
        if (ui.Main != null && !Pages.ContainsKey(ui.Main)) Error("ui.json", "main", "Unknown menu.");
        if (ui.Theme is not ("classic" or "ice" or "ember")) Error("ui.json", "theme", "Unknown theme.");
        if (ui.Size is not ("normal" or "compact" or "large")) Error("ui.json", "size", "Unknown size.");
        if (!Id(ui.Language)) Error("ui.json", "language", "Invalid language.");
        foreach (var (language, strings) in ui.Translations)
        {
            if (!Id(language) || strings == null) { Error("ui.json", "translations", "Invalid language table."); continue; }
            foreach (var (key, value) in strings)
                if (!Id(key) || !Text(value, 160)) Error("ui.json", $"translations.{language}.{key}", "Invalid translation.");
        }
        foreach (var (id, page) in Pages)
        {
            var file = files[id];
            if (page.SchemaVersion != 1) Error(file, "schemaVersion", "Expected 1.");
            if (!Layouts.Contains(page.Layout)) Error(file, "layout", "Unknown layout.");
            if (!Text(page.Title, 80) || !Key(page.TitleKey)) Error(file, "title", "Invalid title or title key.");
            if (page.Entries.Length is < 1 or > 96 ||
                (page.Layout == "confirm" && page.Entries.Length != 2))
                Error(file, "entries", "Expected 1-96 entries, exactly two for confirm.");
            var ids = new HashSet<string>();
            for (int i = 0; i < page.Entries.Length; i++)
            {
                var e = page.Entries[i];
                string loc = $"entries[{i}]";
                if (e == null || !Id(e.Id) || !ids.Add(e.Id)) { Error(file, loc, "Invalid or duplicate entry."); continue; }
                if (!Text(e.Label, 80) || e.Detail == null || (e.Detail != "" && !Text(e.Detail, 160)) ||
                    !Key(e.LabelKey) || !Key(e.DetailKey)) Error(file, loc, "Invalid text or translation key.");
                if (!Actions.Contains(e.Action)) Error(file, loc, $"Unknown action '{e.Action}'.");
                if (e.Action == "open_menu" ? e.Target == null || !Pages.ContainsKey(e.Target) : e.Target != null)
                    Error(file, loc, $"Missing, invalid or unexpected target '{e.Target}'.");
                if (!Colors.Contains(e.Color) || e.Progress is < 0 or > 100) Error(file, loc, "Invalid color or progress.");
                if (e.Icon != null && !Id(e.Icon)) Error(file, loc, "Expected an icon key.");
                else if (e.Icon != null && !MenuIcons.Keys.Contains(e.Icon))
                    Issues.Add(new(ConfigValidationSeverity.Warning, file, loc, $"Unknown icon '{e.Icon}', using info."));
            }
        }
        if (!Valid) return;
        var depth = new Dictionary<string, int>();
        int Visit(string id, int level)
        {
            if (level > MaxDepth || depth.GetValueOrDefault(id) == -1) return MaxDepth + 1;
            if (depth.TryGetValue(id, out int known)) return known;
            depth[id] = -1;
            return depth[id] = 1 + Pages[id].Entries.Where(e => e.Target != null)
                .Select(e => Visit(e.Target!, level + 1)).DefaultIfEmpty().Max();
        }
        foreach (var id in Pages.Keys)
            if (Visit(id, 1) > MaxDepth) Error(files[id], "entries", "Cycle or navigation deeper than 8 pages. Use back.");
    }

    private static bool Key(string? key) => key == null || Id(key);
    internal static string Expand(string text, Func<string, string> value, int limit)
    {
        var result = Regex.Replace(text, @"\{([^{}]+)\}", m => value(m.Groups[1].Value));
        result = Regex.Replace(result, @"[<>\p{Cc}]", " ");
        if (result.Length <= limit) return result;
        return result[..(char.IsHighSurrogate(result[limit - 1]) ? limit - 1 : limit)];
    }

    private static bool Text(string? text, int max) => !string.IsNullOrWhiteSpace(text) && text.Length <= max &&
        !Regex.IsMatch(Regex.Replace(text, @"\{(player\.(name|rank|total)|race\.(level|xp|points)|server\.name)\}", ""), "[{}]") &&
        !text.Any(char.IsControl) && text.IndexOfAny(['<','>']) < 0;
}
