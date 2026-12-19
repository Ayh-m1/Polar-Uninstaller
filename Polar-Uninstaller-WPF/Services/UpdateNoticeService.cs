namespace PolarUninstallerWpf.Services;

/// <summary>
/// One-time update notice shown after an in-place upgrade. A fresh
/// installation is never told that a previous version was improved.
/// </summary>
public static class UpdateNoticeService
{
    public const string NoticeVersion = "1.0.158";

    // v1.0.158 ships without the one-time upgrade notice at the user's request.
    private static readonly Version SuppressedVersion = new(1, 0, 158);

    /// <summary>True when this launch follows an upgrade. Older settings files
    /// predate <c>LastSeenVersion</c>, so an existing settings file counts as an
    /// upgrade while a fresh installation does not.</summary>
    public static bool ShouldShow(string? lastSeen, string current, bool hadStoredSettings)
    {
        if (!System.Version.TryParse((current ?? "").Trim(), out var running)) return false;
        if (running == SuppressedVersion) return false;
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
