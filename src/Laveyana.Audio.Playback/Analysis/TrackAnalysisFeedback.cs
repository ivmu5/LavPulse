namespace Laveyana.Audio.Playback;

/// <summary>Subjective assessment of the analyzer, not a music preference or verified annotation.</summary>
public sealed record AnalysisFeedbackReason(string Id, string Label, string[] Positive, string[] Negative);
public static class AnalysisFeedbackReasons
{
    public static IReadOnlyList<AnalysisFeedbackReason> All { get; } = Array.AsReadOnly(new[]
    {
        new AnalysisFeedbackReason("tempo", "BPM", ["correct", "tempo-change"], ["half", "double", "wrong-tempo", "tempo-change"]),
        new AnalysisFeedbackReason("grid", "Сетка", ["aligned", "stable", "recovered"], ["early", "late", "drift", "phase-slip", "missing", "extra"]),
        new AnalysisFeedbackReason("attacks", "Удары", ["kick", "percussion"], ["missed", "false-positive", "wrong-accent"]),
        new AnalysisFeedbackReason("key", "Тональность", ["correct", "key-change"], ["wrong-key", "wrong-mode", "key-change", "missing"]),
        new AnalysisFeedbackReason("structure", "Структура", ["sections", "meter"], ["boundaries", "meter", "missing-section"]),
        new AnalysisFeedbackReason("other", "Прочее", ["loudness", "waveform", "other"], ["loudness", "waveform", "other"])
    });

    public static bool IsValid(bool positive, string reason, string? detail) =>
        reason == "overall" ? detail is null : All.Any(r => r.Id == reason &&
            (detail is null || (positive ? r.Positive : r.Negative).Contains(detail, StringComparer.Ordinal)));

    public static string Label(string reason, string? detail) => detail switch
    {
        null => "Без уточнения",
        "correct" => "Верно",
        "tempo-change" => "Смена темпа",
        "half" => "BPM вдвое ниже",
        "double" => "BPM вдвое выше",
        "wrong-tempo" => "Неверный BPM",
        "aligned" => "Попадает в такт",
        "stable" => "Стабильная сетка",
        "recovered" => "Восстановление фазы",
        "early" => "Сетка раньше",
        "late" => "Сетка позже",
        "drift" => "Накопление смещения",
        "phase-slip" => "Сдвиг фазы",
        "missing" => reason == "key" ? "Не определена" : "Нет сетки / пропуски",
        "extra" => "Лишние доли",
        "kick" => "Басовые удары",
        "percussion" => "Перкуссия",
        "missed" => "Пропущенные удары",
        "false-positive" => "Ложные удары",
        "wrong-accent" => "Неверный акцент",
        "key-change" => "Смена тональности",
        "wrong-key" => "Неверная тональность",
        "wrong-mode" => "Неверный лад",
        "sections" => "Участки",
        "meter" => "Размер / такты",
        "boundaries" => "Границы участков",
        "missing-section" => "Пропущенный участок",
        "loudness" => "Громкость",
        "waveform" => "Волновая форма",
        "other" => "Другое",
        _ => detail
    };
}

public sealed record TrackAnalysisFeedback(bool Positive, string Reason, string? Detail, long Frame,
    DateTimeOffset CreatedUtc, bool AdaptiveGrid, string? AppVersion = null, string? SnapshotId = null);
