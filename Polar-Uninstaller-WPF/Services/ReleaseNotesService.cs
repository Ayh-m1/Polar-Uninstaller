using System.IO;
using System.Text.Json;
using System.Windows;

namespace PolarUninstallerWpf.Services;

public enum ReleaseChangeKind
{
    Fix,
    Improvement
}

/// <summary>One structured change shown as a card on the What's New page.</summary>
public sealed record ReleaseChange(
    ReleaseChangeKind Kind,
    string Title,
    string Body,
    string? CodeLabel = null,
    string? Code = null,
    string? ChipsLabel = null,
    IReadOnlyList<string>? Chips = null)
{
    public ReleaseChange(
        string type,
        string title,
        string body,
        string? codeLabel = null,
        string? code = null,
        string? chipsLabel = null,
        IReadOnlyList<string>? chips = null)
        : this(IsFixType(type) ? ReleaseChangeKind.Fix : ReleaseChangeKind.Improvement,
            title, body, codeLabel, code, chipsLabel, chips)
    {
    }

    public string Type => Kind == ReleaseChangeKind.Fix ? "fix" : "improvement";
    public bool IsFix => Kind == ReleaseChangeKind.Fix;
    public bool IsImprovement => Kind == ReleaseChangeKind.Improvement;
    public IReadOnlyList<string> ChipList => Chips ?? Array.Empty<string>();
    public bool HasCode => !string.IsNullOrWhiteSpace(Code);
    public bool HasChips => ChipList.Count > 0;

    internal static bool IsFixType(string? type)
    {
        string value = (type ?? "").Trim().ToLowerInvariant();
        return value is "fix" or "fixes" or "fixed" or "bug" or "bugfix" or "bug-fix" or "bug fix"
            || value.Contains("إصلاح") || value.Contains("اصلاح");
    }
}

/// <summary>A single released version and its changelog entries.</summary>
public sealed record ReleaseNote(
    string Version,
    IReadOnlyList<string> Entries,
    IReadOnlyList<string>? FeatureHighlights = null,
    IReadOnlyList<string>? ImprovementHighlights = null,
    IReadOnlyList<string>? FixHighlights = null)
{
    public IReadOnlyList<string> Features => Entries.Where(ReleaseNotesService.IsFeature).ToArray();
    public IReadOnlyList<string> Improvements => Entries.Where(ReleaseNotesService.IsImprovement).ToArray();
    public IReadOnlyList<string> Fixes => Entries.Where(ReleaseNotesService.IsFix).ToArray();
    public IReadOnlyList<string> General => Entries.Where(entry => !ReleaseNotesService.IsFeature(entry) && !ReleaseNotesService.IsImprovement(entry) && !ReleaseNotesService.IsFix(entry)).ToArray();

    /// <summary>True when the release publishes explicit legacy highlight lists.</summary>
    public bool HasHighlights { get; init; }

    public IReadOnlyList<string> DisplayFeatures => HasHighlights ? FeatureHighlights ?? Array.Empty<string>() : Features.Take(4).ToArray();
    public IReadOnlyList<string> DisplayImprovements => HasHighlights ? ImprovementHighlights ?? Array.Empty<string>() : Improvements.Take(4).ToArray();
    public IReadOnlyList<string> DisplayFixes => HasHighlights ? FixHighlights ?? Array.Empty<string>() : Fixes.Take(4).ToArray();

    /// <summary>Optional one-line release summary from an enriched release object.</summary>
    public string? Summary { get; init; }

    /// <summary>Optional highlight chips (up to three) from an enriched release object.</summary>
    public IReadOnlyList<string> Highlights { get; init; } = Array.Empty<string>();

    /// <summary>Structured changes supplied by an enriched release object.</summary>
    public IReadOnlyList<ReleaseChange> StructuredChanges { get; init; } = Array.Empty<ReleaseChange>();

    public bool HasStructuredChanges => StructuredChanges.Count > 0;
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);

    /// <summary>Structured changes, or a compatible conversion of plain legacy entries.</summary>
    public IReadOnlyList<ReleaseChange> Changes => StructuredChanges.Count > 0 ? StructuredChanges : ReleaseNotesService.LegacyChanges(Entries);

    public int FixCount => Changes.Count(change => change.IsFix);
    public int ImprovementCount => Changes.Count(change => !change.IsFix);
}

/// <summary>Loads the embedded release notes and provides lightweight category classification.</summary>
public static class ReleaseNotesService
{
    public static string DisplayEntry(string entry)
    {
        string text = (entry ?? "").Trim();
        int colon = text.IndexOfAny(new[] { ':', '：' });
        if (colon <= 0 || colon > 34) return text;
        string prefix = text[..colon].Trim();
        string normalizedPrefix = NormalizeArabic(prefix).ToLowerInvariant();
        string[] markers =
        {
            "fix", "bug", "improv", "feat", "new", "add", "performance", "stability", "compat",
            "change", "update", "note", "enhanc", "polish",
            "اصلاح", "تصحيح", "تحسين", "اضاف", "جديد", "ميز", "اداء", "استقرار", "توافق", "تغيير", "ملاحظ", "تحسينات"
        };
        if (markers.Any(marker => normalizedPrefix.Contains(marker, StringComparison.Ordinal)))
            return text[(colon + 1)..].TrimStart();
        return text;
    }

    internal static string NormalizeArabic(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\u0640' or (>= '\u064B' and <= '\u065F') or (>= '\u0670' and <= '\u0670') or (>= '\u06D6' and <= '\u06ED'))
                continue;
            char mapped = c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' or 'ٲ' or 'ٳ' => 'ا',
                'ى' or 'ئ' => 'ي',
                'ؤ' => 'و',
                'ة' => 'ه',
                _ => c
            };
            builder.Append(mapped);
        }
        return builder.ToString();
    }

    public static IReadOnlyList<ReleaseNote> Load() => Load("en");

    public static IReadOnlyList<ReleaseNote> Load(bool arabic) => Load(arabic ? "ar" : "en");

    public static IReadOnlyList<ReleaseNote> Load(string languageKey)
    {
        try
        {
            using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/PolarUninstaller;component/Assets/ReleaseNotes.json"))?.Stream;
            if (stream is null) return Array.Empty<ReleaseNote>();
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            return Parse(reader.ReadToEnd(), languageKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or UriFormatException)
        {
            return Array.Empty<ReleaseNote>();
        }
    }

    /// <summary>Parses release notes JSON in the embedded file's format.</summary>
    public static IReadOnlyList<ReleaseNote> Parse(string json, string languageKey = "en")
    {
        var result = new List<ReleaseNote>();
        try
        {
            using var jsonDocument = JsonDocument.Parse(json);
            if (jsonDocument.RootElement.ValueKind != JsonValueKind.Array) return result;
            string key = languageKey == "ar" ? "ar" : "en";
            foreach (var release in jsonDocument.RootElement.EnumerateArray())
            {
                if (release.ValueKind != JsonValueKind.Object) continue;
                string version = release.TryGetProperty("version", out var versionNode) && versionNode.ValueKind == JsonValueKind.String
                    ? versionNode.GetString() ?? "" : "";
                var entries = new List<string>();
                string? summary = null;
                var highlights = new List<string>();
                var changes = new List<ReleaseChange>();
                bool enriched = false;

                if (release.TryGetProperty(key, out var languageNode))
                {
                    if (languageNode.ValueKind == JsonValueKind.Array)
                        ReadStringArray(languageNode, entries);
                    else if (languageNode.ValueKind == JsonValueKind.Object)
                        ParseLanguageObject(languageNode, entries, ref summary, highlights, changes, ref enriched);
                }
                else
                {
                    // Also accept localized fields stored directly on the release:
                    // { "version": "...", "summary": { "en": "...", "ar": "..." }, ... }
                    ReadLocalizedString(release, "summary", key, ref summary);
                    ReadLocalizedStrings(release, "highlights", key, highlights);
                    ReadLocalizedChanges(release, "changes", key, changes);
                    enriched = !string.IsNullOrWhiteSpace(summary) || highlights.Count > 0 || changes.Count > 0;
                }

                // Legacy explicit highlight objects: { "highlights": { "en": { "features": [...], ... } } }
                var featureHighlights = new List<string>();
                var improvementHighlights = new List<string>();
                var fixHighlights = new List<string>();
                bool hasLegacyHighlights = false;
                if (release.TryGetProperty("highlights", out var legacyHighlights) &&
                    legacyHighlights.ValueKind == JsonValueKind.Object &&
                    legacyHighlights.TryGetProperty(key, out var languageHighlights) &&
                    languageHighlights.ValueKind == JsonValueKind.Object &&
                    (languageHighlights.TryGetProperty("features", out _) ||
                     languageHighlights.TryGetProperty("improvements", out _) ||
                     languageHighlights.TryGetProperty("fixes", out _)))
                {
                    hasLegacyHighlights = true;
                    ReadStringArray(languageHighlights, "features", featureHighlights);
                    ReadStringArray(languageHighlights, "improvements", improvementHighlights);
                    ReadStringArray(languageHighlights, "fixes", fixHighlights);
                }

                if (enriched && entries.Count == 0)
                    foreach (var change in changes)
                        entries.Add(string.IsNullOrWhiteSpace(change.Body) ? change.Title : change.Body);

                result.Add(new ReleaseNote(version, entries, featureHighlights, improvementHighlights, fixHighlights)
                {
                    HasHighlights = hasLegacyHighlights,
                    Summary = string.IsNullOrWhiteSpace(summary) ? null : summary.Trim(),
                    Highlights = highlights,
                    StructuredChanges = changes
                });
            }
        }
        catch (JsonException)
        {
        }
        return result;
    }

    private static void ParseLanguageObject(JsonElement node, List<string> entries, ref string? summary,
        List<string> highlights, List<ReleaseChange> changes, ref bool enriched)
    {
        bool parsedAny = false;
        if (node.TryGetProperty("summary", out var summaryNode) && summaryNode.ValueKind == JsonValueKind.String)
        {
            summary = summaryNode.GetString();
            parsedAny = true;
        }
        if (node.TryGetProperty("highlights", out var highlightsNode) && highlightsNode.ValueKind == JsonValueKind.Array)
        {
            ReadStringArray(highlightsNode, highlights);
            parsedAny = true;
        }
        if (node.TryGetProperty("changes", out var changesNode) && changesNode.ValueKind == JsonValueKind.Array)
        {
            ReadChanges(changesNode, changes);
            parsedAny = true;
        }
        if (node.TryGetProperty("entries", out var entriesNode) && entriesNode.ValueKind == JsonValueKind.Array)
            ReadStringArray(entriesNode, entries);
        if (parsedAny)
        {
            enriched = true;
            return;
        }

        // Backward-compatible object form with separate lists: interleave
        // fix/improvement entries so the card grid alternates them.
        var fixes = new List<string>();
        var improvements = new List<string>();
        var features = new List<string>();
        if (node.TryGetProperty("fixes", out var fixesNode) && fixesNode.ValueKind == JsonValueKind.Array)
            ReadStringArray(fixesNode, fixes);
        if (node.TryGetProperty("improvements", out var improvementsNode) && improvementsNode.ValueKind == JsonValueKind.Array)
            ReadStringArray(improvementsNode, improvements);
        if (node.TryGetProperty("features", out var featuresNode) && featuresNode.ValueKind == JsonValueKind.Array)
            ReadStringArray(featuresNode, features);
        improvements.AddRange(features);
        if (fixes.Count > 0 || improvements.Count > 0)
        {
            int count = Math.Max(fixes.Count, improvements.Count);
            for (int index = 0; index < count; index++)
            {
                if (index < fixes.Count)
                {
                    string body = DisplayEntry(fixes[index]);
                    entries.Add(fixes[index]);
                    changes.Add(new ReleaseChange(ReleaseChangeKind.Fix, FirstSentenceTitle(body), body));
                }
                if (index < improvements.Count)
                {
                    string body = DisplayEntry(improvements[index]);
                    entries.Add(improvements[index]);
                    changes.Add(new ReleaseChange(ReleaseChangeKind.Improvement, FirstSentenceTitle(body), body));
                }
            }
            enriched = changes.Count > 0;
        }
    }

    private static void ReadLocalizedString(JsonElement parent, string property, string key, ref string? target)
    {
        if (!parent.TryGetProperty(property, out var node)) return;
        if (node.ValueKind == JsonValueKind.String)
        {
            target = node.GetString();
            return;
        }
        if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var localized) && localized.ValueKind == JsonValueKind.String)
            target = localized.GetString();
    }

    private static void ReadLocalizedStrings(JsonElement parent, string property, string key, List<string> target)
    {
        if (!parent.TryGetProperty(property, out var node)) return;
        if (node.ValueKind == JsonValueKind.Array)
        {
            ReadStringArray(node, target);
            return;
        }
        if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var localized) && localized.ValueKind == JsonValueKind.Array)
            ReadStringArray(localized, target);
    }

    private static void ReadLocalizedChanges(JsonElement parent, string property, string key, List<ReleaseChange> target)
    {
        if (!parent.TryGetProperty(property, out var node)) return;
        if (node.ValueKind == JsonValueKind.Array)
        {
            ReadChanges(node, target);
            return;
        }
        if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var localized) && localized.ValueKind == JsonValueKind.Array)
            ReadChanges(localized, target);
    }

    private static void ReadChanges(JsonElement array, List<ReleaseChange> target)
    {
        if (array.ValueKind != JsonValueKind.Array) return;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string type = ReadString(item, "type") ?? "";
            string title = (ReadString(item, "title") ?? "").Trim();
            string body = (ReadString(item, "body") ?? "").Trim();
            if (title.Length == 0 && body.Length == 0) continue;
            if (body.Length == 0) body = title;
            if (title.Length == 0) title = FirstSentenceTitle(body);
            string? codeLabel = Clean(ReadString(item, "codeLabel"));
            string? code = Clean(ReadString(item, "code"));
            string? chipsLabel = Clean(ReadString(item, "chipsLabel"));
            var chips = new List<string>();
            if (item.TryGetProperty("chips", out var chipsNode) && chipsNode.ValueKind == JsonValueKind.Array)
                ReadStringArray(chipsNode, chips);
            target.Add(new ReleaseChange(ReleaseChange.IsFixType(type) ? ReleaseChangeKind.Fix : ReleaseChangeKind.Improvement,
                title, body, codeLabel, code, chipsLabel, chips.Count > 0 ? chips : null));
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? ReadString(JsonElement node, string property) =>
        node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void ReadStringArray(JsonElement array, List<string> target)
    {
        if (array.ValueKind != JsonValueKind.Array) return;
        foreach (var item in array.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && item.GetString() is string text && !string.IsNullOrWhiteSpace(text))
                target.Add(text.Trim());
    }

    private static void ReadStringArray(JsonElement parent, string property, List<string> target)
    {
        if (parent.TryGetProperty(property, out var array))
            ReadStringArray(array, target);
    }

    /// <summary>Converts plain legacy strings into cards without changing the stored source.</summary>
    public static IReadOnlyList<ReleaseChange> LegacyChanges(IEnumerable<string>? entries)
    {
        var result = new List<ReleaseChange>();
        if (entries is null) return result;
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            string body = DisplayEntry(entry).Trim();
            if (body.Length == 0) continue;
            var kind = IsFix(entry) ? ReleaseChangeKind.Fix : ReleaseChangeKind.Improvement;
            result.Add(new ReleaseChange(kind, FirstSentenceTitle(body), body));
        }
        return result;
    }

    /// <summary>Builds a concise legacy title from the first sentence (about 60 characters).</summary>
    public static string FirstSentenceTitle(string text)
    {
        string plain = DisplayEntry(text ?? "").Trim();
        if (plain.Length == 0) return "";
        int end = plain.Length;
        for (int index = 0; index < plain.Length; index++)
        {
            char c = plain[index];
            if (c is not ('.' or '!' or '?' or '؟' or '۔')) continue;
            if (index == plain.Length - 1 || char.IsWhiteSpace(plain[index + 1]))
            {
                end = index;
                break;
            }
        }
        string sentence = plain[..end].Trim().TrimEnd('.', '!', '?', '؟', '۔').Trim();
        if (sentence.Length == 0) sentence = plain;
        const int Limit = 60;
        if (sentence.Length <= Limit) return sentence;
        int cut = Limit - 1;
        int space = sentence.LastIndexOf(' ', Math.Min(cut, sentence.Length - 1));
        if (space >= 24) cut = space;
        return sentence[..cut].TrimEnd() + "…";
    }

    /// <summary>
    /// Finds the release note that belongs to the installed version. The What's
    /// New page uses this instead of the first entry so older releases can never
    /// be shown as if they were current.
    /// </summary>
    public static ReleaseNote? FindCurrent(IEnumerable<ReleaseNote> releases, string installedVersion)
    {
        string target = NormalizeVersion(installedVersion);
        return releases.FirstOrDefault(release =>
            string.Equals(NormalizeVersion(release.Version), target, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Loads the release note for the currently running version.</summary>
    public static ReleaseNote? LoadCurrent(bool arabic) => FindCurrent(Load(arabic), AppInfo.Version);

    private static string NormalizeVersion(string? version) =>
        (version ?? string.Empty).Trim().TrimStart('v', 'V').Trim();

    public static bool IsFix(string entry)
    {
        string text = NormalizeArabic(entry).ToLowerInvariant();
        return text.Contains("fix") || text.Contains("bug") || text.Contains("issue") ||
               text.Contains("اصلاح") || text.Contains("تصحيح") || text.Contains("مشكل") ||
               text.Contains("عطل") || text.Contains("خلل") || text.Contains("خطا");
    }

    public static bool IsFeature(string entry)
    {
        if (IsFix(entry)) return false;
        string text = NormalizeArabic(entry).ToLowerInvariant();
        return text.Contains("add") || text.Contains("new") || text.Contains("introduc") ||
               text.Contains("redesign") || text.Contains("feature") || text.Contains("ميز") ||
               text.Contains("اضاف") || text.Contains("جديد") || text.Contains("اعاده تصميم") ||
               text.Contains("ما الجديد");
    }

    public static bool IsImprovement(string entry) => !IsFix(entry) && !IsFeature(entry);
}
