namespace PolarUninstallerWpf.Services;

/// <summary>
/// One-time update notice shown after an in-place upgrade. A fresh
/// installation is never told that a previous version was improved.
/// </summary>
public static class UpdateNoticeService
{
    public const string NoticeVersion = "1.1.0";

    // v1.1.0, v1.1.1, v1.1.2 and v1.1.3 ship without the one-time upgrade notice.
    private static readonly Version[] SuppressedVersions = { new(1, 1, 0), new(1, 1, 1), new(1, 1, 2), new(1, 1, 3) };

    /// <summary>True when this launch follows an upgrade. Older settings files
    /// predate <c>LastSeenVersion</c>, so an existing settings file counts as an
    /// upgrade while a fresh installation does not.</summary>
    public static bool ShouldShow(string? lastSeen, string current, bool hadStoredSettings)
    {
        if (!System.Version.TryParse((current ?? "").Trim(), out var running)) return false;
        if (SuppressedVersions.Any(version => running == version)) return false;
        if (string.IsNullOrWhiteSpace(lastSeen)) return hadStoredSettings;
        return System.Version.TryParse(lastSeen.Trim(), out var previous) && previous < running;
    }

    public static IReadOnlyList<string> Lines(bool arabic) => arabic ? Arabic : English;

    public static IReadOnlyList<string> English { get; } = new[]
    {
        "We apologize that Deep Uninstall and Games Uninstall in previous updates were not as thorough as we described; this update improves them substantially.",
        "We wish you a great experience and safe, fast cleanup with Polar Uninstaller.",
        "Polar Team Management"
    };

    public static IReadOnlyList<string> Arabic { get; } = new[]
    {
        "نعتذر في التحديثات السابقة أن الإزالة العميقة وإزالة الألعاب لم تكن بالعمق الذي كنا نقوله، ولكن في التحديث الحالي قد حسّناها بشكل كبير.",
        "نتمنى لكم تجربة ممتعة وتنظيفًا آمنًا وسريعًا في Polar Uninstaller.",
        "إدارة فريق بولار"
    };
}
